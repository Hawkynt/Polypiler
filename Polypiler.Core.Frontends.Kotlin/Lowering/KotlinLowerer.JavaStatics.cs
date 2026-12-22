using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The static functions of <c>java.lang.Integer</c>, <c>java.lang.Long</c> and <c>System.arraycopy</c>
/// that Kotlin code on the JVM calls directly (#2589), as the Java SE API specification defines them:
/// the counts and the order of the bits, the sign, the comparison, and the copy between arrays.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>A call of <c>Integer.f(…)</c>, <c>Long.f(…)</c> or <c>System.arraycopy(…)</c>; <see langword="null"/> where the receiver names no such class.</summary>
  private IrExpr? JavaStatic(KMember member, KCall call) {
    var owner = member.Receiver switch {
      KName { Name: var name } when this.Scope.Find(name) is null && this.TypeNamed(name) is null => name,
      KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "lang" }, Name: var qualified } => qualified,
      _ => null
    };
    if (owner is null || call.Trailing is not null)
      return null;

    var type = owner switch { "Integer" => IrType.I32, "Long" => IrType.I64, _ => null };
    var arguments = call.Arguments;
    if (owner == "System" && member.Name == "arraycopy" && arguments.Count == 5) {
      var source = this.Value(this.Expression(arguments[0], null));
      if (!source.Type.IsArray)
        throw Refuse(KotlinFrontend.Memory, arguments[0], $"System.arraycopy of a {Spelled(source.Type)}, which is no array");

      var target = this.Value(this.Expression(arguments[2], source.Type));
      if (target.Type != source.Type)
        throw Refuse(KotlinFrontend.Memory, arguments[2], $"System.arraycopy of a {Spelled(source.Type)} into a {Spelled(target.Type)}");

      IrExpr Int(int index) => this.Coerce(this.Expression(arguments[index], IrType.I32), IrType.I32, arguments[index]);
      return new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, Int(1), target, Int(3), Int(4)]);
    }

    if (owner == "Character" && member.Name == "toChars" && arguments.Count == 1)
      return new IrCall(this.CodeUnitsOfCodePoint(), IrType.Array(IrType.U16), [this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0])]);

    if (type is null)
      return null;

    IrExpr Value(int index) => this.Coerce(this.Expression(arguments[index], type), type, arguments[index]);
    switch (member.Name, arguments.Count) {
      case ("numberOfLeadingZeros", 1):
        return new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [Value(0)]);
      case ("numberOfTrailingZeros", 1):
        return new IrIntrinsic(IrIntrinsicOp.TrailingZeroCount, IrType.I32, [Value(0)]);
      case ("bitCount", 1):
        return new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [Value(0)]);
      case ("reverse", 1):
        return new IrIntrinsic(IrIntrinsicOp.BitReverse, type, [Value(0)]);
      case ("signum", 1):
        return new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [Value(0)]);
      case ("rotateLeft" or "rotateRight", 2):
        return new IrIntrinsic(member.Name == "rotateLeft" ? IrIntrinsicOp.RotateLeft : IrIntrinsicOp.RotateRight, type,
          [Value(0), this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1])]);
      case ("lowestOneBit", 1): {
        var value = this.Once(Value(0), "value");
        return new IrBinary(IrBinaryOp.And, value, new IrUnary(IrUnaryOp.Negate, value));
      }
      case ("highestOneBit", 1): {
        // 0 has no bit set; otherwise the top bit shifted right past the leading zeros.
        var value = this.Once(Value(0), "value");
        var top = new IrConst(type, type == IrType.I32 ? int.MinValue : long.MinValue);
        return new IrConditional(new IrBinary(IrBinaryOp.Equal, value, new IrConst(type, 0)), new IrConst(type, 0),
          new IrBinary(IrBinaryOp.ShiftRightLogical, top, new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [value])));
      }
      case ("compare", 2): {
        var (left, right) = (this.Once(Value(0), "left"), this.Once(Value(1), "right"));
        return new IrConditional(new IrBinary(IrBinaryOp.Less, left, right), Integer(-1),
          new IrConditional(new IrBinary(IrBinaryOp.Equal, left, right), Integer(0), Integer(1)));
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, $"the function '{owner}.{member.Name}' of java.lang is outside the imported subset");
    }
  }

}
