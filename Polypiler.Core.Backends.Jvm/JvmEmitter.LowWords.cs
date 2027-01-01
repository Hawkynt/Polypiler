using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The low 32 bits of 64-bit arithmetic, computed on <c>int</c> (#3259). A sum, a difference, a product, a bit
/// operation and a shift to the left carry nothing from a higher bit into a lower one, so the index
/// <c>(int) (i * 4L + 1L)</c> is <c>i * 4 + 1</c>, whatever wraps around. A quotient, a remainder and a shift to the
/// right do: they are computed on <c>int</c> where the range of the operands shows that they fit one (#3731), and stay
/// on <c>long</c> elsewhere, as does whatever traps.
/// </content>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>An <c>i32</c> with the low 32 bits of a 64-bit integer, and how many <c>l2i</c> it takes.</summary>
      private readonly record struct LowWord(IrExpr Value, int Cuts);

      /// <summary>Emits a conversion of a 64-bit integer to a narrower one on <c>int</c>, where that takes no more conversions.</summary>
      /// <param name="operand">The 64-bit integer; it is not emitted yet.</param>
      /// <returns><see langword="true"/> when the low 32 bits are on the stack.</returns>
      private bool TryEmitLowWord(IrExpr operand) {
        var low = this.LowWordOf(operand);
        if (low.Value is IrConvert cut && ReferenceEquals(cut.Operand, operand))
          return false;

        this.EmitExpr(low.Value);
        return true;
      }

      private static LowWord Cut(IrExpr value) => new(new IrConvert(IrType.I32, value, IrConversion.Wrap), 1);

      private static LowWord Over(LowWord operand, Func<IrExpr, IrExpr> operation) => operand with { Value = operation(operand.Value) };

      private LowWord LowWordOf(IrExpr value) => value switch {
        IrConst constant => new(new IrConst(IrType.I32, unchecked((int)constant.Value)), 0),
        IrConvert { Operand.Type.Integral.IsInteger: true } convert when this.KeepsLowBits(convert) => convert.Operand.Type.Integral.IsLong
          ? this.LowWordOf(convert.Operand)
          : new(new IrConvert(IrType.I32, convert.Operand, IrConversion.Wrap), 0),
        IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.BitNot } unary => Over(this.LowWordOf(unary.Operand), low => new IrUnary(unary.Op, low)),
        // A count of 32 and more leaves nothing of the low word, and int would take its lowest five bits (JVMS §6.5 ishl).
        IrBinary { Op: IrBinaryOp.ShiftLeft, Right: IrConst { Value: var count } } shift when (count & 63) < 32
          => Over(this.LowWordOf(shift.Left), low => new IrBinary(IrBinaryOp.ShiftLeft, low, shift.Right)),
        IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary
          => this.LowWordOf(binary),
        IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder } quotient
          when this.IsInt(quotient.Left) && this.IsInt(quotient.Right) && this.NeverOverflows(IrType.I32, quotient.Left, quotient.Right) => this.LowQuotient(quotient),
        // Above bit 31 of an int stand copies of its sign, or zeros of a number that has none.
        IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: IrConst { Value: var count } } shift
          when this.IsInt(shift.Left) && (shift.Op == IrBinaryOp.ShiftRight || this._bounds.IsNeverNegative(shift.Left))
          => Over(this.LowWordOf(shift.Left), low => new IrBinary(IrBinaryOp.ShiftRight, low, new IrConst(IrType.I32, Math.Min((int)count & 63, 31)))),
        IrConditional choice when this.LowWordOf(choice.WhenTrue) is { Cuts: 0 } whenTrue && this.LowWordOf(choice.WhenFalse) is { Cuts: 0 } whenFalse
          => new(new IrConditional(choice.Condition, whenTrue.Value, whenFalse.Value), 0),
        _ => Cut(value)
      };

      private LowWord LowWordOf(IrBinary binary) {
        var (left, right) = (this.LowWordOf(binary.Left), this.LowWordOf(binary.Right));
        // Two longs are one operation and one conversion on long, two conversions and one operation on int.
        if (left.Cuts + right.Cuts > 1)
          return Cut(binary);

        // The mask of an unsigned word keeps every bit that is left.
        return binary.Op == IrBinaryOp.And && right.Value is IrConst { Value: -1 }
          ? left
          : new(new IrBinary(binary.Op, left.Value, right.Value), left.Cuts + right.Cuts);
      }

      private LowWord LowQuotient(IrBinary quotient) {
        var low = this.LowWordOf(quotient);
        if (low.Value is IrBinary narrow)
          this._dividends.Replace(quotient, narrow);

        return low;
      }

      /// <summary>Whether an <c>int</c> holds every value of an integer.</summary>
      private bool IsInt(IrExpr value) => this._bounds.Fits(value, IrType.I32);

      /// <summary>A comparison of two 64-bit integers as one of <c>int</c>s where both fit and are no <c>long</c> yet; any other as it is.</summary>
      private IrBinary OnInt(IrBinary comparison)
        => comparison.Left.Type.Integral is { IsInteger: true, IsLong: true } && this.IsInt(comparison.Left) && this.IsInt(comparison.Right)
          && this.LowWordOf(comparison.Left) is { Cuts: 0 } left && this.LowWordOf(comparison.Right) is { Cuts: 0 } right
          ? new(comparison.Op, left.Value, right.Value)
          : comparison;

      /// <summary>Whether a conversion to a 64-bit integer gives its operand and never traps.</summary>
      private bool KeepsLowBits(IrConvert convert)
        => convert.Contract == IrConversion.Wrap
          || IrOperators.Contains(convert.Type.Integral, convert.Operand.Type.Integral)
          || this._bounds.Of(convert.Operand) <= (ulong)IrOperators.Maximum(convert.Type.Integral);

    }

  }

}
