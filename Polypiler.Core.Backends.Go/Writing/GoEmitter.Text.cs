using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// An operation on the code units of a string, a number's text by ECMA-262 or its conversion of a
    /// double to 32 bits (#2933), or <see langword="null"/> for any other operation. Each reads its
    /// operands alone; one that makes a string of code units, which may cut a surrogate pair, is not among them.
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
        default:
          return null;
      }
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
