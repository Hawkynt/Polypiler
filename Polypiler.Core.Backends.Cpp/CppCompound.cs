using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What an assignment does where it gives a place an operation on the place itself (#3522): <c>x = x ^ y</c>, which C++
/// writes <c>x ^= y</c>. The right side runs first there and the place is evaluated once. An old value the right side
/// may change is read in front of the statement already (<see cref="CppOperandOrder"/>), so the place reads the
/// same before and behind it.
/// </summary>
/// <param name="Op">The operation.</param>
/// <param name="Operand">What stands beside the place, without the conversions the place makes good.</param>
internal sealed record CppCompound(IrBinaryOp Op, IrExpr Operand) {

  /// <summary>The largest count a number of fewer bits is shifted left by: an <c>int</c> holds the result.</summary>
  private const int MostNarrowShift = 15;

  /// <summary>The operation an assignment of a number is, or <see langword="null"/>.</summary>
  /// <param name="place">The place as it is read.</param>
  /// <param name="value">What it is given.</param>
  /// <param name="areSignedShiftsDefined">Whether C++ defines the shifts of every signed number, as it does since C++20.</param>
  public static CppCompound? Of(IrExpr place, IrExpr value, bool areSignedShiftsDefined) {
    var type = place.Type;
    if (type.IsFloat)
      return value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Divide } sum && IsSame(sum.Left, place) ? new(sum.Op, sum.Right) : null;
    // An enum of C++ has no operators.
    if (!IsNumber(type) || Low(value, type.Bits) is not IrBinary binary || !IsNumber(binary.Type))
      return null;

    var isLeft = IsSame(Low(binary.Left, type.Bits), place);
    switch (binary.Op) {
      case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical:
        return isLeft && IsShift(place, binary, areSignedShiftsDefined) ? new(binary.Op, binary.Right) : null;
      case IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor when isLeft:
        return new(binary.Op, Low(binary.Right, type.Bits));
      case IrBinaryOp.Add or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor when IsSame(Low(binary.Right, type.Bits), place):
        return new(binary.Op, Low(binary.Left, type.Bits));
      default:
        return null;
    }
  }

  /// <summary>Whether the shift of C++ in the type it gives the place has the low bits of the one of the IR.</summary>
  private static bool IsShift(IrExpr place, IrBinary shift, bool areSignedShiftsDefined) {
    var type = place.Type;
    var isLeft = shift.Op == IrBinaryOp.ShiftLeft;
    // What is narrower is an int from 0 on in both.
    if (type.Bits < 32)
      return !type.IsSigned && shift.Type.Bits == 32 && (isLeft
        ? shift.Right is IrConst { Value: >= 0 and <= MostNarrowShift }
        : shift.Left is IrConvert { Operand: var widened } && IsSame(widened, place));
    if (shift.Type.Bits != type.Bits)
      return false;
    if (isLeft)
      return !type.IsSigned || areSignedShiftsDefined;

    var takesSign = shift.Op == IrBinaryOp.ShiftRight && shift.Type.IsSigned;
    return takesSign == type.IsSigned && (!takesSign || areSignedShiftsDefined);
  }

  private static bool IsNumber(IrType type) => type is { IsInteger: true, IsEnum: false };

  /// <summary>A value without the conversions around it that keep its low bits.</summary>
  private static IrExpr Low(IrExpr value, int bits) {
    while (value is IrConvert { Contract: not IrConversion.Trap, Operand: var operand } && IsNumber(value.Type) && IsNumber(operand.Type) && operand.Type.Bits >= bits)
      value = operand;
    return value;
  }

  /// <summary>Whether two expressions read one place, or the same value, whenever nothing is written between them. What has an effect is never the same twice.</summary>
  /// <param name="left">One expression.</param>
  /// <param name="right">The other one.</param>
  public static bool IsSame(IrExpr left, IrExpr right) => left.Type == right.Type && (left, right) switch {
    (IrConst a, IrConst b) => a.Value == b.Value,
    (IrLocalRef a, IrLocalRef b) => a.Local == b.Local,
    (IrGlobalRef a, IrGlobalRef b) => ReferenceEquals(a.Global, b.Global),
    (IrRefLoad a, IrRefLoad b) => a.Reference == b.Reference,
    (IrConstRef a, IrConstRef b) => ReferenceEquals(a.Constant, b.Constant),
    (IrFieldLoad a, IrFieldLoad b) => ReferenceEquals(a.Field, b.Field),
    (IrArrayLoad a, IrArrayLoad) => !a.Array.Type.IsVolatile,
    (IrArrayLength, IrArrayLength) => true,
    (IrCollection a, IrCollection b) => a.Op == b.Op && a.Op is IrCollectionOp.ListGet or IrCollectionOp.ListCount,
    (IrUnary a, IrUnary b) => a.Op == b.Op,
    (IrBinary a, IrBinary b) => a.Op == b.Op,
    (IrConvert a, IrConvert b) => a.Contract == b.Contract,
    _ => false
  } && IrTree.Operands(left).Zip(IrTree.Operands(right)).All(pair => IsSame(pair.First, pair.Second));

}
