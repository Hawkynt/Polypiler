using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// A whole number as it is computed from variables, fields, globals, constants and lengths (#4212): <c>n</c> of
/// <c>new Array(n)</c> and of <c>i &lt; n</c>. Two terms with one text are one number while nothing they read changes. A
/// conversion that keeps every number is no part of it.
/// </summary>
/// <param name="Text">What it is computed from, the types where an operator needs them.</param>
/// <param name="Reads">The variables, fields, globals and lengths it reads.</param>
internal sealed record CppLengthTerm(string Text, IReadOnlyList<IrExpr> Reads) {

  /// <summary>The largest text that is remembered.</summary>
  private const int LargestText = 400;

  public bool Equals(CppLengthTerm? other) => other is not null && this.Text == other.Text;

  public override int GetHashCode() => this.Text.GetHashCode(StringComparison.Ordinal);

  /// <summary>Whether the number may change with the number of elements of a list.</summary>
  public bool HasCount => this.Reads.Any(read => read is IrCollection);

  /// <summary>The term of an expression.</summary>
  /// <param name="value">The expression.</param>
  /// <param name="variable">What a variable stands for, <see langword="null"/> where it may change unseen.</param>
  /// <param name="hidden">The names of the fields a class declares again.</param>
  /// <returns>The term, or <see langword="null"/> where the expression is made of anything else.</returns>
  public static CppLengthTerm? Of(IrExpr value, Func<IrLocalRef, IrExpr?> variable, IReadOnlySet<string> hidden) {
    var reads = new List<IrExpr>();
    return TextOf(value) is { Length: <= LargestText } text ? new(text, reads) : null;

    string? Read(IrExpr read, string text) {
      reads.Add(read);
      return text;
    }

    string? Variable(IrLocalRef reference) => variable(reference) switch {
      null => null,
      IrLocalRef same => Read(same, $"{same.Local.Name}:{same.Type}"),
      var made => TextOf(made)
    };

    string? TextOf(IrExpr part) => part switch {
      IrLocalRef reference => Variable(reference),
      { Type.IsInteger: true } when CppNamedNumbers.Of(part) is { } number => $"{number}",
      IrConvert convert when Keeps(convert) => TextOf(convert.Operand),
      IrConvert convert when TextOf(convert.Operand) is { } operand => $"{convert.Type}!{convert.Contract}({operand})",
      IrUnary { Op: not IrUnaryOp.LogicalNot } unary when TextOf(unary.Operand) is { } operand => $"{unary.Op}:{unary.Type}({operand})",
      IrBinary { Op: < IrBinaryOp.Equal } binary when TextOf(binary.Left) is { } left && TextOf(binary.Right) is { } right => $"{binary.Op}:{binary.Type}({left},{right})",
      IrFieldLoad { Target: IrLocalRef holder, Field: var field } when !hidden.Contains(field.Name) && Variable(holder) is { } of => Read(part, $"{of}.{field.Name}"),
      IrGlobalRef { Global: var global } => Read(part, $"::{global.Name}"),
      IrArrayLength { Array: IrLocalRef or IrFieldLoad or IrGlobalRef } length when TextOf(length.Array) is { } array => $"#{array}",
      IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef or IrFieldLoad or IrGlobalRef] } count when TextOf(count.Arguments[0]) is { } list => Read(part, $"#{list}"),
      _ => null
    };
  }

  /// <summary>Whether a conversion gives the number it is given, or traps: of an integer, to a type that holds all of its numbers or tests them.</summary>
  private static bool Keeps(IrConvert convert) => convert.Operand.Type is { IsInteger: true, IsEnum: false } from && (convert.Type.Kind == IrTypeKind.F64
    ? from.Bits <= 32
    : convert.Type is { IsInteger: true, IsEnum: false } && (convert.Contract == IrConversion.Trap || Analysis.Range.ValueRange.Of(convert.Type).Covers(Analysis.Range.ValueRange.Of(from))));

  /// <summary>The names of the fields that a class of a module and one it derives from both declare.</summary>
  /// <param name="module">The module.</param>
  public static HashSet<string> Hidden(IrModule module) {
    var hidden = new HashSet<string>(StringComparer.Ordinal);
    foreach (var type in module.Types.OfType<IrClassType>())
      for (var above = type.Base; above is not null; above = above.Base)
        hidden.UnionWith(type.Fields.Select(field => field.Name).Intersect(above.Fields.Select(field => field.Name)));
    return hidden;
  }

}
