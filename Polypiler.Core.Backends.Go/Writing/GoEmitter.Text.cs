using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// An operation on the code units of a string, a number's text by ECMA-262 or its conversion of a
    /// double to 32 bits (#2933), a string made of code units (#2994), whose helper panics where half of a
    /// surrogate pair would be left, or <see langword="null"/> for any other operation. Each reads its operands alone.
    /// </summary>
    private GoExpr? TextOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          return this.CallHelper(GoHelpers.Utf16Length, intrinsic.Type, this.Expression(arguments[0]));
        case IrIntrinsicOp.StrCodeUnitAt:
          return this.CallHelper(GoHelpers.CodeUnitAt, intrinsic.Type, this.Operands(arguments));
        case IrIntrinsicOp.FormatEcma when arguments[0].Type.IsFloat:
          return this.CallHelper(GoHelpers.FormatEcma, intrinsic.Type, this.Expression(arguments[0]));
        case IrIntrinsicOp.ParseIntEcma: {
          this.Helper(GoHelpers.EcmaDigit);
          var operands = this.Operands(arguments);
          return this.CallHelper(GoHelpers.ParseIntEcma, intrinsic.Type, operands[0], operands.Length > 1 ? operands[1] : new GoInt(0));
        }
        case IrIntrinsicOp.ToInt32:
          return this.CallHelper(GoHelpers.ToInt32, IrType.I32, this.Expression(arguments[0]));
        case IrIntrinsicOp.ToUint32:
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
        default:
          return null;
      }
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
      var (length, constant, op) = (binary.Left, binary.Right, binary.Op);
      if (length is IrConst)
        (length, constant, op) = (constant, length, op switch {
          IrBinaryOp.Less => IrBinaryOp.Greater,
          IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
          IrBinaryOp.Greater => IrBinaryOp.Less,
          IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
          _ => op
        });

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
