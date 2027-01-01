using System;
using System.Numerics;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>The most subtractions that are faster than the multiplication HotSpot makes of a division by a constant.</summary>
      private const ulong MostSubtractions = 2;

      private JvmDividends _dividends = new();

      /// <summary>
      /// Writes a remainder by a constant without a division where the dividend is small: the dividend itself below the
      /// divisor, a mask of a power of two, and below three times the divisor one or two subtractions, each behind a
      /// comparison: <c>x &gt;= c ? x - c : x</c>. HotSpot makes a conditional move of it where the jump is hard to predict.
      /// A larger one of 64 bits that leaves the sign bit alone is divided without the library for unsigned numbers.
      /// </summary>
      /// <returns>Whether the remainder is written; nothing is when not.</returns>
      private bool EmitSmallRemainder(IrBinary remainder, IrType type) {
        if (JvmDividends.DivisorOf(remainder) is not { } divisor || this.LargestDividend(remainder) is not { } largest)
          return false;

        var subtractions = largest / divisor;
        var isMask = subtractions > 0 && BitOperations.IsPow2(divisor);
        var isDivision = !isMask && subtractions > MostSubtractions;
        // The comparisons and divisions of the JVM read the sign bit as one. What divides an int is chosen elsewhere.
        if (!isMask && subtractions > 0 && largest > (type.IsLong ? long.MaxValue : (ulong)int.MaxValue) || isDivision && !type.IsLong)
          return false;

        this.EmitExpr(remainder.Left);
        var stack = this.VTypeOf(type);
        if (isMask) {
          this.EmitNumber(type, divisor - 1);
          this.Code.EmitOp(type.IsLong ? JvmOpcode.Land : JvmOpcode.Iand, 2, stack);
          return true;
        }

        if (isDivision) {
          this.EmitNumber(type, divisor);
          this.Code.EmitOp(JvmOpcode.Lrem, 2, stack);
          return true;
        }

        for (; subtractions > 0; --subtractions) {
          var isBelow = this.Code.DefineLabel();
          this.Code.EmitDup();
          this.EmitNumber(type, divisor);
          if (type.IsLong)
            this.Code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
          this.Code.EmitBranch(type.IsLong ? JvmOpcode.Iflt : JvmOpcode.IfIcmplt, isBelow);
          this.EmitNumber(type, divisor);
          this.Code.EmitOp(type.IsLong ? JvmOpcode.Lsub : JvmOpcode.Isub, 2, stack);
          this.Code.MarkLabel(isBelow);
        }

        return true;
      }

      private void EmitNumber(IrType type, ulong value) {
        if (type.IsLong)
          this.Code.EmitConstLong(unchecked((long)value));
        else
          this.Code.EmitConstInt(unchecked((int)value));
      }

      /// <summary>The smaller of what holds in the whole method and in front of the statement.</summary>
      private ulong? LargestDividend(IrBinary remainder)
        => (this._bounds.Of(remainder.Left), this._dividends.Of(remainder)) is (ulong everywhere, ulong here) ? Math.Min(everywhere, here) : this._bounds.Of(remainder.Left) ?? this._dividends.Of(remainder);

    }

  }

}
