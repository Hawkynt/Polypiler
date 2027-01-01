using System.Numerics;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>
      /// Divides an unsigned number by a constant without the library (#4279), whose call HotSpot compiles to a division
      /// of the processor: by a power of two with a shift or a mask, a <c>u32</c> by any other constant that is an
      /// <c>int</c> as a <c>long</c>, which HotSpot multiplies.
      /// </summary>
      /// <returns>Whether the quotient or remainder is written; nothing is when not.</returns>
      private bool EmitUnsignedByConstant(bool isDiv, IrType type, IrExpr left, IrExpr right) {
        if (type.IsSigned || right is not IrConst constant)
          return false;

        var divisor = type.IsLong ? unchecked((ulong)constant.Value) : unchecked((uint)constant.Value);
        var isPowerOfTwo = BitOperations.IsPow2(divisor);
        if (!isPowerOfTwo && (type.IsLong || divisor is 0 or > int.MaxValue))
          return false;

        this.EmitExpr(left);
        if (!isPowerOfTwo) {
          this.Code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
          this.Code.EmitConstLong(uint.MaxValue);
          this.Code.EmitOp(JvmOpcode.Land, 2, VType.Long);
          this.Code.EmitConstLong((long)divisor);
          this.Code.EmitOp(isDiv ? JvmOpcode.Ldiv : JvmOpcode.Lrem, 2, VType.Long);
          this.Code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
          return true;
        }

        var stack = this.VTypeOf(type);
        if (isDiv) {
          if (divisor == 1)
            return true;

          this.Code.EmitConstInt(BitOperations.Log2(divisor));
          this.Code.EmitOp(type.IsLong ? JvmOpcode.Lushr : JvmOpcode.Iushr, 2, stack);
        } else if (type.IsLong) {
          this.Code.EmitConstLong(unchecked((long)(divisor - 1)));
          this.Code.EmitOp(JvmOpcode.Land, 2, stack);
        } else {
          this.Code.EmitConstInt((int)(divisor - 1));
          this.Code.EmitOp(JvmOpcode.Iand, 2, stack);
        }

        return true;
      }

    }

  }

}
