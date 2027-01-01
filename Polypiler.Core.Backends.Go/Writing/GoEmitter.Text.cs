using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// An operation on the code units of a string, a number's text by ECMA-262 or its conversion of a
    /// double to 32 bits (#2933), its digits in a radix or a fixed number of them (#3073), .NET's text of a floating-point number and a number read from a text (#3734), a string made of code units (#2994), whose helper panics where half of a
    /// surrogate pair would be left, or <see langword="null"/> for any other operation. Each reads its operands alone.
    /// </summary>
    private GoExpr? TextOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          return this.BytesOf(intrinsic) ?? this.CallHelper(GoHelpers.Utf16Length, intrinsic.Type, this.Expression(arguments[0]));
        case IrIntrinsicOp.StrCodeUnitAt when this.IsOfBytes(intrinsic):
          return this.ByteAt(intrinsic);
        case IrIntrinsicOp.StrSubstring when this.IsOfBytes(intrinsic):
          return this.PartOf(intrinsic);
        case IrIntrinsicOp.StrCodeUnitAt:
          return this.CallHelper(GoHelpers.CodeUnitAt, intrinsic.Type, this.Operands(arguments));
        case IrIntrinsicOp.FormatEcma when arguments[0].Type.IsFloat:
          return this.CallHelper(GoHelpers.FormatEcma, intrinsic.Type, this.Expression(arguments[0]));
        case IrIntrinsicOp.FormatRadix:
          return this.Digits(intrinsic);
        case IrIntrinsicOp.FixedEcma or IrIntrinsicOp.FixedDotNet: {
          this.Helper(GoHelpers.FormatEcma);
          var digits = new GoInt(NumberTextOperations.DigitsOf(intrinsic)!.Value);
          return this.CallHelper(intrinsic.Op == IrIntrinsicOp.FixedEcma ? GoHelpers.FixedEcma : GoHelpers.FixedDotNet, IrType.String, this.Expression(arguments[0]), digits);
        }
        case IrIntrinsicOp.ParseIntEcma: {
          this.Helper(GoHelpers.EcmaDigit);
          var operands = this.Operands(arguments);
          return this.CallHelper(GoHelpers.ParseIntEcma, intrinsic.Type, operands[0], operands.Length > 1 ? operands[1] : new GoInt(0));
        }
        case IrIntrinsicOp.FormatDotNet when arguments[0].Type == IrType.F32:
          return this.CallHelper(GoHelpers.FormatDotNet, IrType.String, this.Conversion(IrType.F64, this.Expression(arguments[0])), new GoInt(32));
        case IrIntrinsicOp.FormatDotNet when arguments[0].Type.IsFloat:
          return this.CallHelper(GoHelpers.FormatDotNet, IrType.String, this.Expression(arguments[0]), new GoInt(64));
        case IrIntrinsicOp.FormatVisualBasic: {
          var isSingle = arguments[0].Type.Representation == IrType.F32;
          var number = this.Expression(arguments[0]);
          return this.CallHelper(GoHelpers.FormatVisualBasic, IrType.String, isSingle ? this.Conversion(IrType.F64, number) : number, new GoInt(isSingle ? 7 : 15), new GoString(NumberTextOperations.SeparatorOf(intrinsic)!.Value.ToString()));
        }
        case IrIntrinsicOp.ParseDotNet:
          return this.Parsed(intrinsic.Type, this.Expression(arguments[0]));
        case IrIntrinsicOp.ParseNumberEcma:
          this.Helper(GoHelpers.EcmaSpace);
          this.Helper(GoHelpers.EcmaDigit);
          this.Helper(GoHelpers.ParseIntEcma);
          this.Helper(GoHelpers.DecimalLength);
          return this.CallHelper(GoHelpers.ParseNumberEcma, IrType.F64, this.Expression(arguments[0]));
        case IrIntrinsicOp.ParseFloatEcma:
          this.Helper(GoHelpers.EcmaSpace);
          this.Helper(GoHelpers.DecimalLength);
          return this.CallHelper(GoHelpers.ParseFloatEcma, IrType.F64, this.Expression(arguments[0]));
        case IrIntrinsicOp.ToInt32:
          this.Helper(GoHelpers.ToInt32Far);
          return this.CallHelper(GoHelpers.ToInt32, IrType.I32, this.Expression(arguments[0]));
        case IrIntrinsicOp.ToUint32:
          this.Helper(GoHelpers.ToInt32Far);
          return this.Conversion(IrType.U32, this.CallHelper(GoHelpers.ToInt32, IrType.I32, this.Expression(arguments[0])));
        case IrIntrinsicOp.StrSubstring:
          this.Helper(GoHelpers.Utf16Offset);
          return this.CallHelper(arguments.Count == 2 ? GoHelpers.SubstringFrom : GoHelpers.Substring, IrType.String, this.Operands(arguments));
        case IrIntrinsicOp.StrRepeat:
          return this.Repeated(arguments[0], arguments[1]);
        case IrIntrinsicOp.StrFromCodeUnit:
          return this.UnitText(arguments[0]);
        case IrIntrinsicOp.StrCompareOrdinal:
          return this.CallHelper(GoHelpers.CompareText, IrType.I32, this.Operands(arguments));
        case IrIntrinsicOp.RegexTest:
          return this.RegexTest(intrinsic);
        case IrIntrinsicOp.RegexExec:
          return this.RegexExec(intrinsic);
        default:
          return null;
      }
    }

    /// <summary>A text as .NET's <c>Parse</c> of a type reads it (#3734): the helper reads 64 bits and refuses what the type does not hold.</summary>
    private GoExpr Parsed(IrType type, GoExpr text) {
      this.Helper(GoHelpers.NumberTrimmed);
      this.Helper(type.IsFloat ? GoHelpers.DecimalLength : GoHelpers.Digits);
      var (helper, wide) = type.IsFloat ? (GoHelpers.ParseReal, IrType.F64) : type.IsSigned ? (GoHelpers.ParseSigned, IrType.I64) : (GoHelpers.ParseUnsigned, IrType.U64);
      var number = this.CallHelper(helper, wide, text, new GoInt(type.IsInteger ? type.Bits : type == IrType.F32 ? 32 : 64));
      return type == wide ? number : this.Conversion(type, number);
    }

    /// <summary>
    /// The digits of an integer (#3073) by Go's own functions, which box nothing: of its bits where the mode
    /// asks for them or the type has no sign, else with a minus sign, which the padding stays behind.
    /// </summary>
    private GoExpr Digits(IrIntrinsic intrinsic) {
      var (radix, padding, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
      var type = intrinsic.Arguments[0].Type.Representation;
      var value = this.Expression(intrinsic.Arguments[0]);
      var signed = type.IsSigned && mode == RadixMode.SignMagnitude;
      if (type.IsSigned && !signed)
        value = this.AsUnsigned(type, value);
      if (type.Bits < 64)
        value = this.Conversion(signed ? IrType.I64 : IrType.U64, value);

      GoExpr text = Call(Member("strconv", signed ? "FormatInt" : "FormatUint"), value, new GoInt(radix)) with { Type = IrType.String };
      if (upper && radix > 10)
        text = Call(Member("strings", "ToUpper"), text) with { Type = IrType.String };

      return padding > 1 ? this.CallHelper(GoHelpers.PadZeros, IrType.String, text, new GoInt(padding)) : text;
    }

    /// <summary>
    /// The string of one code unit: a literal of a constant, Go's own conversion of a byte, which is never
    /// half of a surrogate pair, and the helper that tests for one of any other.
    /// </summary>
    private GoExpr UnitText(IrExpr unit) => unit switch {
      IrConst { Value: var value } => this.Text(((char)value).ToString()),
      IrConvert { Operand: { Type.Representation: var from } narrow } when from == IrType.U8
        => new GoCall(Name("string"), [new GoCall(Name("rune"), [this.Expression(narrow)])]) { Type = IrType.String },
      _ => this.CallHelper(GoHelpers.UnitText, IrType.String, this.Expression(unit))
    };

    /// <summary>A string or the string of a code unit a number of times: Go's own function where the count is known not to be negative.</summary>
    private GoExpr Repeated(IrExpr text, IrExpr count) {
      var repeated = text.Type.IsString ? text : new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [text]);
      if (count is IrConst { Value: >= 0 and var times })
        return Call(Member("strings", "Repeat"), this.Expression(repeated), new GoInt(times)) with { Type = IrType.String };

      return this.CallHelper(GoHelpers.Repeat, IrType.String, this.Operands(repeated, count));
    }

    /// <summary>
    /// A comparison of the length of a string with a constant that only tells whether the string is
    /// empty, as the comparison with <c>""</c>, which counts nothing; <see langword="null"/> for any other.
    /// </summary>
    private GoBinary? EmptyTest(IrBinary binary) {
      var (length, constant, op) = Turned(binary);
      if (length is not IrIntrinsic { Op: IrIntrinsicOp.StrLength } counted || constant is not IrConst { Value: var bound })
        return null;

      var written = (op, bound) switch {
        (IrBinaryOp.Equal or IrBinaryOp.LessOrEqual, 0) or (IrBinaryOp.Less, 1) => "==",
        (IrBinaryOp.NotEqual or IrBinaryOp.Greater, 0) or (IrBinaryOp.GreaterOrEqual, 1) => "!=",
        _ => null
      };
      return written is null ? null : new GoBinary(this.Expression(counted.Arguments[0]), written, new GoString("") { Type = IrType.String }) { Type = IrType.Bool };
    }

  }

}
