using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Polypiler.Core.IR;

/// <summary>
/// O0030, the expressions of integral floating-point numbers as integers (#264, the slice of the expression
/// tree): a conversion of an <c>f64</c> expression to an integer, and a comparison of two, whose every
/// leaf is an integer of at most 32 bits made a float or a constant without a fraction, and whose every
/// node is <c>+</c>, <c>-</c>, <c>*</c>, a negation or a remainder by a divisor that cannot be 0, is
/// computed in the integer type a target gives instead. Each value of such a tree, every partial result
/// included, lies by its interval inside <c>±2^53</c>, where a double holds every integer exactly, so the
/// float operation rounded nothing and the integer operation gives the same number. A remainder of
/// doubles has the sign of the dividend, as the IR's integer remainder; a zero of either sign converts to
/// the integer 0 and compares equal to 0, so the sign of a zero, the one thing the integers lose, is never
/// seen. The conversion keeps its contract, which an integer outside the type meets as the float did.
/// </summary>
public static class IrIntegralFloats {

  /// <summary>The largest magnitude every value of a tree keeps: below it a double holds every integer.</summary>
  private static readonly BigInteger Limit = BigInteger.One << 53;

  /// <summary>The module with the integral float expressions in it computed as integers; the module itself when it has none.</summary>
  /// <param name="module">The module.</param>
  /// <param name="integer">The integer type the trees are computed in: <see cref="IrType.BigInt"/> or <see cref="IrType.I64"/>.</param>
  /// <returns>The module.</returns>
  public static IrModule Lower(IrModule module, IrType integer) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(integer);
    if (integer != IrType.BigInt && integer != IrType.I64)
      throw new ArgumentException("The trees are computed in a bigint or a 64-bit integer.", nameof(integer));

