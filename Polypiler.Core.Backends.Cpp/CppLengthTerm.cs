using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// A whole number as it is computed from variables, fields, globals, constants and lengths (#4212): <c>n</c> of
/// <c>new Array(n)</c> and of <c>i &lt; n</c>. Two terms with one text are one number while nothing they read changes. A
/// conversion that keeps every number is no part of it, nor is a function that only tests its number (#4218).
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

  /// <summary>The number itself, in terms of what its variables were made from; only where the length of a list is remembered.</summary>
  public IrExpr? Value { get; init; }

  /// <summary>The term of an expression.</summary>
  /// <param name="value">The expression.</param>
  /// <param name="variable">What a variable stands for, <see langword="null"/> where it may change unseen.</param>
  /// <param name="hidden">The names of the fields a class declares again.</param>
  /// <param name="given">The number a call gives back in terms of its arguments, and whether that is a whole one; <see langword="null"/> where it may be any other.</param>
  /// <returns>The term, or <see langword="null"/> where the expression is made of anything else.</returns>
  public static CppLengthTerm? Of(IrExpr value, Func<IrLocalRef, IrExpr?> variable, IReadOnlySet<string> hidden, Func<IrCall, (IrExpr Number, bool IsWhole)?>? given = null) {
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

    (IrExpr Number, bool IsWhole)? Given(IrExpr part) => part is IrCall call ? given?.Invoke(call) : null;

    string? TextOf(IrExpr part) => part switch {
      IrLocalRef reference => Variable(reference),
      IrCall => Given(part) is var (number, _) ? TextOf(number) : null,
      _ when Constant(part) is { } number => $"{number}",
      IrConvert convert when Keeps(convert) || (convert is { Type.IsInteger: true, Contract: IrConversion.Trap } && Given(convert.Operand) is (_, true)) => TextOf(convert.Operand),
      IrConvert convert when TextOf(convert.Operand) is { } operand => $"{convert.Type}!{convert.Contract}({operand})",
      IrUnary { Op: not IrUnaryOp.LogicalNot } unary when TextOf(unary.Operand) is { } operand => $"{unary.Op}:{unary.Type}({operand})",
      IrBinary { Op: < IrBinaryOp.Equal } binary when TextOf(binary.Left) is { } left && TextOf(binary.Right) is { } right => $"{binary.Op}:{binary.Type}({left},{right})",
      IrFieldLoad { Target: IrLocalRef holder, Field: var field } when !hidden.Contains(field.Name) && Variable(holder) is { } of => Read(part, $"{of}.{field.Name}"),
      IrGlobalRef { Global: var global } => Read(part, $"::{global.Name}"),
      IrArrayLength { Array: IrLocalRef or IrFieldLoad or IrGlobalRef } length when TextOf(length.Array) is { } array => $"#{array}",
      // A view keeps its length until its variable is given another one.
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [IrLocalRef view] } when Variable(view) is { } shown => $"#{shown}",
      IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef or IrFieldLoad or IrGlobalRef] } count when TextOf(count.Arguments[0]) is { } list => Read(part, $"#{list}"),
      _ => null
    };
  }

  /// <summary>The whole number a constant is, of an integer type or of <c>double</c>.</summary>
  /// <param name="value">The expression.</param>
  public static Int128? Constant(IrExpr value) => value is IrConst { Type.Kind: IrTypeKind.F64, Value: var bits }
    ? BitConverter.Int64BitsToDouble(bits) is var number && Math.Abs(number) <= 1L << 53 && Math.Truncate(number) == number ? (Int128)number : null
    : CppNamedNumbers.Of(value);

  /// <summary>Whether a conversion gives the number it is given, or traps: of an integer, to a type that holds all of its numbers or tests them.</summary>
  private static bool Keeps(IrConvert convert) => convert.Operand.Type is { IsInteger: true, IsEnum: false } from && (convert.Type.Kind == IrTypeKind.F64
    ? from.Bits <= 32
    : convert.Type is { IsInteger: true, IsEnum: false } && (convert.Contract == IrConversion.Trap || ValueRange.Of(convert.Type).Covers(RangeOf(convert.Operand))));

  /// <summary>The numbers an integer may be by its type and the conversions around it that trap.</summary>
  private static ValueRange RangeOf(IrExpr value) => value is IrConvert { Contract: IrConversion.Trap, Operand: { Type: { IsInteger: true, IsEnum: false } } operand }
    ? RangeDomain.Instance.Meet(ValueRange.Of(value.Type), RangeOf(operand))
    : ValueRange.Of(value.Type);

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
