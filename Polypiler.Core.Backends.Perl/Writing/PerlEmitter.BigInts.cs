using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A constant of the arbitrary-precision integer: a lexical of the file that holds the
    /// <c>Math::BigInt</c> of its decimal digits, made once when the module loads rather than parsed
    /// wherever a loop reaches it. Nothing changes it: every operator written makes a new value.
    /// </summary>
    private string BigConstant(IrBigConst big) {
      this._usesBigInt = true;
      var digits = big.Value.ToString(CultureInfo.InvariantCulture);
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