    var changed = false;
    var functions = module.Functions.Select(function => {
      var body = Block(function.Body, integer);
      if (ReferenceEquals(body, function.Body))
        return function;

      changed = true;
      return function with { Body = body };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  private static IrBlock Block(IrBlock block, IrType integer) {
    var statements = block.Statements.Select(statement => Statement(statement, integer)).ToList();
    return statements.Zip(block.Statements).All(pair => ReferenceEquals(pair.First, pair.Second)) ? block : block with { Statements = statements };
  }

  private static IrStmt Statement(IrStmt statement, IrType integer) {
    if (statement is IrBlock nested)
      return Block(nested, integer);

    var expressions = IrTree.Expressions(statement).ToList();
    var blocks = IrTree.Blocks(statement).ToList();
    var mapped = expressions.Select(expression => Expression(expression, integer)).ToList();
    var inner = blocks.Select(block => Block(block, integer)).ToList();
    if (mapped.Zip(expressions).All(pair => ReferenceEquals(pair.First, pair.Second)) && inner.Zip(blocks).All(pair => ReferenceEquals(pair.First, pair.Second)))
      return statement;

    return IrTree.With(statement, mapped, inner);
  }

  /// <summary>An expression with the trees in it computed as integers, from the outside in.</summary>
  private static IrExpr Expression(IrExpr expression, IrType integer) {
    switch (expression) {
      case IrConvert { Type.IsInteger: true, Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion
        when conversion.Type != IrType.BigInt && Node(operand) && Range(operand) is var (low, high)
          && (Inside(low, high, conversion.Type) || conversion.Contract != IrConversion.Saturate):
        // A value the type holds converts alike under every contract; a saturation of one it does not stays a float's.
        return conversion with { Operand = Integer(operand, integer), Contract = Inside(low, high, conversion.Type) ? IrConversion.Wrap : conversion.Contract };
      case IrBinary {
        Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual,
        Left.Type.Kind: IrTypeKind.F64, Right.Type.Kind: IrTypeKind.F64
      } comparison
        when (Node(comparison.Left) || Node(comparison.Right)) && Range(comparison.Left) is not null && Range(comparison.Right) is not null:
        return comparison with { Left = Integer(comparison.Left, integer), Right = Integer(comparison.Right, integer) };
      case IrLambda:
        return expression;
    }

    var operands = IrTree.Operands(expression);
    if (operands.Count == 0)
      return expression;

    var mapped = operands.Select(operand => Expression(operand, integer)).ToList();
    return mapped.Zip(operands).All(pair => ReferenceEquals(pair.First, pair.Second)) ? expression : IrTree.With(expression, mapped);
  }

  /// <summary>Whether an expression is an operation of a tree, not a leaf alone: a leaf converted is no float arithmetic saved.</summary>
  private static bool Node(IrExpr expression) => expression is IrBinary or IrUnary;

  /// <summary>
  /// The interval of an integral tree, with every partial result inside <see cref="Limit"/>; <see langword="null"/>
  /// for an expression that is none.
  /// </summary>
  internal static (BigInteger Low, BigInteger High)? Range(IrExpr expression) {
    var range = expression switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand.Type: { IsInteger: true, Bits: <= 32 } from } when from != IrType.BigInt => Of(from),
      IrConst { Type.Kind: IrTypeKind.F64 } constant => Integral(BitConverter.Int64BitsToDouble(constant.Value)),
      IrUnary { Op: IrUnaryOp.Negate, Operand: var operand } => Range(operand) is var (low, high) ? (-high, -low) : null,
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => Binary(binary),
      _ => null
    };
    return range is var (lowest, highest) && BigInteger.Abs(lowest) < Limit && BigInteger.Abs(highest) < Limit ? range : null;
  }

  private static (BigInteger Low, BigInteger High)? Binary(IrBinary binary) {
    if (Range(binary.Left) is not var (a, b) || Range(binary.Right) is not var (c, d))
      return null;

    switch (binary.Op) {
      case IrBinaryOp.Add:
        return (a + c, b + d);
      case IrBinaryOp.Subtract:
        return (a - d, b - c);
      case IrBinaryOp.Multiply:
        BigInteger[] products = [a * c, a * d, b * c, b * d];
        return (products.Min(), products.Max());
      case IrBinaryOp.Remainder when c > 0 || d < 0:
        // |r| < |divisor|, with the sign of the dividend.
        var most = BigInteger.Max(BigInteger.Abs(c), BigInteger.Abs(d)) - 1;
        return (a >= 0 ? BigInteger.Zero : BigInteger.Max(-most, a), b <= 0 ? BigInteger.Zero : BigInteger.Min(most, b));
      default:
        return null;
    }
  }

  /// <summary>Whether an interval lies inside the values of an integer type.</summary>
  private static bool Inside(BigInteger low, BigInteger high, IrType type) => Of(type) is var (least, most) && low >= least && high <= most;

  private static (BigInteger, BigInteger) Of(IrType type) => type.IsSigned
    ? (-(BigInteger.One << (type.Bits - 1)), (BigInteger.One << (type.Bits - 1)) - 1)
    : (BigInteger.Zero, (BigInteger.One << type.Bits) - 1);

  private static (BigInteger, BigInteger)? Integral(double value) {
    if (!double.IsFinite(value) || Math.Truncate(value) != value || Math.Abs(value) >= 9007199254740992.0)
      return null;

    var integral = new BigInteger(value);
    return (integral, integral);
  }

  /// <summary>An integral tree as the same operations on integers of a type.</summary>
  private static IrExpr Integer(IrExpr expression, IrType integer) => expression switch {
    IrConvert { Operand: var operand } => new IrConvert(integer, Expression(operand, integer)),
    IrConst constant when integer == IrType.BigInt => new IrBigConst(new BigInteger(BitConverter.Int64BitsToDouble(constant.Value))),
    IrConst constant => new IrConst(integer, (long)BitConverter.Int64BitsToDouble(constant.Value)),
    IrUnary unary => new IrUnary(unary.Op, Integer(unary.Operand, integer)),
    _ => Integer((IrBinary)expression, integer)
  };

  private static IrBinary Integer(IrBinary binary, IrType integer) => new(binary.Op, Integer(binary.Left, integer), Integer(binary.Right, integer));

}
