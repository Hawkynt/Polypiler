using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// <see cref="IrIntrinsicOp.RoundDigits"/> (#4600): the number times a power of ten, rounded in the mode and divided by the power, in the
/// arithmetic of its own type, as <see cref="FloatOperations.RoundDigits"/> defines it.
/// </content>
public static partial class JvmEmitter {

  private sealed partial class HelperBody {

    /// <summary>A constant double, or the float it is.</summary>
    public void Constant(double value, bool single) {
      if (single)
        code.EmitConstFloatBits(BitConverter.SingleToInt32Bits((float)value));
      else
        code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(value));
    }

  }

  private sealed partial class ModuleEmitter {

    private const string PowerOfTenDescriptor = "(II)D";

    /// <summary>
    /// The power of ten of a number of digits up to a largest one, or an <c>ArgumentOutOfRangeException</c>. Every product is an integer
    /// below 2^53, so none is rounded.
    /// </summary>
    private string EnsurePowerOfTenHelper() {
      const string name = "$powerOfTen";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const ushort Digits = 0;
      const ushort Most = 1;
      var code = new JvmCodeBuilder(this._pool, [VType.Int, VType.Int]);
      var body = new HelperBody(code);
      var power = body.Local(VType.Double);
      var (outside, multiply, done) = (body.Label(), body.Label(), body.Label());
      body.Ints(Digits);
      code.EmitBranch(JvmOpcode.Iflt, outside);
      body.Ints(Digits, Most);
      code.EmitBranch(JvmOpcode.IfIcmpgt, outside);
      body.Constant(1, false);
      code.EmitStore(power, VType.Double);
      body.Mark(multiply);
      body.Ints(Digits);
      code.EmitBranch(JvmOpcode.Ifeq, done);
      code.EmitLoad(power, VType.Double);
      body.Constant(10, false);
      code.EmitOp(JvmOpcode.Dmul, 2, VType.Double);
      code.EmitStore(power, VType.Double);
      body.Step(Digits, -1);
      code.EmitGoto(multiply);
      body.Mark(done);
      code.EmitLoad(power, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);
      body.Mark(outside);
      this.ThrowDefault(code, IrExceptionClass.ArgumentOutOfRangeException);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, PowerOfTenDescriptor, code.Build()));
      return name;
    }

    /// <summary>The number of the first parameter rounded by the power of ten of the second one, itself from 1e16 or 1e8 on and for a NaN.</summary>
    private string EnsureRoundDigitsHelper(int mode, bool single) {
      var name = mode switch {
        FloatOperations.RoundToEven => "$roundDigits",
        FloatOperations.RoundAwayFromZero => "$roundDigitsAway",
        FloatOperations.RoundToZero => "$roundDigitsToZero",
        FloatOperations.RoundToNegativeInfinity => "$roundDigitsDown",
        _ => "$roundDigitsUp"
      };
      if (!this._helperNames.TryAdd(single ? name + "F" : name, name))
        return name;

      var type = single ? VType.Float : VType.Double;
      var power = (ushort)type.Slots;
      var code = new JvmCodeBuilder(this._pool, [type, type]);
      var body = new HelperBody(code);
      var (magnitude, scaled, rounded) = (body.Local(VType.Double), body.Local(VType.Double), body.Local(VType.Double));
      var (small, near) = (body.Label(), body.Label());
      body.Magnitude(0, type, magnitude);
      body.JumpReal(magnitude, single ? 1e8 : 1e16, JvmOpcode.Iflt, small);
      code.EmitLoad(0, type);
      code.EmitReturn(single ? JvmOpcode.Freturn : JvmOpcode.Dreturn);

      body.Mark(small);
      code.EmitLoad(0, type);
      code.EmitLoad(power, type);
      code.EmitOp(single ? JvmOpcode.Fmul : JvmOpcode.Dmul, 2, type);
      if (single)
        code.EmitOp(JvmOpcode.F2d, 1, VType.Double);

      if (mode is FloatOperations.RoundAwayFromZero or FloatOperations.RoundToZero) {
        code.EmitStore(scaled, VType.Double);
        body.Magnitude(scaled, VType.Double, magnitude);
        code.EmitLoad(magnitude, VType.Double);
        body.Static("java/lang/Math", "floor", "(D)D", 1, VType.Double);
        code.EmitStore(rounded, VType.Double);
        if (mode == FloatOperations.RoundAwayFromZero) {
          // The difference of a number and its integer is exact.
          code.EmitLoad(magnitude, VType.Double);
          code.EmitLoad(rounded, VType.Double);
          code.EmitOp(JvmOpcode.Dsub, 2, VType.Double);
          body.Constant(0.5, false);
          code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
          code.EmitBranch(JvmOpcode.Iflt, near);
          code.EmitLoad(rounded, VType.Double);
          body.Constant(1, false);
          code.EmitOp(JvmOpcode.Dadd, 2, VType.Double);
          code.EmitStore(rounded, VType.Double);
          body.Mark(near);
        }

        code.EmitLoad(rounded, VType.Double);
        code.EmitLoad(scaled, VType.Double);
        body.Static("java/lang/Math", "copySign", "(DD)D", 2, VType.Double);
      } else {
        body.Static("java/lang/Math", mode == FloatOperations.RoundToEven ? "rint" : mode == FloatOperations.RoundToNegativeInfinity ? "floor" : "ceil", "(D)D", 1, VType.Double);
      }

      if (single)
        code.EmitOp(JvmOpcode.D2f, 1, VType.Float);

      code.EmitLoad(power, type);
      code.EmitOp(single ? JvmOpcode.Fdiv : JvmOpcode.Ddiv, 2, type);
      code.EmitReturn(single ? JvmOpcode.Freturn : JvmOpcode.Dreturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, RoundDigitsDescriptor(single), code.Build()));
      return name;
    }

    private static string RoundDigitsDescriptor(bool single) => single ? "(FF)F" : "(DD)D";

    private sealed partial class MethodContext {

      /// <summary>The value, the power of ten - a constant for a constant number of digits - and the call of the mode's helper.</summary>
      private void EmitRoundDigits(IrIntrinsic intrinsic) {
        var single = intrinsic.Type.Representation == IrType.F32;
        var most = single ? 6 : 15;
        this.EmitExpr(intrinsic.Arguments[0]);
        if (intrinsic.Arguments[1] is IrConst { Value: >= 0 } digits && digits.Value <= most) {
          new HelperBody(this.Code).Constant(double.Parse($"1e{digits.Value}", System.Globalization.CultureInfo.InvariantCulture), single);
        } else {
          this.EmitExpr(intrinsic.Arguments[1]);
          this.Code.EmitConstInt(most);
          this.EmitHelperCall(this._owner.EnsurePowerOfTenHelper(), PowerOfTenDescriptor, 2, VType.Double);
          if (single)
            this.Code.EmitOp(JvmOpcode.D2f, 1, VType.Float);
        }

        var mode = (int)((IrConst)intrinsic.Arguments[2]).Value;
        this.EmitHelperCall(this._owner.EnsureRoundDigitsHelper(mode, single), RoundDigitsDescriptor(single), 2, single ? VType.Float : VType.Double);
      }

    }

  }

}
