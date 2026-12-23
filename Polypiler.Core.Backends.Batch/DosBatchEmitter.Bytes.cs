using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    private sealed partial class FnEmitContext {

      // === Operations on bytes (ADR 0303) ===
      //
      // An operation whose operands lie within a byte, and whose result does, is a truth value or is cut
      // back to a byte, is computed on the two lowest digits alone: YX the high digit, YY the low. Its
      // result has the six digits above zero; one cut back loses them anyway.

      private const string _byteHigh = "YX";
      private const string _byteLow = "YY";
      private const string _byteCount = "YC";

      private IReadOnlySet<IrExpr>? _byteOperations;

      private bool OnBytes(IrExpr node)
        => (this._byteOperations ??= NarrowIntegerLibrary.ByteOperations(this._fn.Body)).Contains(node);

      private static bool IsOrder(IrBinaryOp op) => op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual;

      /// <summary>The value of an operation on bytes, or <see langword="null"/> for one that is not.</summary>
      private SlotRef? EmitByteBinary(IrBinary binary, int slot) {
        if (binary.Op is IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder || !this.OnBytes(binary))
          return null;

        if (this.EmitByteWithConstant(binary, slot) is { } folded)
          return folded;

        var (left, right) = this.EmitByteOperands(binary, slot);
        if (IsOrder(binary.Op)) {
          var truth = this.GetTemp(slot, false);
          this.EmitByteCompare(left, right);
          this.EmitCompareFlagToBool(binary.Op, truth.Lo);
          return truth;
        }

        if (binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual) {
          var truth = this.GetTemp(slot, false);
          var differ = this._w.Label();
          var done = this._w.Label();
          this._w.Line($"IF NOT {Read(Digit(left, 6))}{Read(Digit(left, 7))}=={Read(Digit(right, 6))}{Read(Digit(right, 7))} GOTO {differ}");
          this._w.EmitLoadConst32(truth.Lo, binary.Op == IrBinaryOp.Equal ? 1 : 0);
          this._w.Jump(done);
          this._w.Mark(differ);
          this._w.EmitLoadConst32(truth.Lo, binary.Op == IrBinaryOp.Equal ? 0 : 1);
          this._w.Mark(done);
          return truth;
        }

        this.ReserveByteDigits();
        switch (binary.Op) {
          case IrBinaryOp.Add:
          case IrBinaryOp.AddChecked:
            this.EmitByteAdd(Read(Digit(left, 6)), Read(Digit(left, 7)), Read(Digit(right, 6)), Read(Digit(right, 7)), "0");
            break;
          case IrBinaryOp.Subtract:
          case IrBinaryOp.SubtractChecked:
            this.EmitByteSubtract(Read(Digit(left, 6)), Read(Digit(left, 7)), Digit(right, 6), Digit(right, 7));
            break;
          case IrBinaryOp.And:
          case IrBinaryOp.Or:
          case IrBinaryOp.Xor: {
            var table = binary.Op switch { IrBinaryOp.And => "B", IrBinaryOp.Or => "O", _ => "X" };
            if (binary.Op == IrBinaryOp.And) this._w.RequireAnd();
            else if (binary.Op == IrBinaryOp.Or) this._w.RequireOr();
            else this._w.RequireXor();
            this._w.EmitBitwiseNibble(table, Read(Digit(left, 7)), Read(Digit(right, 7)), this._w.Label());
            this._w.Set(_byteLow, Read(_digitResult));
            this._w.EmitBitwiseNibble(table, Read(Digit(left, 6)), Read(Digit(right, 6)), this._w.Label());
            this._w.Set(_byteHigh, Read(_digitResult));
            break;
          }
          case IrBinaryOp.ShiftLeft:
          case IrBinaryOp.ShiftRight:
          case IrBinaryOp.ShiftRightLogical:
            this.EmitByteShift(left, right, binary.Op == IrBinaryOp.ShiftLeft, binary.Left.Type.IsLong);
            break;
          default:
            throw new System.NotSupportedException($"Batch: no operation on bytes for {binary.Op}");
        }

        return this.StoreByte(slot, binary.Type.IsLong);
      }

      /// <summary>
      /// A bitwise operation with a constant byte, digit by digit: a digit of the constant that keeps or
      /// sets the other's is no lookup; or a shift by a constant count: whole digits moved, then single
      /// shifts. <see langword="null"/> for an operation that has no constant operand of that kind.
      /// </summary>
      private SlotRef? EmitByteWithConstant(IrBinary binary, int slot) {
        var bitwise = binary.Op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor;
        var shift = binary.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical;
        var (variable, constant) = (binary.Left, binary.Right) switch {
          (var left, IrConst right) when bitwise || shift => (left, right),
          (IrConst left, var right) when bitwise => (right, left),
          _ => (null, null)
        };
        if (variable is null || constant is null)
          return null;

        var value = this.EmitExpr(variable, slot);
        this.ReserveByteDigits();
        if (shift) {
          var count = (int)(constant.Value & (binary.Left.Type.IsLong ? 63 : 31));
          this.EmitByteShiftBy(value.Lo, count, binary.Op == IrBinaryOp.ShiftLeft);
        } else {
          var bits = (int)(constant.Value & 0xFF);
          this.EmitDigitWithConstant(binary.Op, Digit(value.Lo, 7), bits & 0xF, _byteLow);
          this.EmitDigitWithConstant(binary.Op, Digit(value.Lo, 6), bits >> 4, _byteHigh);
        }

        return this.StoreByte(slot, binary.Type.IsLong);
      }

      /// <summary>A digit combined with a constant digit into a target: kept, set, cleared, complemented or looked up.</summary>
      private void EmitDigitWithConstant(IrBinaryOp op, string digit, int constant, string target) {
        var hex = _hex[constant].ToString();
        switch (op, constant) {
          case (IrBinaryOp.And, 0xF):
          case (IrBinaryOp.Or or IrBinaryOp.Xor, 0):
            this._w.Set(target, Read(digit));
            return;
          case (IrBinaryOp.And, 0):
          case (IrBinaryOp.Or, 0xF):
            this._w.Set(target, hex);
            return;
          case (IrBinaryOp.Xor, 0xF):
            this.EmitComplement(digit, target);
            return;
        }

        if (op == IrBinaryOp.And) this._w.RequireAnd();
        else if (op == IrBinaryOp.Or) this._w.RequireOr();
        else this._w.RequireXor();
        this._w.EmitBitwiseNibble(op switch { IrBinaryOp.And => "B", IrBinaryOp.Or => "O", _ => "X" }, Read(digit), hex, this._w.Label());
        this._w.Set(target, Read(_digitResult));
      }

      /// <summary>YX YY become a byte shifted by a constant count, already masked: four bits a whole digit, the rest single shifts.</summary>
      private void EmitByteShiftBy(string value, int count, bool left) {
        if (count >= 8) {
          this._w.Set(_byteHigh, "0");
          this._w.Set(_byteLow, "0");
          return;
        }

        if (count >= 4) {
          this._w.Set(left ? _byteHigh : _byteLow, Read(Digit(value, left ? 7 : 6)));
          this._w.Set(left ? _byteLow : _byteHigh, "0");
          count -= 4;
        } else {
          this._w.Set(_byteHigh, Read(Digit(value, 6)));
          this._w.Set(_byteLow, Read(Digit(value, 7)));
        }

        if (count > 0) {
          if (left) this._w.RequireShiftLeft(); else this._w.RequireShiftRight();
        }

        for (var step = 0; step < count; ++step)
          this.EmitByteShiftOnce(left);
      }

      /// <summary>YX YY shifted by one bit, a zero coming in.</summary>
      private void EmitByteShiftOnce(bool left) {
        this._w.Set(_carry, "0");
        foreach (var digit in left ? new[] { _byteLow, _byteHigh } : new[] { _byteHigh, _byteLow }) {
          var resume = this._w.Label();
          this._w.Set(_continuation, resume);
          this._w.Jump($"{(left ? "KL" : "KR")}{Read(digit)}{Read(_carry)}");
          this._w.Mark(resume);
          this._w.Set(digit, Read(_digitResult));
        }
      }

      /// <summary>The value of a negation or a complement of a byte cut back to one, or <see langword="null"/>.</summary>
      private SlotRef? EmitByteUnary(IrUnary unary, int slot) {
        if (unary.Op == IrUnaryOp.LogicalNot || !this.OnBytes(unary))
          return null;

        var operand = this.EmitExpr(unary.Operand, slot);
        this.ReserveByteDigits();
        if (unary.Op == IrUnaryOp.BitNot) {
          this.EmitComplement(Digit(operand.Lo, 7), _byteLow);
          this.EmitComplement(Digit(operand.Lo, 6), _byteHigh);
        } else {
          this.EmitByteSubtract("0", "0", Digit(operand.Lo, 6), Digit(operand.Lo, 7));
        }

        return this.StoreByte(slot, unary.Type.IsLong);
      }

      /// <summary>Branches on an order of two bytes; <see langword="false"/> for a condition that is none.</summary>
      private bool EmitByteBranch(IrExpr condition, string yes, string no, int slot) {
        if (condition is not IrBinary binary || !IsOrder(binary.Op) || !this.OnBytes(binary))
          return false;

        var (left, right) = this.EmitByteOperands(binary, slot);
        this.EmitByteCompare(left, right);
        switch (binary.Op) {
          case IrBinaryOp.Less: this._w.Line($"IF %PLYF%==L GOTO {yes}"); break;
          case IrBinaryOp.LessOrEqual: this._w.Line($"IF NOT %PLYF%==G GOTO {yes}"); break;
          case IrBinaryOp.Greater: this._w.Line($"IF %PLYF%==G GOTO {yes}"); break;
          default: this._w.Line($"IF NOT %PLYF%==L GOTO {yes}"); break;
        }

        this._w.Jump(no);
        return true;
      }

      /// <summary>Evaluates both operands; the left is kept in the slot of the result while the right is evaluated.</summary>
      private (string Left, string Right) EmitByteOperands(IrBinary binary, int slot) {
        var lhs = this.EmitExpr(binary.Left, slot);
        var saved = this.GetTemp(slot, false);
        if (saved.Lo != lhs.Lo) {
          this._w.Set(Digit(saved.Lo, 6), Read(Digit(lhs.Lo, 6)));
          this._w.Set(Digit(saved.Lo, 7), Read(Digit(lhs.Lo, 7)));
        }

        var rhs = this.EmitExpr(binary.Right, slot + 1);
        return (saved.Lo, rhs.Lo);
      }

      private void ReserveByteDigits() {
        this._w.ReserveVar(_byteHigh, 1);
        this._w.ReserveVar(_byteLow, 1);
      }

      /// <summary>PLYF becomes L, E or G as the left byte is below, equal to or above the right.</summary>
      private void EmitByteCompare(string left, string right) {
        this._w.RequireCompare();
        var done = this._w.Label();
        this._w.EmitCompareNibble(Read(Digit(left, 6)), Read(Digit(right, 6)), this._w.Label());
        this._w.Line($"IF NOT %PLYF%==E GOTO {done}");
        this._w.EmitCompareNibble(Read(Digit(left, 7)), Read(Digit(right, 7)), this._w.Label());
        this._w.Mark(done);
      }

      /// <summary>YX YY become the sum of two bytes and a carry in, cut to a byte.</summary>
      private void EmitByteAdd(string leftHigh, string leftLow, string rightHigh, string rightLow, string carry) {
        this._w.RequireAdder();
        this._w.Set(_carry, carry);
        this._w.EmitAddNibble(leftLow, rightLow, this._w.Label());
        this._w.Set(_byteLow, Read(_digitResult));
        this._w.EmitAddNibble(leftHigh, rightHigh, this._w.Label());
        this._w.Set(_byteHigh, Read(_digitResult));
      }

      /// <summary>YX YY become the difference of two bytes cut to a byte: the left, the complement of the right and one.</summary>
      private void EmitByteSubtract(string leftHigh, string leftLow, string rightHigh, string rightLow) {
        this.EmitComplement(rightLow, _byteLow);
        this.EmitComplement(rightHigh, _byteHigh);
        this.EmitByteAdd(leftHigh, leftLow, Read(_byteHigh), Read(_byteLow), "1");
      }

      private void EmitComplement(string digit, string target) {
        this._w.RequireNot();
        var resume = this._w.Label();
        this._w.Set(_continuation, resume);
        this._w.Jump($"N{Read(digit)}");
        this._w.Mark(resume);
        this._w.Set(target, Read(_digitResult));
      }

      /// <summary>
      /// YX YY become a byte shifted by a count masked as the operation masks it (to 5 bits, 6 for a long):
      /// zero for a count of 8 or more, else that many single shifts.
      /// </summary>
      private void EmitByteShift(string value, string count, bool left, bool isLong) {
        if (left) this._w.RequireShiftLeft(); else this._w.RequireShiftRight();
        this._w.RequireDec();
        this._w.ReserveVar(_byteCount, 1);
        var zero = this._w.Label();
        var loop = this._w.Label();
        var done = this._w.Label();
        this._w.Set(_byteHigh, Read(Digit(value, 6)));
        this._w.Set(_byteLow, Read(Digit(value, 7)));
        this._w.Set(_byteCount, "0");
        var beyond = isLong ? "1 2 3 5 6 7 9 A B D E F" : "1 3 5 7 9 B D F";
        this._w.Line($"FOR %%H IN ({beyond}) DO IF {Read(Digit(count, 6))}==%%H SET {_byteCount}=8");
        this._w.Line($"IF {Read(_byteCount)}==8 GOTO {zero}");
        this._w.Set(_byteCount, Read(Digit(count, 7)));
        this._w.Line($"FOR %%H IN (9 A B C D E F) DO IF {Read(_byteCount)}==%%H SET {_byteCount}=8");
        this._w.Line($"IF {Read(_byteCount)}==8 GOTO {zero}");
        this._w.Mark(loop);
        this._w.Line($"IF {Read(_byteCount)}==0 GOTO {done}");
        this.EmitByteShiftOnce(left);
        var decremented = this._w.Label();
        this._w.Set(_continuation, decremented);
        this._w.Jump($"DN{Read(_byteCount)}");
        this._w.Mark(decremented);
        this._w.Set(_byteCount, Read(_digitResult));
        this._w.Jump(loop);
        this._w.Mark(zero);
        this._w.Set(_byteHigh, "0");
        this._w.Set(_byteLow, "0");
        this._w.Mark(done);
      }

      /// <summary>The byte in YX YY as a value of 32 or 64 bits, the digits above zero.</summary>
      private SlotRef StoreByte(int slot, bool isLong) {
        var dst = this.GetTemp(slot, isLong);
        this._w.Line($"FOR %%D IN (0 1 2 3 4 5) DO SET {dst.Lo}%%D=0");
        this._w.Set(Digit(dst.Lo, 6), Read(_byteHigh));
        this._w.Set(Digit(dst.Lo, 7), Read(_byteLow));
        if (dst.Hi is not null)
          this._w.EmitLoadConst32(dst.Hi, 0);
        return dst;
      }

    }

  }

}
