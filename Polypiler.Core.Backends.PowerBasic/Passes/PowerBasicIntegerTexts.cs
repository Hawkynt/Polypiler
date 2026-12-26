using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// The ECMA text of a double whose value is an integer by its form (#3623): a number of an integer type
/// made a double, an integral double constant, and the sum, difference, product and negation of those,
/// each with the interval its types and constants give. When every interval lies within the integers a
/// double holds exactly, +-2^53, the double is that integer, and its text is the integer's: the
/// expression is computed as an integer, a <c>LONG</c> when every interval fits one and a <c>QUAD</c>
/// otherwise, and the helpers of the text of an arbitrary double stay out of the program. The negative
/// zero such an expression can make is written <c>0</c> on both ways. Any other double keeps its text.
/// </summary>
public static class PowerBasicIntegerTexts {

  /// <summary>The largest magnitude up to which every integer is a double.</summary>
  private static readonly Int128 _exact = (Int128)1 << 53;

  /// <summary>The module with the texts of its integral doubles written as the texts of integers; the same module when it has none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var rewriting = new Rewriting();
      var body = rewriting.Block(function.Body);
      if (!rewriting.Changed)
        return function;

      changed = true;
      return function with { Body = body };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>The interval of a double that is an integer by its form, every step of it within +-2^53; <see langword="null"/> otherwise.</summary>
  /// <param name="value">The double.</param>
  /// <param name="widest">The largest magnitude of any step.</param>
  internal static (Int128 Min, Int128 Max)? Interval(IrExpr value, ref Int128 widest) {
    (Int128, Int128)? interval = value switch {
      IrConst { Type.Kind: IrTypeKind.F64 } constant => Integral(BitConverter.Int64BitsToDouble(constant.Value)),
      IrConvert { Type.Kind: IrTypeKind.F64, Operand.Type: { IsInteger: true } type } when type.Kind != IrTypeKind.U64
        => (IrOperators.Minimum(type), IrOperators.Maximum(type)),
      IrUnary { Op: IrUnaryOp.Negate, Type.Kind: IrTypeKind.F64 } negation => Interval(negation.Operand, ref widest) is (var min, var max) ? (-max, -min) : null,
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.Kind: IrTypeKind.F64 } binary => Arithmetic(binary, ref widest),
      _ => null
    };
    if (interval is not (var low, var high) || Int128.Abs(low) > _exact || Int128.Abs(high) > _exact)
      return null;

    widest = Int128.Max(widest, Int128.Max(Int128.Abs(low), Int128.Abs(high)));
    return interval;
  }

  private static (Int128, Int128)? Integral(double value)
    => double.IsFinite(value) && Math.Floor(value) == value && Math.Abs(value) <= 9007199254740992.0 ? ((Int128)value, (Int128)value) : null;

  private static (Int128, Int128)? Arithmetic(IrBinary binary, ref Int128 widest) {
    if (Interval(binary.Left, ref widest) is not (var leftMin, var leftMax) || Interval(binary.Right, ref widest) is not (var rightMin, var rightMax))
      return null;

    return binary.Op switch {
      IrBinaryOp.Add => (leftMin + rightMin, leftMax + rightMax),
      IrBinaryOp.Subtract => (leftMin - rightMax, leftMax - rightMin),
      _ => Corners(leftMin * rightMin, leftMin * rightMax, leftMax * rightMin, leftMax * rightMax)
    };
  }

  private static (Int128, Int128) Corners(params Int128[] products) => (products.Min(), products.Max());

  /// <summary>
  /// The double computed as an integer of the type, its steps known to stay within it. Its form is one
  /// <see cref="Interval"/> accepted, so what is no constant, conversion or negation is an operation of two.
  /// An operand is always widened: an <c>i32</c> spans 2^31 in magnitude, past a <c>LONG</c>.
  /// </summary>
  private static IrExpr AsInteger(IrExpr value, IrType type) {
    switch (value) {
      case IrConst constant:
        return new IrConst(type, (long)BitConverter.Int64BitsToDouble(constant.Value));
      case IrConvert conversion:
        return new IrConvert(type, conversion.Operand);
      case IrUnary negation:
        return new IrUnary(IrUnaryOp.Negate, AsInteger(negation.Operand, type));
    }

    var binary = (IrBinary)value;
    return new IrBinary(binary.Op, AsInteger(binary.Left, type), AsInteger(binary.Right, type));
  }

  private sealed class Rewriting {

    public bool Changed { get; private set; }

    public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) => statement is IrBlock block ? this.Block(block)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);

    private IrExpr Expression(IrExpr expression) {
      var operands = IrTree.Operands(expression);
      var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
      if (rebuilt is not IrIntrinsic { Op: IrIntrinsicOp.FormatEcma, Arguments: [{ Type.Kind: IrTypeKind.F64 } value] } text)
        return rebuilt;

      var widest = Int128.Zero;
      if (Interval(value, ref widest) is null)
        return rebuilt;

      this.Changed = true;
      var type = widest <= int.MaxValue ? IrType.I32 : IrType.I64;
      return text with { Arguments = [AsInteger(value, type)] };
    }

  }

}
