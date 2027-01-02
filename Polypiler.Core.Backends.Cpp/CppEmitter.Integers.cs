using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// Integers (#3332): what wraps around is computed in <c>std::uint32_t</c> or <c>std::uint64_t</c>, whose
  /// arithmetic is modulo 2^N, and a cast stands only where a type changes. The C++ type of an expression is
  /// exactly the one of the IR, but for a literal of 64 bits: <c>ULL</c> is another type than
  /// <c>std::uint64_t</c> on some platforms. A sum, a difference or a product of 64 bits that cannot overflow
  /// has the operators of the signed type (#3480).
  /// </summary>
  private sealed partial class Writer {

    /// <summary>The operations whose value C++ gives in the unsigned type of the width, whatever the sign.</summary>
    private static bool WrapsAround(IrBinary binary) => binary.Type.Integral.IsInteger
      && (binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRightLogical
        || IsBitwise(binary.Op) || (binary.Op == IrBinaryOp.ShiftRight && !binary.Type.Integral.IsSigned));

    /// <summary>Whether a sum, a difference or a product cannot overflow: by the types of its operands in 64 bits, by the ranges of its variables in 32 (#3612).</summary>
    private bool Fits(IrExpr value) => CppWideRanges.Fits(value) || this._proven.Fits(value);

    private static bool IsBitwise(IrBinaryOp op) => op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor;

    /// <summary>A conversion between integers that keeps the low bits of its operand.</summary>
    private static bool IsWrapping(IrExpr value) => value is IrConvert { Contract: not IrConversion.Trap } convert
      && !convert.Type.IsEnum && convert.Type.Integral.IsInteger && convert.Operand.Type.Integral.IsInteger;

    /// <summary>
    /// Whether a value is computed in the unsigned type: written on its own it is cast to its signed type,
    /// which an operation on its bits does not need.
    /// </summary>
    private bool IsComputedUnsigned(IrExpr value) => value switch {
      IrBinary when this.Fits(value) => false,
      IrBinary binary when IsBitwise(binary.Op) => !binary.Type.Integral.IsSigned || CountCasts(binary).IsUnsigned,
      IrBinary binary => WrapsAround(binary),
      IrUnary { Op: IrUnaryOp.Negate } => value.Type.Integral.IsInteger,
      IrUnary { Op: IrUnaryOp.BitNot } unary => !unary.Type.Integral.IsSigned || CountCasts(unary).IsUnsigned,
      _ => false
    };

    /// <summary>
    /// The casts a value needs in the signed and in the unsigned type of its width (#3510), those both need not
    /// counted, and whether it is computed in the unsigned one: where something in it is anyway, or where that
    /// saves casts, as for <c>(int)a ^ (int)b</c> of two unsigned values.
    /// </summary>
    private (int Signed, int Unsigned, bool IsUnsigned) CountCasts(IrExpr value) {
      switch (value) {
        case IrConst:
          return (0, 0, false);
        case IrConvert convert when IsWrapping(convert):
          if (convert.Operand.Type.IsEnum || convert.Operand.Type.Integral.Bits != convert.Type.Integral.Bits)
            return (1, 1, false);

          var (signed, unsigned, _) = CountCasts(convert.Operand);
          return (signed, unsigned, false);
        case IrBinary binary when IsBitwise(binary.Op) && binary.Type.Integral.IsSigned && !this.Fits(binary):
          var (left, right) = (Operand(binary.Left), Operand(binary.Right));
          return Combined(left.Signed + right.Signed, left.Unsigned + right.Unsigned, left.IsUnsigned || right.IsUnsigned);
        case IrUnary { Op: IrUnaryOp.BitNot } unary when unary.Type.Integral.IsSigned:
          var operand = CountCasts(unary.Operand);
          return Combined(operand.Signed, operand.Unsigned, operand.IsUnsigned);
        default:
          return IsComputedUnsigned(value) || (!value.Type.Integral.IsSigned && IsExact(value)) ? (1, 0, IsComputedUnsigned(value)) : (value.Type.Integral.IsSigned ? 0 : 1, 1, false);
      }

      (int Signed, int Unsigned, bool IsUnsigned) Operand(IrExpr operand) => Promoted(operand) is null ? CountCasts(operand) : (0, 1, false);

      static (int Signed, int Unsigned, bool IsUnsigned) Combined(int signed, int unsigned, bool isUnsigned)
        => isUnsigned || unsigned + 1 < signed ? (unsigned + 1, unsigned, true) : (signed, unsigned, false);
    }

    /// <summary>What a conversion to <c>std::int32_t</c> widens; <see langword="null"/> of anything else. Beside an operator C++ promotes a value of fewer bits to that type itself.</summary>
    private static IrExpr? Promoted(IrExpr value) {
      if (value.Type.Kind != IrTypeKind.I32)
        return null;

      while (value is IrConvert convert && IsWrapping(convert) && value.Type.Integral.Bits >= 32)
        value = convert.Operand;
      return value.Type.Integral.Bits < 32 && !value.Type.IsEnum && IsExact(value) ? value : null;
    }

    /// <summary>An operand of an operator of <c>int</c>, without the conversion C++ makes itself.</summary>
    private string EmitPromoted(IrExpr value) {
      if (Promoted(value) is { } narrow)
        return this.EmitExpr(narrow);

      var unit = value;
      while (unit is IrConvert { Type.Kind: IrTypeKind.I32 or IrTypeKind.I64, Operand: var converted } && IsWrapping(unit))
        unit = converted;
      return value.Type.Kind == IrTypeKind.I32 && this.EmitUnit(unit) is { } text ? text : this.EmitExpr(value);
    }

    /// <summary>Whether the bits a conversion takes from a signed operation on bits need fewer casts in the unsigned type.</summary>
    private bool TakesUnsignedBits(IrType type, IrExpr source) {
      if (source.Type.IsEnum || source is not (IrBinary or IrUnary { Op: IrUnaryOp.BitNot }) || source is IrBinary binary && !IsBitwise(binary.Op))
        return false;

      var (signed, unsigned, _) = CountCasts(source);
      return unsigned < signed + (!type.IsSigned && type.Bits == source.Type.Integral.Bits ? 1 : 0);
    }

    /// <summary>Whether the C++ type of a value is known to be exactly the one of the IR.</summary>
    private static bool IsExact(IrExpr value) => value switch {
      IrConst => value.Type.Integral.Bits != 64,
      IrConditional choice => IsExact(choice.WhenTrue) && IsExact(choice.WhenFalse),
      // EmitBitCall and the helpers of C++17 give a rotation in its type.
      IrIntrinsic { Op: IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight } => true,
      // The helper of a number in bytes names its type.
      IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } => true,
      // The one is a helper that returns std::int32_t, the other a cast of it.
      IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 } => true,
      // Lengths are cast where they are read, an element has the type its list names.
      IrIntrinsic { Op: IrIntrinsicOp.StrLength } or IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet } => true,
      IrLocalRef or IrGlobalRef or IrRefLoad or IrConstRef or IrFieldLoad or IrArrayLoad or IrCall or IrMethodCall or IrStep or IrConvert or IrBinary or IrUnary => true,
      _ => false
    };

    /// <summary>
    /// The low bits of an integer as an expression of the unsigned type of <paramref name="bits"/> bits, 32 or 64,
    /// and whether it is of exactly that type.
    /// </summary>
    private (string Text, bool IsExact) EmitBits(IrExpr value, int bits) {
      var unsigned = bits == 64 ? IrType.U64 : IrType.U32;
      if (bits == 32 && CppWideRanges.Low(value) is { } low)
        return this.EmitWrapping(low, bits);
      if (value.Type.Integral.Bits == bits)
        switch (value) {
          case IrConst constant when !value.Type.IsEnum:
            return (FormatIntLiteral(unsigned, constant.Value), bits != 64);
          case IrBinary binary when WrapsAround(binary) && !this.Fits(binary):
            return this.EmitWrapping(binary, bits);
          case IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.BitNot } unary: {
            var (operand, isExact) = this.EmitBits(unary.Operand, bits);
            return unary.Op == IrUnaryOp.BitNot ? ($"(~{operand})", isExact) : ($"({FormatIntLiteral(unsigned, 0)} - {operand})", isExact && bits != 64);
          }
          case IrConvert convert when IsWrapping(convert):
            return this.EmitBits(convert.Operand, bits);
          default:
            if (!value.Type.IsEnum && !value.Type.Integral.IsSigned && IsExact(value))
              return (this.EmitExpr(value), true);

            break;
        }

      return (this.EmitCast(unsigned, value), true);
    }

    /// <summary>An operation that wraps around on the bits of its operands, in the unsigned type of the width.</summary>
    private (string Text, bool IsExact) EmitWrapping(IrBinary binary, int bits) {
      var (left, isExact) = this.EmitBits(binary.Left, bits);
      if (binary.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical)
        return ($"({left} {(binary.Op == IrBinaryOp.ShiftLeft ? "<<" : ">>")} {this.EmitShiftCount(binary.Right, bits)})", isExact);

      // A constant below zero added is its amount subtracted.
      if (binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract && binary.Right is IrConst { Value: < 0 } constant && constant.Type.Integral.IsSigned)
        return ($"({left} {(binary.Op == IrBinaryOp.Add ? "-" : "+")} {FormatIntLiteral(bits == 64 ? IrType.U64 : IrType.U32, unchecked(-constant.Value))})", isExact && bits != 64);

      var (right, isRightExact) = this.EmitBits(binary.Right, bits);
      return ($"({left} {IntegerOperator(binary.Op)} {right})", isExact && isRightExact);
    }

    private static string IntegerOperator(IrBinaryOp op) => op switch {
      IrBinaryOp.Add => "+",
      IrBinaryOp.Subtract => "-",
      IrBinaryOp.Multiply => "*",
      IrBinaryOp.Divide => "/",
      IrBinaryOp.Remainder => "%",
      IrBinaryOp.And => "&",
      IrBinaryOp.Or => "|",
      _ => "^"
    };

    /// <summary>Whether an integer is divided by a constant that never traps (#4130): neither zero nor, where the smallest number has no opposite, minus one.</summary>
    private static bool IsDividedByConstant(IrBinary binary) => binary is { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Type: { IsInteger: true, IsEnum: false } }
      && CppNamedNumbers.Of(binary.Right) is { } by && by != 0 && by != -1;

    /// <summary>The divisions that stand behind a test of their divisor for zero.</summary>
    private readonly HashSet<IrExpr> _tested = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The division in <c>b == 0 || a % b != c</c> or <c>b != 0 &amp;&amp; a % b == c</c> that never traps (#4460): nothing writes
    /// between the test and the division, and the dividend is not the smallest number, which has no quotient by minus one.
    /// </summary>
    private static IrBinary? TestedDivision(IrBinary condition)
      => condition is { Op: IrBinaryOp.LogicalOr or IrBinaryOp.LogicalAnd, Left: IrBinary { Right: IrConst { Value: 0, Type.IsInteger: true } } test, Right: IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left: IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Type: { IsInteger: true, IsEnum: false } } division } }
        && test.Op == (condition.Op == IrBinaryOp.LogicalOr ? IrBinaryOp.Equal : IrBinaryOp.NotEqual) && test.Left.Equals(division.Right)
        && IrTree.Nodes(division).All(node => node is IrFieldLoad || IrPurity.IsSideEffectFreeNode(node)) && IsAboveTheLeast(division.Left) ? division : null;

    /// <summary>Whether an integer is never the smallest one of its type, by what it is: unsigned, a length, or a narrower one.</summary>
    private static bool IsAboveTheLeast(IrExpr value) => !value.Type.IsSigned || value is IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } or IrIntrinsic { Op: IrIntrinsicOp.StrLength }
      or IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } } || (value is IrConvert { Operand.Type: { IsInteger: true } narrower } && narrower.Bits < value.Type.Bits);

    /// <summary>A quotient or a remainder by a constant, which C++ truncates as the IR does.</summary>
    private string EmitDivision(IrBinary binary) {
      var type = binary.Type;
      if (binary.Right is not IrConst { Value: var by })
        return this.InTypeOfDividend(binary, this.EmitExpr(binary.Right));

      // A short literal leaves the result in the type of the dividend.
      var isShort = type.Bits == 32 || (type.IsSigned ? by is > int.MinValue and <= int.MaxValue : by is > 0 and <= uint.MaxValue);
      var divisor = this.EmitExpr(isShort ? new IrConst(type.IsSigned ? IrType.I32 : IrType.U32, by) : binary.Right);
      return this.InTypeOfDividend(binary, divisor, isShort);
    }

    /// <summary>A division by what C++ takes no other type from, in the type of the IR.</summary>
    private string InTypeOfDividend(IrBinary binary, string divisor, bool isShort = true) {
      var text = $"({this.EmitPromoted(binary.Left)} {IntegerOperator(binary.Op)} {divisor})";
      return isShort && IsExact(binary.Left) ? text : this.Cast(binary.Type, text);
    }

    /// <summary>A shift count modulo the width: C++ leaves any other undefined.</summary>
    private string EmitShiftCount(IrExpr count, int bits) => count switch {
      IrConst constant => (constant.Value & (bits - 1)).ToString(CultureInfo.InvariantCulture),
      IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } mask } when mask.Value < bits => this.EmitExpr(count),
      _ when this._proven.IsCount(count, bits) => this.EmitExpr(count),
      _ => $"({this.EmitExpr(count)} & {(bits - 1).ToString(CultureInfo.InvariantCulture)})"
    };

    /// <summary>An operation on two integers that wraps around, in the type of the IR.</summary>
    /// <param name="binary">The operation.</param>
    /// <param name="isCompared">Whether the result is only compared, so that a literal's type of the same width and sign does.</param>
    private string EmitIntegerBinary(IrBinary binary, bool isCompared = false) {
      var type = binary.Type.Integral;
      if (CppWideRanges.Fits(binary)) {
        var (sum, isOfType) = this.EmitFitting(binary);
        return isOfType || isCompared ? sum : this.Cast(type, sum);
      }

      if (this._proven.Fits(binary)) {
        var (op, right) = Signed(binary);
        return $"({this.EmitInt(binary.Left)} {IntegerOperator(op)} {this.EmitInt(right)})";
      }

      if (binary.Type.IsEnum || IsComputedUnsigned(binary)) {
        var (bits, isExact) = this.EmitWrapping(binary, type.Bits);
        return this.WrapEnum(binary.Type, this.InType(type, (bits, isExact || isCompared)));
      }

      // The bits of signed values are combined without a detour: the result is of their type.
      var text = $"({this.EmitPromoted(binary.Left)} {IntegerOperator(binary.Op)} {this.EmitPromoted(binary.Right)})";
      return isCompared || (IsExact(binary.Left) && IsExact(binary.Right)) ? text : this.Cast(type, text);
    }

    /// <summary>An operation of 64 bits that cannot overflow, with the operators of the signed type, and whether it is exactly of the type of the IR.</summary>
    private (string Text, bool IsExact) EmitFitting(IrBinary binary) {
      var (op, right) = Signed(binary);
      var (left, isLeftExact) = this.EmitWideOperand(binary.Left, CppWideRanges.Leaf(right) is null);
      // Beside a sum of 64 bits an int is one too.
      var (other, isRightExact) = right is IrConst { Value: >= int.MinValue and <= int.MaxValue } small && binary.Left is IrBinary
        ? (this.EmitExpr(new IrConst(IrType.I32, small.Value)), true)
        : this.EmitWideOperand(right, true);
      return ($"({left} {IntegerOperator(op)} {other})", isLeftExact && isRightExact);
    }

    /// <summary>The operator of the signed type and its right operand: a constant below zero added is its amount subtracted.</summary>
    private static (IrBinaryOp Op, IrExpr Right) Signed(IrBinary binary)
      => binary is { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Right: IrConst constant } && constant.Value < 0 && constant.Value > (constant.Type.Bits == 64 ? long.MinValue : int.MinValue)
        ? (binary.Op == IrBinaryOp.Add ? IrBinaryOp.Subtract : IrBinaryOp.Add, constant with { Value = -constant.Value })
        : (binary.Op, binary.Right);

    /// <summary>An operand of an operation that C++ computes in an <c>int</c> (#3612): one of 64 bits by what it is made of, one of fewer than 32 without its conversion.</summary>
    private string EmitInt(IrExpr value) {
      if (value.Type.Bits < 64)
        return this.EmitPromoted(value);
      if (value is IrConst constant)
        return FormatIntLiteral(IrType.I32, constant.Value);
      if (CppWideRanges.Leaf(value) is { } leaf)
        return leaf.Type.Kind == IrTypeKind.U32 || !IsExact(leaf) ? this.EmitCast(IrType.I32, leaf) : this.EmitExpr(leaf);

      var binary = (IrBinary)value;
      var (op, right) = Signed(binary);
      return $"({this.EmitInt(binary.Left)} {IntegerOperator(op)} {this.EmitInt(right)})";
    }

    /// <summary>A conversion of 64 bits to an <c>int</c> that loses nothing (#3612): the operation in an <c>int</c>, or a cast.</summary>
    private string EmitLossless(IrConvert convert) => this._proven.IsNarrow(convert) ? this.EmitInt(convert.Operand) : this.EmitIntegerConvert(convert);

    /// <summary>An operand of 64 bits. One made of fewer is widened by C++ where the operand beside it has all of them.</summary>
    private (string Text, bool IsExact) EmitWideOperand(IrExpr value, bool isWidened) => value switch {
      IrBinary binary when CppWideRanges.Fits(binary) => this.EmitFitting(binary),
      _ when isWidened && CppWideRanges.Leaf(value) is { } leaf => (this.EmitExpr(leaf), true),
      _ => (this.EmitCompared(value), IsExact(value))
    };

    /// <summary>The answer of a comparison the types decide, behind the operands that do more than give a value; <see langword="null"/> where they do not.</summary>
    private string? EmitAnswer(IrBinary comparison) {
      if (CppWideRanges.Answer(comparison) is not { } answer)
        return null;

      IrExpr[] operands = [comparison.Left, comparison.Right];
      var text = string.Concat(operands.Where(operand => !IrPurity.IsPure(operand)).Select(operand => $"static_cast<void>({this.EmitAlone(operand)}), ")) + (answer ? "true" : "false");
      return text.Contains(',', StringComparison.Ordinal) ? $"({text})" : text;
    }

    /// <summary>The operands of an operation: of a comparison of 64 bits those of at most 32 where both are made of such values and C++ compares those alike.</summary>
    private (string Left, string Right) EmitPair(IrBinary binary) {
      if (binary.Left.Type.Kind == IrTypeKind.U32 && TryComparisonOperator(binary.Op, out _))
        return (this.EmitUnsignedOperand(binary.Left), this.EmitUnsignedOperand(binary.Right));
      if (binary.Left.Type.Kind != IrTypeKind.I64 || !TryComparisonOperator(binary.Op, out _))
        return (this.EmitCompared(binary.Left), this.EmitCompared(binary.Right));
      if (CppWideRanges.Narrow(binary) is var (left, right))
        return (this.EmitExpr(left), this.EmitExpr(right));

      return (this.EmitWideOperand(binary.Left, CppWideRanges.Leaf(binary.Right) is null).Text, this.EmitWideOperand(binary.Right, true).Text);
    }

    /// <summary>An operand of a comparison of <c>std::uint32_t</c>: a length is <c>size()</c>, which C++ compares with one as it is (#4428).</summary>
    private string EmitUnsignedOperand(IrExpr value)
      => value is IrConvert { Operand: var length } && IsWrapping(value) && this.EmitMeasured(length) is { } container ? CppText.Member(container, "size()") : this.EmitCompared(value);

    /// <summary>What a conversion converts: the type of a literal in it does not matter.</summary>
    private string EmitConverted(IrExpr value) => value is IrBinary binary && CppWideRanges.Fits(binary) ? this.EmitFitting(binary).Text : this.EmitUnit(value) ?? this.EmitExpr(value);

    /// <summary>An operand of a comparison.</summary>
    private string EmitCompared(IrExpr value) => value is IrBinary binary && WrapsAround(binary) ? this.EmitIntegerBinary(binary, isCompared: true) : this.EmitExpr(value);

    /// <summary>The arithmetic shift to the right of a signed value, which C++ defines since C++20.</summary>
    private string EmitArithmeticShift(IrBinary binary) {
      var type = binary.Type.Integral;
      if (this._profile.Standard < CppStandard.Cpp20) {
        this.UseHelper(CppHelpers.ArithShiftRight);
        return $"{CppHelpers.ArithShiftRight}<{this.CppType(type, inHeader: false)}>({this.EmitAlone(binary.Left)}, {this.EmitAlone(binary.Right)})";
      }

      var text = $"({this.EmitExpr(binary.Left)} >> {this.EmitShiftCount(binary.Right, type.Bits)})";
      return IsExact(binary.Left) ? text : this.Cast(type, text);
    }

    /// <summary>The complement or the negation of an integer.</summary>
    private string EmitIntegerUnary(IrUnary unary) {
      var type = unary.Type.Integral;
      if (unary.Type.IsEnum || IsComputedUnsigned(unary))
        return this.WrapEnum(unary.Type, this.InType(type, this.EmitBits(unary, type.Bits)));

      var text = $"(~{this.EmitExpr(unary.Operand)})";
      return IsExact(unary.Operand) ? text : this.Cast(type, text);
    }

    /// <summary>A conversion between integers that wraps around: one cast, or none.</summary>
    private string EmitIntegerConvert(IrConvert convert) {
      var type = convert.Type.Integral;
      // The low bits are the same through every type that has them all.
      var source = convert.Operand;
      while (IsWrapping(source) && source.Type.Integral.Bits >= type.Bits)
        source = ((IrConvert)source).Operand;

      var from = source.Type.Integral;
      if (!source.Type.IsEnum && from == type)
        return IsExact(source) ? this.EmitExpr(source) : this.EmitCast(type, source);

      if (type.Bits <= 32 && CppWideRanges.Low(source) is { } low)
        return this.InType(type, this.EmitWrapping(low, 32), 32);

      return from.Bits >= type.Bits && (IsComputedUnsigned(source) || TakesUnsignedBits(type, source))
        ? this.InType(type, this.EmitBits(source, from.Bits), from.Bits)
        : this.EmitCast(type, source);
    }

    /// <summary>A rotation, a count of bits or a byte swap by the functions of the header <c>bit</c>, which take unsigned types only.</summary>
    /// <param name="function">The function of the standard library.</param>
    /// <param name="intrinsic">The operation; its first argument is the value.</param>
    /// <param name="count">What follows the value in the call.</param>
    private string EmitBitCall(string function, IrIntrinsic intrinsic, string count = "") {
      this._sourceIncludes.Add("<bit>");
      var value = intrinsic.Arguments[0];
      var type = value.Type.Integral;
      var (operand, isExact) = type.Bits >= 32 ? this.EmitBits(value, type.Bits)
        : !type.IsSigned && !value.Type.IsEnum && IsExact(value) ? (this.EmitExpr(value), true)
        : ($"static_cast<{this.UnsignedCppType(type)}>({this.EmitAlone(value)})", true);
      var call = $"{function}({CppText.Alone(operand)}{count})";
      // The counts are int, the others of the type of the value.
      return intrinsic.Op is IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount || (isExact && !intrinsic.Type.Integral.IsSigned)
        ? call
        : this.Cast(intrinsic.Type.Integral, call);
    }

    /// <summary>Bits computed in the unsigned type of <paramref name="bits"/> bits, by default those of the type, as a value of a type.</summary>
    private string InType(IrType type, (string Text, bool IsExact) value, int bits = 0)
      => value.IsExact && !type.IsSigned && (bits == 0 || bits == type.Bits) ? value.Text : this.Cast(type, value.Text);

    private string EmitCast(IrType type, IrExpr value) => this.Cast(type, (type.Bits == 8 ? this.EmitCharacter(value) : null) ?? this.EmitConverted(value));

    private string Cast(IrType type, string text) => $"static_cast<{this.CppType(type, inHeader: false)}>({CppText.Alone(text)})";

  }

}
