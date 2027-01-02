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

    /// <summary>
    /// A sum, a difference or a product of the arbitrary-precision integer masked with a constant
    /// <c>2^k - 1</c>, <c>k</c> at most 64, as 64-bit code writes its wrapping arithmetic: only the low
    /// <c>k</c> bits are wanted, which perl's integer arithmetic gives natively where both operands are
    /// plain - it wraps modulo 2^64 under <c>use integer</c> - without the <c>Math::BigInt</c> of the
    /// whole result. <see langword="null"/> for any other expression.
    /// </summary>
    private string? TryEmitWrapped(IrBinary binary) {
      if (binary is not { Op: IrBinaryOp.And, Type.IsBigInt: true })
        return null;

      var (masked, mask) = this.LowBitsMask(binary.Right) is { } right ? (binary.Left, right)
        : this.LowBitsMask(binary.Left) is { } left ? (binary.Right, left) : (null, null);
      if (masked is not IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.And or IrBinaryOp.ShiftLeft, Type.IsBigInt: true })
        return null;

      return this.EmitLowBits(masked, this.BigConstant(new IrBigConst(mask!.Value)));
    }

    /// <summary>
    /// The low bits of an arbitrary-precision integer that a mask <c>2^k - 1</c>, <c>k</c> at most 64, keeps,
    /// as a plain perl integer from 0 to the mask. They depend on the low bits of the operands alone where the
    /// operator is a sum, a difference, a product, a bitwise operator or a shift to the left, so each operand
    /// is masked in turn and perl's 64-bit arithmetic computes them - a 64-bit rotation, a shift to the left
    /// and an or, makes no <c>Math::BigInt</c>. A shift to the right is exact natively for a plain value that
    /// is not negative. Any other operand is computed exactly and masked.
    /// </summary>
    private string EmitLowBits(IrExpr expression, string mask) {
      switch (expression) {
        case IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.And, Type.IsBigInt: true } bitwise: {
          var tok = bitwise.Op switch { IrBinaryOp.Or => "|", IrBinaryOp.Xor => "^", _ => "&" };
          return $"({this.EmitLowBits(bitwise.Left, mask)} {tok} {this.EmitLowBits(bitwise.Right, mask)})";
        }
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.IsBigInt: true } arithmetic: {
          var helper = arithmetic.Op switch {
            IrBinaryOp.Add => PerlHelpers.BigWrapAdd,
            IrBinaryOp.Subtract => PerlHelpers.BigWrapSubtract,
            _ => PerlHelpers.BigWrapMultiply
          };
          return $"{this.HelperCall(helper)}({this.LowOperand(arithmetic.Left, mask)}, {this.LowOperand(arithmetic.Right, mask)}, {mask})";
        }
        case IrBinary { Op: IrBinaryOp.ShiftLeft, Type.IsBigInt: true } shift:
          return $"{this.HelperCall(PerlHelpers.BigShiftLow)}({this.EmitExpr(shift.Left)}, {this.EmitExpr(shift.Right)}, {mask})";
        case IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Type.IsBigInt: true } shift:
          return $"{this.HelperCall(PerlHelpers.BigShiftLow)}({this.EmitExpr(shift.Left)}, -({this.EmitExpr(shift.Right)}), {mask})";
        default:
          return $"{this.HelperCall(PerlHelpers.BigAnd)}({this.EmitExpr(expression)}, {mask})";
      }
    }

    /// <summary>
    /// An operand of a masked sum, difference or product: another such operation or a bitwise one only to its
    /// low bits, which are all that the result depends on - a chain of additions makes no <c>Math::BigInt</c> -
    /// and any other operand exactly, as the wrapping helper takes it.
    /// </summary>
    private string LowOperand(IrExpr operand, string mask)
      => operand is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.And, Type.IsBigInt: true }
        ? this.EmitLowBits(operand, mask)
        : this.EmitExpr(operand);

    /// <summary>
    /// A wrapping conversion of a BigInt sum, difference, product, bitwise operation or shift to an unsigned
    /// integer type: its value is the low bits of the operation, which <see cref="EmitLowBits"/> computes
    /// natively, as a 64-bit rotation written <c>BigInt.asUintN(64, ...)</c> or <c>Number(... &amp; mask)</c> wants.
    /// <see langword="null"/> for any other conversion, and for an and with a mask the type holds, which
    /// <see cref="IsMaskedInto"/> writes as it is.
    /// </summary>
    private string? TryEmitLowBitsConversion(IrConvert convert) {
      var target = convert.Type.Integral;
      if (convert is not { Contract: IrConversion.Wrap, Operand: IrBinary { Type.IsBigInt: true } operation } || !target.IsInteger || target.IsSigned
          || operation.Op is not (IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.And
            or IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical)
          || this.IsMaskedInto(operation, target))
        return null;
      var mask = (System.Numerics.BigInteger.One << target.Bits) - 1;
      return this.EmitLowBits(operation, this.BigConstant(new IrBigConst(mask)));
    }

    /// <summary>
    /// The mask <c>2^k - 1</c>, <c>k</c> from 1 to 64, an operand holds: a constant, an unsigned integer
    /// constant made a BigInt, or a variable of the function its declaration gives such a constant and
    /// nothing assigns. <see langword="null"/> otherwise.
    /// </summary>
    private IrBigConst? LowBitsMask(IrExpr operand) {
      if (operand is IrConvert { Type.IsBigInt: true, Operand: { Type.IsInteger: true, Type.IsSigned: false } unsigned })
        operand = unsigned;
      if (ConstantValue(operand) is { } direct)
        return IsLowBits(direct) ? new IrBigConst(direct) : null;
      if (operand is not IrLocalRef { Local: var local } || this._currentFunction is not { } function || IsPassed(function.Body, local))
        return null;

      System.Numerics.BigInteger? found = null;
      foreach (var statement in AllStatements(function.Body)) {
        if (statement is IrAssign assign && assign.Local.Equals(local))
          return null;
        if (statement is IrDeclare declare && declare.Local.Equals(local)) {
          if (found is not null || declare.Initializer is null || ConstantValue(declare.Initializer) is not { } initial || !IsLowBits(initial))
            return null;
          found = initial;
        }
      }
      return found is { } value ? new IrBigConst(value) : null;
    }

    /// <summary>
    /// Whether an arbitrary-precision integer is an and with a mask <c>2^k - 1</c> that an integer type holds:
    /// its value, a plain perl integer from 0 to the mask, is already the conversion to that type.
    /// </summary>
    private bool IsMaskedInto(IrExpr expression, IrType target) {
      if (expression is not IrBinary { Op: IrBinaryOp.And, Type.IsBigInt: true } and || !target.IsInteger)
        return false;
      var maximum = (System.Numerics.BigInteger.One << (target.IsSigned ? target.Bits - 1 : target.Bits)) - 1;
      return (this.LowBitsMask(and.Right) ?? this.LowBitsMask(and.Left)) is { } mask && mask.Value <= maximum;
    }

    /// <summary>The value of a BigInt constant or of an unsigned integer constant; <see langword="null"/> for any other expression.</summary>
    private static System.Numerics.BigInteger? ConstantValue(IrExpr expression) => expression switch {
      IrBigConst big => big.Value,
      IrConst { Type.IsInteger: true, Type.IsSigned: false } constant => constant.Type.Representation == IrType.U64
        ? new System.Numerics.BigInteger(unchecked((ulong)constant.Value))
        : new System.Numerics.BigInteger(constant.Value),
      _ => null
    };

    /// <summary>Whether a constant is <c>2^k - 1</c> for a <c>k</c> from 1 to 64.</summary>
    private static bool IsLowBits(System.Numerics.BigInteger value)
      => value > 0 && value <= ulong.MaxValue && (value & (value + 1)) == 0;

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
