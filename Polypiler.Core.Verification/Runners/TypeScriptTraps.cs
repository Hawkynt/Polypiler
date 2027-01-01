using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// The trap class of a value a TypeScript function threw, from the table of #747: a <c>RangeError</c>
/// for division by zero of a <c>bigint</c> is <c>divide-by-zero</c>, one for an invalid array length
/// <c>invalid-argument</c>, one that names bounds or an offset (<c>DataView</c>, <c>set</c>)
/// <c>bounds</c>; every other error is <c>other:&lt;constructor name&gt;</c>, and a thrown value that
/// is no <c>Error</c> is <c>other:&lt;typeof&gt;</c>. The generated driver applies the same rows in
/// JavaScript (<see cref="Script"/>), so the table is written once.
/// </summary>
public static class TypeScriptTraps {

  /// <summary>The rows with a class of their own, in the order they are tried: the constructor name, a pattern of the message and the class.</summary>
  public static IReadOnlyList<(string Error, string Message, TrapKind Kind)> Table { get; } = [
    ("RangeError", "^Division by zero$", TrapKind.DivideByZero),
    ("RangeError", "^Invalid (typed array|array buffer|array) length", TrapKind.InvalidArgument),
    ("RangeError", "out of bounds|outside the bounds|[Oo]ffset", TrapKind.Bounds)
  ];

  /// <summary>The trap class of a thrown value.</summary>
  /// <param name="name">The constructor name of an error, or the <c>typeof</c> of a value that is no error.</param>
  /// <param name="message">The error's message; empty for a value that is no error.</param>
  /// <param name="isError">Whether the value is an <c>Error</c>.</param>
  /// <returns>The class.</returns>
  /// <exception cref="ArgumentException">The name is empty or contains white space.</exception>
  public static TrapClass Classify(string name, string message, bool isError) {
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(message);
    if (isError)
      foreach (var (error, pattern, kind) in Table)
        if (string.Equals(error, name, StringComparison.Ordinal) && Regex.IsMatch(message, pattern, RegexOptions.CultureInvariant))
          return new(kind);

    return new(TrapKind.Other, name);
  }

  /// <summary>
  /// The JavaScript function the driver classifies a thrown value with: from the value to its trap
  /// line <c>!&lt;class&gt; &lt;native name&gt;</c>, the native name being the constructor name or the
  /// <c>typeof</c>.
  /// </summary>
  public static string Script { get; } = "((rows) => (thrown) => {\n"
    + "  if (!(thrown instanceof Error))\n"
    + "    return '!other:' + typeof thrown + ' ' + typeof thrown;\n"
    + "  const constructor = thrown.constructor;\n"
    + "  const named = typeof constructor === 'function' && typeof constructor.name === 'string' && constructor.name.length > 0 ? constructor.name : 'Error';\n"
    + "  const name = named.replace(/\\s/g, '_');\n"
    + "  const message = typeof thrown.message === 'string' ? thrown.message : '';\n"
    + "  for (const [error, pattern, trap] of rows)\n"
    + "    if (error === name && new RegExp(pattern).test(message))\n"
    + "      return '!' + trap + ' ' + name;\n"
    + "  return '!other:' + name + ' ' + name;\n"
    + "})(" + JsonSerializer.Serialize(Table.Select(row => new[] { row.Error, row.Message, new TrapClass(row.Kind).ToString() })) + ")";

}
