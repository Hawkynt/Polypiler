using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// The trap class of what a Perl sub died with, from the table of #440: <c>Illegal division by
/// zero</c> and <c>Illegal modulus zero</c> are <c>divide-by-zero</c>, its <c>Can't use an undefined
/// value as …</c> is <c>null</c>; a message
/// <c>&lt;Kind&gt;: &lt;text&gt;</c> with a kind of <see cref="Kinds"/> is that kind's class; every other
/// <c>die</c> is <c>other:&lt;name&gt;</c>, the name being <c>ref($@)</c> for an exception object and
/// otherwise the message without its location and with its non-word characters removed. The native
/// name is the first line of the message without the location perl appends, or the class of the
/// object. The generated driver applies the same rules in Perl.
/// </summary>
public static partial class PerlTrapTable {

  /// <summary>The messages of perl's own division by zero.</summary>
  public static IReadOnlyList<string> DivisionByZero { get; } = ["Illegal division by zero", "Illegal modulus zero"];

  /// <summary>How perl's own message of a null array, reference or function begins: <c>… an ARRAY reference</c>.</summary>
  public const string UndefinedReference = "Can't use an undefined value as ";

  /// <summary>The canonical kind names a <c>die</c> message may start with, and their classes.</summary>
  public static IReadOnlyDictionary<string, TrapKind> Kinds { get; } = new Dictionary<string, TrapKind>(StringComparer.Ordinal) {
    ["Overflow"] = TrapKind.Overflow,
    ["IndexOutOfRange"] = TrapKind.Bounds,
    ["NullReference"] = TrapKind.Null,
    ["ContractViolation"] = TrapKind.InvalidArgument,
    ["ArgumentOutOfRange"] = TrapKind.InvalidArgument,
    ["Unreachable"] = TrapKind.Unreachable
  };

  /// <summary>The trap class and the native name of a <c>die</c>.</summary>
  /// <param name="message">What <c>$@</c> stringifies to; ignored for an object.</param>
  /// <param name="objectClass">The class of an exception object (<c>ref($@)</c>); <see langword="null"/> for a string.</param>
  /// <returns>The class and the native name.</returns>
  public static (TrapClass Trap, string NativeName) Classify(string message, string? objectClass) {
    ArgumentNullException.ThrowIfNull(message);
    if (!string.IsNullOrEmpty(objectClass))
      return (new(TrapKind.Other, objectClass), objectClass);

    var line = Location().Replace(message.Split('\n')[0], "");
    if (DivisionByZero.Contains(line, StringComparer.Ordinal))
      return (new(TrapKind.DivideByZero), line);
    if (line.StartsWith(UndefinedReference, StringComparison.Ordinal))
      return (new(TrapKind.Null), line);
    if (KindPrefix().Match(line) is { Success: true } kind && Kinds.TryGetValue(kind.Groups["kind"].Value, out var known))
      return (new(known), line);

    var name = NonWord().Replace(line, "");
    if (name.Length == 0)
      name = "Died";
    return (new(TrapKind.Other, name), line.Length == 0 ? name : line);
  }

  /// <summary>The kinds as the driver declares them: <c>my %KINDS = (Overflow =&gt; 'overflow', …);</c>.</summary>
  public static string Script { get; } = "my %KINDS = (" + string.Join(", ", Kinds.Select(pair => $"{pair.Key} => '{new TrapClass(pair.Value)}'")) + ");";

  [GeneratedRegex(@" at .+? line \d+(?:, <[^>]*> (?:line|chunk) \d+)?\.\z", RegexOptions.CultureInvariant)]
  private static partial Regex Location();

  [GeneratedRegex(@"\A(?<kind>\w+): ", RegexOptions.CultureInvariant)]
  private static partial Regex KindPrefix();

  [GeneratedRegex(@"\W", RegexOptions.CultureInvariant)]
  private static partial Regex NonWord();

}
