using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A constant of the arbitrary-precision integer: a plain perl integer where it fits 64 bits, signed or unsigned, as
    /// every value of the type that fits is held (<see cref="EmitBigBinary"/>); else a lexical of the
    /// file that holds the <c>Math::BigInt</c> of its decimal digits, made once when the module loads
    /// rather than parsed wherever a loop reaches it. Nothing changes it: every operation makes a new value.
    /// </summary>
    private string BigConstant(IrBigConst big) {
      var digits = big.Value.ToString(CultureInfo.InvariantCulture);
      if (big.Value > long.MinValue && big.Value <= ulong.MaxValue)
        return big.Value < 0 ? $"({digits})" : digits;

      this._usesBigInt = true;
      if (!this._bigConstants.TryGetValue(digits, out var name)) {
        name = "$_ply_big_" + this._bigConstants.Count.ToString(CultureInfo.InvariantCulture);
        this._bigConstants.Add(digits, name);
      }

      return name;
    }

    /// <summary>The lexicals of the constants <see cref="BigConstant"/> named, in the order they were first written.</summary>
    private void AppendBigConstants(StringBuilder text) {
      foreach (var (digits, name) in this._bigConstants.OrderBy(pair => pair.Value.Length).ThenBy(pair => pair.Value, StringComparer.Ordinal))
        text.Append("my ").Append(name).Append(" = Math::BigInt->new('").Append(digits).Append("');\n");
      if (this._bigConstants.Count > 0)
        text.Append('\n');
    }

    /// <summary>
    /// An operator on the arbitrary-precision integer (<see cref="IrBigInts"/>). A value is held as a
    /// plain perl integer - an <c>IV</c> or a <c>UV</c>, from -2^63 to 2^64 - 1 - while it fits and as a
    /// <c>Math::BigInt</c> beyond: each helper
    /// computes natively where both operands are plain and the result fits - perl's own arithmetic
    /// tells: beyond 64 bits it gives a double, at most -2^63 or at least 2^64, which the bounds keep
    /// out, -2^63 and 2^64 - 2^11 (the largest double below 2^64) both excluded - and otherwise with
    /// <c>Math::BigInt</c>, whose result goes back to a plain integer where it fits. The bitwise
    /// operators work on the two's complement; the division and the remainder truncate towards zero;
    /// a shift takes a count that may be negative.
    /// </summary>
    private string EmitBigBinary(IrBinaryOp op, string left, string right) {
      var helper = op switch {
        IrBinaryOp.Add => PerlHelpers.BigAdd,
        IrBinaryOp.Subtract => PerlHelpers.BigSubtract,
        IrBinaryOp.Multiply => PerlHelpers.BigMultiply,
        IrBinaryOp.And => PerlHelpers.BigAnd,
        IrBinaryOp.Or => PerlHelpers.BigOr,
        IrBinaryOp.Xor => PerlHelpers.BigXor,
        IrBinaryOp.Divide or IrBinaryOp.Remainder => PerlHelpers.BigDivide,
        _ => PerlHelpers.BigShift
      };
      return op switch {
        IrBinaryOp.Divide => $"{this.HelperCall(helper)}({left}, {right}, 0)",
        IrBinaryOp.Remainder => $"{this.HelperCall(helper)}({left}, {right}, 1)",
        IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => $"{this.HelperCall(helper)}({left}, -({right}))",
        _ => $"{this.HelperCall(helper)}({left}, {right})"
      };
    }

    /// <summary>The negation and the complement of the arbitrary-precision integer, natively where the value is plain.</summary>
    private string EmitBigUnary(IrUnaryOp op, string operand)
      => $"{this.HelperCall(op == IrUnaryOp.BitNot ? PerlHelpers.BigNot : PerlHelpers.BigNegate)}({operand})";

    /// <summary>
    /// A conversion from or to the arbitrary-precision integer: from an integer exact, from a float the
    /// truncation that traps on a NaN and an infinity; to a fixed width the value modulo 2^width or the
    /// check of the range; to <c>f64</c> the nearest number, through <c>pack</c>, since perl keeps an integer exact under arithmetic.
    /// </summary>
    private string EmitBigConvert(IrConversion contract, IrType source, IrType target, string operand) {
      if (target.IsBigInt) {
        return source.IsFloat ? $"{this.HelperCall(PerlHelpers.FloatToBig)}({operand})" : operand;
      }

      if (target.IsFloat)
        return $"{this.HelperCall(PerlHelpers.BigToFloat)}({operand})";

      var bits = target.Bits.ToString(CultureInfo.InvariantCulture);
      var signed = target.IsSigned ? "1" : "0";
      var trap = contract == IrConversion.Trap ? "1" : "0";
      return $"{this.HelperCall(PerlHelpers.BigToInteger)}({operand}, {bits}, {signed}, {trap}, '{target}')";
    }

  }

}
