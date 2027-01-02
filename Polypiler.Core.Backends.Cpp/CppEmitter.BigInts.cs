using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The most bits a constant expression is folded to; a longer value is computed where it is used.</summary>
    private const int MostFoldedBits = 1025;

    /// <summary>The constants of the source file that hold an integer of any size, by value.</summary>
    private readonly Dictionary<BigInteger, string> _bigNames = [];

    /// <summary>The definitions of <see cref="_bigNames"/>, in the order of their first use.</summary>
    private readonly StringBuilder _bigConstants = new();

    /// <summary>
    /// The value of an expression of constants on integers of any size, or <see langword="null"/> for another
    /// one, for a division by zero, which throws where it stands, and for a value not worth its digits.
    /// </summary>
    private static BigInteger? FoldedBig(IrExpr expression) {
      BigInteger? value = expression switch {
        IrBigConst constant => constant.Value,
        IrConvert { Operand: IrConst { Type.IsInteger: true } number } => IrBigInts.Of(number.Type, number.Value),
        IrUnary unary when FoldedBig(unary.Operand) is { } operand => IrBigInts.Evaluate(unary.Op, operand),
        IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift => shift.Right is IrConst { Value: > -MostFoldedBits and < MostFoldedBits } count && FoldedBig(shift.Left) is { } shifted
          ? (BigInteger)IrBigInts.Evaluate(shift.Op, shifted, count.Value)
          : null,
        IrBinary binary when FoldedBig(binary.Left) is { } left && FoldedBig(binary.Right) is { } right && !(right.IsZero && binary.Op is IrBinaryOp.Divide or IrBinaryOp.Remainder)
          => (BigInteger)IrBigInts.Evaluate(binary.Op, left, right),
        _ => null
      };
      return expression is IrBigConst || value is not { } folded || folded.GetBitLength() <= MostFoldedBits ? value : null;
    }

    /// <summary>
    /// A constant: one of the source file, made once and before every global. It is named after its value where
    /// that is short, a power of two or one less.
    /// </summary>
    private string BigConstant(BigInteger value) {
      if (this._bigNames.TryGetValue(value, out var known))
        return known;

      this.UseTypeHelper(CppHelpers.PlyBigInt, inHeader: false);
      var name = CppNaming.Free("ply_big_" + BigName(value), this._bigNames.ContainsValue);
      this._bigNames[value] = name;
      this._bigConstants.Append("const ").Append(CppHelpers.PlyBigInt).Append(' ').Append(name).Append('(').Append(BigDigits(value)).Append(");\n");
      return name;
    }

    private static string BigName(BigInteger value) {
      if (BigInteger.Abs(value) <= uint.MaxValue)
        return (value.Sign < 0 ? "minus_" : "") + BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture);

      return value.Sign < 0 ? "value"
        : value.IsPowerOfTwo ? "bit" + (value.GetBitLength() - 1).ToString(CultureInfo.InvariantCulture)
        : (value + 1).IsPowerOfTwo ? "mask" + value.GetBitLength().ToString(CultureInfo.InvariantCulture)
        : "value";
    }

    /// <summary>The arguments the constant is made of: a literal of 64 bits, or the sign and the digits.</summary>
    private static string BigDigits(BigInteger value) {
      if (value >= long.MinValue && value <= long.MaxValue)
        return FormatIntLiteral(IrType.I64, (long)value);

      if (value.Sign > 0 && value <= ulong.MaxValue)
        return FormatIntLiteral(IrType.U64, unchecked((long)(ulong)value));

      var digits = new List<string>();
      for (var rest = BigInteger.Abs(value); !rest.IsZero; rest >>= 32)
        digits.Add("0x" + ((uint)(rest & uint.MaxValue)).ToString("x8", CultureInfo.InvariantCulture) + "U");
      return $"{(value.Sign < 0 ? "true" : "false")}, {{{string.Join(", ", digits)}}}";
    }

    /// <summary>An operator on integers of any size, which the type has under the token of C++'s own integers.</summary>
    private static string EmitBigBinary(IrBinaryOp op, string left, string right) {
      var token = op switch {
        IrBinaryOp.Add => "+",
        IrBinaryOp.Subtract => "-",
        IrBinaryOp.Multiply => "*",
        IrBinaryOp.Divide => "/",
        IrBinaryOp.Remainder => "%",
        IrBinaryOp.And => "&",
        IrBinaryOp.Or => "|",
        IrBinaryOp.Xor => "^",
        IrBinaryOp.ShiftLeft => "<<",
        _ => ">>"
      };
      return $"({left} {token} {right})";
    }

    /// <summary>A conversion from or to an integer of any size, by the contracts of <see cref="IrBigInts"/>.</summary>
    private string EmitBigConvert(IrConvert convert) {
      if (this.EmitShiftedWord(convert) is { } shifted)
        return shifted;
      if (BehindBigInt(convert) is { } direct)
        return this.EmitExpr(direct);

      var operand = this.EmitExpr(convert.Operand);
      if (convert.Type.IsBigInt) {
        this.UseTypeHelper(CppHelpers.PlyBigInt, inHeader: false);
        return convert.Operand.Type.IsFloat ? $"{CppHelpers.PlyBigInt}::of_double({CppText.Alone(operand)})" : $"{CppHelpers.PlyBigInt}({CppText.Alone(operand)})";
      }

      if (convert.Type.IsFloat)
        return CppText.Member(operand, "to_double()");

      var target = this.CppType(convert.Type, inHeader: false);
      return convert.Contract == IrConversion.Trap ? CppText.Member(this.OfItsType(convert.Operand, operand), $"fit<{target}>()")
        : convert.Type.Representation == IrType.U64 ? CppText.Member(operand, "low()")
        : $"static_cast<{target}>({CppText.Member(operand, "low()")})";
    }

    /// <summary>
    /// A machine integer made of a number that is one of any size only in between (#4751), made of the number itself: of
    /// an integer with the same contract, of a float where it throws for what does not fit, which both ways do for the same
    /// numbers. <see langword="null"/> for any other conversion.
    /// </summary>
    private static IrExpr? BehindBigInt(IrConvert convert) => convert is not { Type: { IsInteger: true, IsEnum: false }, Contract: IrConversion.Wrap or IrConversion.Trap, Operand: IrConvert { Type.IsBigInt: true, Operand: var number } } ? null
      : number.Type is { IsInteger: true, IsEnum: false } ? number.Type == convert.Type ? number : new IrConvert(convert.Type, number, convert.Contract)
      : number.Type.IsFloat && convert.Contract == IrConversion.Trap ? new IrConvert(convert.Type, number, convert.Contract)
      : null;

    /// <summary>
    /// The low bits of a machine integer shifted to the right as an integer of any size, read from the word itself
    /// (#4459); <see langword="null"/> for any other conversion. The count is no count of the word's own shift, which
    /// takes it modulo the width: from 64 on nothing but the sign is left, and below 0 it is one to the left.
    /// </summary>
    private string? EmitShiftedWord(IrConvert convert) {
      if (convert is not { Contract: IrConversion.Wrap, Type.IsInteger: true, Operand: IrBinary { Op: IrBinaryOp.ShiftRight, Left: IrConvert { Type.IsBigInt: true, Operand: { Type: { IsInteger: true, IsEnum: false } } word }, Right: var count } })
        return null;

      if (count is IrConst { Value: >= 0 and < 64 } || (count is not IrConst && this.IsBelow64(count)))
        return this.EmitExpr(new IrConvert(convert.Type, word.Type.IsSigned
          ? new IrBinary(IrBinaryOp.ShiftRight, Widened(word, IrType.I64), count)
          : new IrBinary(IrBinaryOp.ShiftRightLogical, Widened(word, IrType.U64), count)));

      this.UseHelper(CppHelpers.ShiftedWord);
      var text = $"{CppHelpers.ShiftedWord}({this.EmitAlone(word)}, {this.EmitAlone(count)})";
      return convert.Type.Representation == IrType.U64 ? text : $"static_cast<{this.CppType(convert.Type, inHeader: false)}>({text})";

      static IrExpr Widened(IrExpr word, IrType type) => word.Type == type ? word : new IrConvert(type, word);
    }

    /// <summary>Whether a count is one of a 64-bit word: masked to one, or proven to be.</summary>
    private bool IsBelow64(IrExpr count) => count is IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 and < 64 } } || this._proven.IsCount(count, 64);

  }

}
