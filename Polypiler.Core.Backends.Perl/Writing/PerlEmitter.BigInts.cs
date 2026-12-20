using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>A constant of the arbitrary-precision integer: a <c>Math::BigInt</c> of its decimal digits.</summary>
    private string BigConstant(IrBigConst big) {
      this._usesBigInt = true;
      return $"Math::BigInt->new('{big.Value.ToString(CultureInfo.InvariantCulture)}')";
    }

    /// <summary>
    /// An operator on the arbitrary-precision integer (<see cref="IrBigInts"/>), a <c>Math::BigInt</c>
    /// whose overloaded operators make a new value: addition, subtraction, multiplication and the bitwise
    /// operators, which work on the two's complement, as they are; the division and the remainder truncate
    /// towards zero where <c>Math::BigInt</c> floors, and a shift takes a count that may be negative,
    /// through helpers.
    /// </summary>
    private string EmitBigBinary(IrBinaryOp op, string left, string right) => op switch {
      IrBinaryOp.Add => $"({left} + {right})",
      IrBinaryOp.Subtract => $"({left} - {right})",
      IrBinaryOp.Multiply => $"({left} * {right})",
      IrBinaryOp.And => $"({left} & {right})",
      IrBinaryOp.Or => $"({left} | {right})",
      IrBinaryOp.Xor => $"({left} ^ {right})",
      IrBinaryOp.Divide => $"{this.HelperCall(PerlHelpers.BigDivide)}({left}, {right}, 0)",
      IrBinaryOp.Remainder => $"{this.HelperCall(PerlHelpers.BigDivide)}({left}, {right}, 1)",
      IrBinaryOp.ShiftLeft => $"{this.HelperCall(PerlHelpers.BigShift)}({left}, {right})",
      _ => $"{this.HelperCall(PerlHelpers.BigShift)}({left}, -({right}))"
    };

    /// <summary>
    /// A conversion from or to the arbitrary-precision integer: from an integer exact, from a float the
    /// truncation that traps on a NaN and an infinity; to a fixed width the value modulo 2^width or the
    /// check of the range; to <c>f64</c> the nearest number, through <c>pack</c>, since perl keeps an integer that <c>numify</c> gives exact under arithmetic.
    /// </summary>
    private string EmitBigConvert(IrConversion contract, IrType source, IrType target, string operand) {
      this._usesBigInt = true;
      if (target.IsBigInt)
        return source.IsFloat ? $"{this.HelperCall(PerlHelpers.FloatToBig)}({operand})" : $"Math::BigInt->new({operand})";
      if (target.IsFloat)
        return $"unpack('d', pack('d', ({operand})->numify()))";

      var bits = target.Bits.ToString(CultureInfo.InvariantCulture);
      var signed = target.IsSigned ? "1" : "0";
      var trap = contract == IrConversion.Trap ? "1" : "0";
      return $"{this.HelperCall(PerlHelpers.BigToInteger)}({operand}, {bits}, {signed}, {trap}, '{target}')";
    }

  }

}
