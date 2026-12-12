using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>One row of <see cref="PhpTraps.Table"/>: the exact class of a throwable, the start of its message where the class alone is ambiguous, and its trap class.</summary>
/// <param name="ClassName">The class name without a leading backslash.</param>
/// <param name="Message">A PCRE- and .NET-compatible pattern the message has to match, anchored at its start; <see langword="null"/> for any message.</param>
/// <param name="Kind">The trap class.</param>
public sealed record PhpTrapRow(string ClassName, string? Message, TrapKind Kind);

/// <summary>
/// The trap class of the throwable a PHP function let escape, from the table of #727: the exact class
/// name, never a superclass, and for <c>ArithmeticError</c>, <c>ErrorException</c> and <c>Error</c> the
/// start of the message pick the row; the first row that matches wins, and a throwable no row matches
/// is <c>other:&lt;class name&gt;</c>. Warnings, notices and deprecations reach the table as the
/// <c>ErrorException</c> the driver's error handler throws for them. The generated driver applies the
/// same table in PHP (<see cref="Script"/>).
/// </summary>
public static class PhpTraps {

  /// <summary>The rows, in the order they are tried.</summary>
  public static IReadOnlyList<PhpTrapRow> Table { get; } = [
    new("DivisionByZeroError", null, TrapKind.DivideByZero),
    new("ArithmeticError", "Bit shift by negative number", TrapKind.InvalidShift),
    new("ArithmeticError", null, TrapKind.Overflow),
    new("ErrorException", "(?:Undefined array key|Undefined offset|Uninitialized string offset)", TrapKind.Bounds),
    new("Error", "Call to a member function .* on null", TrapKind.Null),
    new("ErrorException", "Attempt to read property .* on null", TrapKind.Null),
    new("TypeError", null, TrapKind.InvalidArgument),
    new("ValueError", null, TrapKind.InvalidArgument),
    new("ArgumentCountError", null, TrapKind.InvalidArgument),
    new("UnhandledMatchError", null, TrapKind.Unreachable)
  ];

  /// <summary>The trap class of a throwable.</summary>
  /// <param name="className">Its class name, with or without a leading backslash, such as <c>DivisionByZeroError</c> or <c>App\Failure</c>.</param>
  /// <param name="message">Its message.</param>
  /// <exception cref="ArgumentException">The name is empty or holds white space.</exception>
  public static TrapClass Classify(string className, string message) {
    ArgumentException.ThrowIfNullOrWhiteSpace(className);
    ArgumentNullException.ThrowIfNull(message);
    var name = className.TrimStart('\\');
    if (name.Length == 0 || name.Any(char.IsWhiteSpace))
      throw new ArgumentException($"'{className}' is no PHP class name", nameof(className));

    var row = Table.FirstOrDefault(row => row.ClassName == name && (row.Message is null || Regex.IsMatch(message, @"\A" + row.Message, RegexOptions.CultureInvariant)));
    return row is null ? new(TrapKind.Other, name) : new(row.Kind);
  }

  /// <summary>
  /// The table as the driver declares it: <c>const POLYPILER_TRAPS = [['DivisionByZeroError', null, 'divide-by-zero'], …];</c>,
  /// each pattern a PCRE with <c>\A</c> in front.
  /// </summary>
  public static string Script { get; } = BuildScript();

  private static string BuildScript() {
    var text = new StringBuilder("const POLYPILER_TRAPS = [\n");
    foreach (var row in Table) {
      var pattern = row.Message is null ? "null" : PhpDriverGenerator.Literal("/\\A" + row.Message + "/");
      text.Append("  [").Append(PhpDriverGenerator.Literal(row.ClassName)).Append(", ").Append(pattern).Append(", ")
        .Append(PhpDriverGenerator.Literal(new TrapClass(row.Kind).ToString())).Append("],\n");
    }

    return text.Append("];").ToString();
  }

}
