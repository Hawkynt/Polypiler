using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>A row of the C++ exception table: an exception type the driver catches and the class it gives.</summary>
/// <param name="Types">The standard types caught by the row's handler, derived types included.</param>
/// <param name="Trap">The class.</param>
public sealed record CppExceptionRow(IReadOnlyList<string> Types, TrapKind Trap);

/// <summary>The trap of a call that ended the driver, from what the driver left behind.</summary>
/// <param name="Trap">The class.</param>
/// <param name="NativeName">The native name: <c>UndefinedBehaviour</c>, <c>MemoryError</c>, <c>Abort</c>, <c>Signal</c> or the kind of a <c>ply_trap</c> code.</param>
/// <param name="Evidence">The line of standard error the class was read from, or the signal.</param>
public sealed record CppDeath(TrapClass Trap, string NativeName, string Evidence) {

  /// <summary>Whether the outcome is undefined behaviour or a memory error, which the other builds may answer differently.</summary>
  public bool IsUndefined => this.NativeName is CppTrapTable.UndefinedBehaviour or CppTrapTable.MemoryError;

}

/// <summary>
/// How a failing C++ call becomes a trap (#412). An uncaught exception is caught by the driver's
/// handlers in the order of <see cref="Exceptions"/>, so that a derived type takes the class of its
/// first listed base; its native name is the demangled dynamic type. A sanitizer report,
/// <c>ply_trap</c> or a signal ends the driver instead, and <see cref="Classify"/> reads the class from
/// standard error and the exit status, first match wins. The phrases are those both compilers'
/// run-times print: the <c>gcc</c> run-time prints no check name.
/// </summary>
public static partial class CppTrapTable {

  /// <summary>The native name of an undefined-behaviour sanitizer report.</summary>
  public const string UndefinedBehaviour = "UndefinedBehaviour";

  /// <summary>The native name of an address sanitizer report.</summary>
  public const string MemoryError = "MemoryError";

  /// <summary>The native name of <c>SIGABRT</c> without a report, such as <c>std::terminate</c>.</summary>
  public const string Abort = "Abort";

  /// <summary>The native name of any other signal.</summary>
  public const string Signal = "Signal";

  /// <summary>The native name of an exception of a type not derived from <c>std::exception</c>.</summary>
  public const string UnknownException = "UnknownException";

  /// <summary>The handlers of the driver, in the order it tries them; any other <c>std::exception</c> is <c>other</c>.</summary>
  public static IReadOnlyList<CppExceptionRow> Exceptions { get; } = [
    new(["std::out_of_range"], TrapKind.Bounds),
    new(["std::invalid_argument", "std::length_error"], TrapKind.InvalidArgument),
    new(["std::domain_error"], TrapKind.DivideByZero),
    new(["std::overflow_error", "std::underflow_error"], TrapKind.Overflow)
  ];

  /// <summary>The trap classes of the kinds of <c>ply_trap</c> codes; any other kind is <c>other</c>.</summary>
  private static readonly Dictionary<string, TrapKind> _kinds = new(StringComparer.Ordinal) {
    ["DivideByZero"] = TrapKind.DivideByZero,
    ["Overflow"] = TrapKind.Overflow,
    ["IndexOutOfRange"] = TrapKind.Bounds,
    ["NullReference"] = TrapKind.Null,
    ["Unreachable"] = TrapKind.Unreachable,
    ["ContractViolation"] = TrapKind.InvalidArgument
  };

