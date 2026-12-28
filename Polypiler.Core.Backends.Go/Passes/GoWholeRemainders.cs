using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 for a remainder of whole numbers whose divisor may be 0 (#4035): <c>length % size !== 0</c> is
/// <c>size == 0 || length%size != 0</c>, for ECMA-262's remainder by 0 is NaN, which no number equals. A constant of the
/// module that is not 0 needs no such test.
/// </summary>
/// <remarks>
/// The divisor is read twice, and in front of the dividend: a dividend that may trap or does something is computed into
/// a variable first, where the comparison is all a statement asks at first.
/// </remarks>
public static class GoWholeRemainders {

  /// <summary>The module with such remainders computed by integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    module = Rewrite(module, expression => Of(expression) is { } compared && (compared.IsNever0 || IrPurity.IsPure(compared.Dividend)) ? compared.Written(compared.Dividend) : null);
    var functions = module.Functions.Select(function => new Names(function).Written()).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  /// <summary>
  /// The module with every remainder of <c>f64</c> by an integer constant of the module as one by its number, so that
  /// <see cref="IrIntegralFloats"/> sees it is not 0: behind the passes that keep the name.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Numbered(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return Rewrite(module, expression => expression is IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64, Right: IrConvert { Operand: IrConstRef { Type: { IsInteger: true, Bits: <= 32 }, Constant.Values: [var value] } } } remainder
      ? remainder with { Right = new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)) } : null);
  }

  private static IrModule Rewrite(IrModule module, Func<IrExpr, IrExpr?> rewrite)
    => LibraryLegalization.Lower(module, () => throw new UnreachableException("The rewrite calls no function of a library."), (expression, _) => rewrite(expression));

  /// <summary>The remainder of two integers compared with a constant.</summary>
  /// <param name="Dividend">The dividend.</param>
  /// <param name="Divisor">The divisor, of the same type, which may be read twice.</param>
  /// <param name="IsNever0">Whether the divisor is a constant other than 0.</param>
  /// <param name="IsEqual">Whether it asks for equality.</param>
  /// <param name="Other">The constant.</param>
  private sealed record Comparison(IrExpr Dividend, IrExpr Divisor, bool IsNever0, bool IsEqual, long Other) {

    /// <summary>The comparison, false for a divisor of 0 where it asks for equality and else true.</summary>
    public IrExpr Written(IrExpr dividend) {
      var (is0, same) = this.IsEqual ? (IrBinaryOp.NotEqual, IrBinaryOp.Equal) : (IrBinaryOp.Equal, IrBinaryOp.NotEqual);
      var compared = new IrBinary(same, new IrBinary(IrBinaryOp.Remainder, dividend, this.Divisor), new IrConst(dividend.Type, this.Other));
      return this.IsNever0 ? compared
        : new IrBinary(this.IsEqual ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, new IrBinary(is0, this.Divisor, new IrConst(this.Divisor.Type, 0)), compared);
    }

  }

  private static Comparison? Of(IrExpr expression) {
    if (expression is not IrBinary {
      Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 } remainder, Right: IrConst { Value: var bits }
    } comparison || Constant(bits) is not { } other || Whole(remainder.Left) is not { } dividend || remainder.Right is not IrConvert { Operand: var read } || !IsPlace(read) || Whole(remainder.Right) is not { } divisor)
      return null;

    // A length is not negative: of 32 bits it has no remainder that overflows.
    var type = IsLength(dividend) && divisor.Type != IrType.U32 ? IrType.I32 : IrType.I64;
    return new(As(type, dividend), As(type, divisor), read is IrConstRef, comparison.Op == IrBinaryOp.Equal, other);
  }

  /// <summary>What may be read twice: a variable, a field of what one holds, or a constant other than 0.</summary>
  private static bool IsPlace(IrExpr expression) => expression is IrLocalRef or IrFieldLoad { Target: IrLocalRef } or IrConstRef { Constant.Values: [not 0] };

  private static bool IsLength(IrExpr expression) => expression is IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength } or IrCollection { Op: IrCollectionOp.ListCount };

  private static IrExpr As(IrType type, IrExpr expression) => expression.Type == type ? expression : new IrConvert(type, expression);

  /// <summary>A sum or difference of integers of at most 32 bits, which 64 bits hold as exactly as an <c>f64</c>; <see langword="null"/> for any other number.</summary>
  private static IrExpr? Whole(IrExpr expression) => expression switch {
    IrConvert { Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => operand,
    IrConst constant when Constant(constant.Value) is { } value => new IrConst(IrType.I64, value),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum when Whole(sum.Left) is { } left && Whole(sum.Right) is { } right => new IrBinary(sum.Op, As(IrType.I64, left), As(IrType.I64, right)),
    _ => null
  };

  /// <summary>The integer of at most 32 bits an <c>f64</c> is, given by its bits.</summary>
  private static long? Constant(long bits) => BitConverter.Int64BitsToDouble(bits) is >= int.MinValue and <= int.MaxValue and var value && Math.Truncate(value) == value ? (long)value : null;

  /// <summary>The dividends of one function that are computed first, and their variables.</summary>
  private sealed class Names(IrFunction function) {

    private readonly HashSet<string> _taken = function.Parameters.Concat(function.Locals)
      .Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);

    private readonly List<IrLocal> _made = [];

    public IrFunction Written() {
      var body = this.Block(function.Body);
      return this._made.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals, .. this._made] };
    }

    private IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statement)]);

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      if (statement is IrBlock inner)
        return [this.Block(inner)];

      var expressions = IrTree.Expressions(statement);
      List<IrStmt> first = [];
      if (statement is IrIf or IrDeclare or IrAssign or IrReturn && expressions is [var asked] && Of(asked) is { } compared) {
        var local = this.Named(compared.Dividend);
        first.Add(new IrDeclare(local, compared.Dividend));
        expressions = [compared.Written(new IrLocalRef(local))];
      }

      return [.. first, IrTree.With(statement, expressions, [.. IrTree.Blocks(statement).Select(this.Block)])];
    }

    private IrLocal Named(IrExpr dividend) {
      var plain = IsLength(dividend) ? "length" : "dividend";
      var name = plain;
      for (var number = 2; !this._taken.Add(name); ++number)
        name = $"{plain}${number}";

      var local = new IrLocal(name, dividend.Type);
      this._made.Add(local);
      return local;
    }

  }

}
