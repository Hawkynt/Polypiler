using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The equality and the order a generic definition uses (#3664), which are .NET's Equals and CompareTo: a NaN
  // equals a NaN and is below every number, and the order of two integers narrower than 32 bits is their difference.
  private sealed partial class Writer {

    /// <summary>The equality of a generic definition: Go's <c>==</c>, of floating-point numbers with a NaN equal to a NaN, of two records that of their fields.</summary>
    private GoExpr GenericEquals(IrGenericEquals equality) {
      var type = equality.Left.Type;
      if (type.IsObject)
        return type.ClassType is { IsRecord: true } ? this.StructEquals(new(equality.Left, equality.Right))
          : equality is { Left: not IrNull, Right: not IrNull } && this.MayBeRecord(type) ? this.Inexpressible($"GenericEquals of {type}, which a record implements,")
          : this.Identity(equality.Left, equality.Right, "==");

      var operands = this.Operands(equality.Left, equality.Right);
      return type.IsFloat && !IsNumber(equality.Left) && !IsNumber(equality.Right)
        ? this.CallHelper(GoHelpers.EqualNumbers, IrType.Bool, this.Double(type, operands[0]), this.Double(type, operands[1]))
        : new GoBinary(operands[0], "==", operands[1]) { Type = IrType.Bool };
    }

    /// <summary>The order of a generic definition as a number: the difference of two narrow integers, of any other values -1, 0 or 1.</summary>
    private GoExpr GenericCompare(IrGenericCompare order) {
      var type = order.Left.Type;
      if (type.IsInteger && type.Bits < 32) {
        var operands = this.Operands(order.Left, order.Right);
        return new GoBinary(this.Conversion(IrType.I32, operands[0]), "-", this.Conversion(IrType.I32, operands[1])) { Type = IrType.I32 };
      }

      var compared = this.Compared(order);
      return this.UsesCmp(type) ? this.Conversion(IrType.I32, compared) : compared;
    }

    /// <summary>
    /// The comparison of an order with zero, on either side, which asks for no number: <c>a &lt; b</c> of integers,
    /// <c>cmp.Compare(a, b) &lt; 0</c> of the others; <see langword="null"/> for any other operation.
    /// </summary>
    private GoExpr? OrderTest(IrBinary binary) {
      if (binary is { Left: IrConst { Value: 0 }, Right: IrGenericCompare mirrored } && Mirrored(binary.Op) is { } turned)
        return this.OrderTest(new IrBinary(turned, mirrored, binary.Left));

      if (binary is not { Left: IrGenericCompare order, Right: IrConst { Value: 0 }, Op: >= IrBinaryOp.Equal })
        return null;

      return order.Left.Type.IsInteger
        ? this.Binary(new(binary.Op, order.Left, order.Right))
        : new GoBinary(this.Compared(order), OperatorOf(binary.Op)!, new GoInt(0)) { Type = IrType.Bool };
    }

    /// <summary>The call that gives a number below, at or above zero: <c>cmp.Compare</c>, an <c>int</c>, or the helper, an <c>int32</c>.</summary>
    private GoExpr Compared(IrGenericCompare order) {
      var type = order.Left.Type;
      var operands = this.Operands(order.Left, order.Right);
      if (this.UsesCmp(type))
        return Call(Member("cmp", "Compare"), this.Typed(operands[0], type), operands[1]);

      return type.IsFloat
        ? this.CallHelper(GoHelpers.Compare(IrType.F64), IrType.I32, this.Double(type, operands[0]), this.Double(type, operands[1]))
        : this.CallHelper(GoHelpers.Compare(type.Representation), IrType.I32, operands);
    }

    /// <summary>Whether the package <c>cmp</c> orders the values of a type: numbers, not truth values.</summary>
    private bool UsesCmp(IrType type) => type.IsNumeric && this.Has(GoCapabilities.Cmp);

    /// <summary>A floating-point number as a <c>float64</c>, which holds every <c>float32</c>.</summary>
    private GoExpr Double(IrType type, GoExpr value) => type.Representation == IrType.F64 || IsUntyped(value) ? value : this.Conversion(IrType.F64, value);

    /// <summary>Whether an expression is a constant that is a number, no NaN.</summary>
    private static bool IsNumber(IrExpr expression) => expression is IrConst constant && !double.IsNaN(IrOperators.Float(constant.Type, constant.Value));

    /// <summary>The comparison that says of <c>b</c> and <c>a</c> what one says of <c>a</c> and <c>b</c>; <see langword="null"/> for any other operator.</summary>
    private static IrBinaryOp? Mirrored(IrBinaryOp op) => op switch {
      IrBinaryOp.Less => IrBinaryOp.Greater,
      IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.Greater => IrBinaryOp.Less,
      IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
      IrBinaryOp.Equal or IrBinaryOp.NotEqual => op,
      _ => null
    };

  }

}