  /// <summary>
  /// The trap of a call that ended the driver, or <see langword="null"/> when nothing says it was
  /// one: a normal exit with a status that no row names.
  /// </summary>
  /// <param name="stderr">What the driver printed on standard error.</param>
  /// <param name="signal">The signal that ended it, 0 for none.</param>
  /// <param name="trapCodes">The kinds of the <c>ply_trap</c> codes.</param>
  /// <returns>The trap, or <see langword="null"/>.</returns>
  public static CppDeath? Classify(string stderr, int signal, IReadOnlyDictionary<int, string> trapCodes) {
    ArgumentNullException.ThrowIfNull(stderr);
    ArgumentNullException.ThrowIfNull(trapCodes);
    var lines = stderr.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
    foreach (var line in lines)
      if (PlyTrap().Match(line) is { Success: true } trap) {
        var code = int.Parse(trap.Groups["code"].Value, CultureInfo.InvariantCulture);
        var kind = trapCodes.TryGetValue(code, out var name) ? name : "ply_trap_" + code.ToString(CultureInfo.InvariantCulture);
        return new(_kinds.TryGetValue(kind, out var mapped) ? new TrapClass(mapped) : new TrapClass(TrapKind.Other, kind), kind, line.Trim());
      }

    foreach (var line in lines) {
      var at = line.IndexOf("runtime error: ", StringComparison.Ordinal);
      if (at < 0)
        continue;

      var report = line[(at + 15)..];
      return new(Normalize(UndefinedClass(report)), UndefinedBehaviour, line[at..].Trim());
    }

    foreach (var line in lines) {
      var at = line.IndexOf("ERROR: AddressSanitizer: ", StringComparison.Ordinal);
      if (at < 0)
        continue;

      var report = line[(at + 25)..];
      var zeroPage = report.StartsWith("SEGV", StringComparison.Ordinal) && ZeroPage().IsMatch(report);
      return new(new TrapClass(zeroPage ? TrapKind.Null : TrapKind.Bounds), MemoryError, line[at..].Trim());
    }

    return signal switch {
      0 => null,
      6 => new(new TrapClass(TrapKind.Other, Abort), Abort, "SIGABRT"),
      _ => new(new TrapClass(TrapKind.Other, Signal), Signal, "signal " + signal.ToString(CultureInfo.InvariantCulture))
    };
  }

  /// <summary>The class of an undefined-behaviour report, the text after <c>runtime error: </c>.</summary>
  private static TrapKind UndefinedClass(string report) {
    if (report.StartsWith("signed integer overflow", StringComparison.Ordinal) || report.StartsWith("negation of", StringComparison.Ordinal)
        || (report.StartsWith("division of", StringComparison.Ordinal) && report.Contains("cannot be represented", StringComparison.Ordinal))
        || report.Contains("is outside the range of representable values", StringComparison.Ordinal))
      return TrapKind.Overflow;
    if (report.StartsWith("division by zero", StringComparison.Ordinal))
      return TrapKind.DivideByZero;
    if (report.StartsWith("shift exponent", StringComparison.Ordinal) || report.StartsWith("left shift of", StringComparison.Ordinal))
      return TrapKind.InvalidShift;
    if (report.StartsWith("index", StringComparison.Ordinal) && report.Contains("out of bounds", StringComparison.Ordinal))
      return TrapKind.Bounds;
    if (report.Contains("null pointer", StringComparison.Ordinal))
      return TrapKind.Null;
    if (report.StartsWith("execution reached", StringComparison.Ordinal))
      return TrapKind.Unreachable;

    return TrapKind.Other;
  }

  /// <summary>
  /// The class of an undefined-behaviour report that no row maps: <c>other</c> needs a native name,
  /// which is <see cref="UndefinedBehaviour"/>.
  /// </summary>
  private static TrapClass Normalize(TrapKind kind) => kind == TrapKind.Other ? new TrapClass(kind, UndefinedBehaviour) : new TrapClass(kind);

  [GeneratedRegex(@"^\s*ply_trap (?<code>\d{1,9})\s*$", RegexOptions.CultureInvariant)]
  private static partial Regex PlyTrap();

  [GeneratedRegex(@"address 0x0{0,12}[0-9a-f]{1,3}\b|address \(nil\)", RegexOptions.CultureInvariant)]
  private static partial Regex ZeroPage();

}
