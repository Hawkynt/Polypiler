using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Strings of ASCII alone (#3478): a code unit is a byte, so Go measures, indexes and cuts them itself.
  private sealed partial class Writer {

    /// <summary>What is known of the strings of the function being written.</summary>
    private GoAsciiTexts _ascii = GoAsciiTexts.None;

    /// <summary>The length of a string of ASCII; <see langword="null"/> for any other.</summary>
    private GoExpr? BytesOf(IrIntrinsic length)
      => this._ascii.Knows(length) ? this.Conversion(IrType.I32, Call(Name("len"), this.Expression(length.Arguments[0]))) : null;

    /// <summary>
    /// Whether a code unit or a part of a string is one of its bytes in Go: that of a string of ASCII, unless the module
    /// asks for a class of the library, which tells its trap from Go's. Go refuses to compile a constant that is
    /// negative, no <c>int</c>, or outside a literal.
    /// </summary>
    private bool IsOfBytes(IrExpr expression) {
      if (this._asksForClasses || expression is not IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt or IrIntrinsicOp.StrSubstring, Arguments: [var text, var start, ..] arguments } operation)
        return false;

      var literal = text as IrStrConst;
      if (!(literal is null ? this._ascii.Knows(operation) : literal.Value.All(char.IsAscii)) || arguments.Skip(1).Any(bound => bound is not (IrConst { Value: >= 0 }) && IsConstant(bound)))
        return false;

      var low = start is IrConst { Value: var first } ? first : 0;
      var high = low + (arguments is [_, _, IrConst { Value: var count }] ? count : 0);
      return high <= (literal?.Value.Length - (operation.Op == IrIntrinsicOp.StrCodeUnitAt ? 1 : 0) ?? int.MaxValue);
    }

    /// <summary>The code unit of a string of ASCII at an index.</summary>
    private GoExpr ByteAt(IrIntrinsic unit) {
      var operands = this.Operands(unit.Arguments);
      return this.Conversion(IrType.U16, this.ElementAt(operands[0], operands[1]) with { Type = IrType.U8 });
    }

    /// <summary>
    /// A part of a string of ASCII. The start is written twice, <c>s[i:i+n]</c>, where it is a variable, a constant or a
    /// conversion of one. A sum past an <c>int32</c> wraps below the start, and Go panics as the IR traps.
    /// </summary>
    private GoExpr PartOf(IrIntrinsic part) {
      var (start, count) = (part.Arguments[1], part.Arguments.ElementAtOrDefault(2));
      // i and the lower of 2 and length-i on 64 bits, where no sum wraps.
      if (this._ascii.Keeps(start) && count is IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [IrConst { Value: >= 0 } most, IrBinary { Op: IrBinaryOp.Subtract } left] } && left.Right == start && this._ascii.IsLength(left.Left)) {
        var counter = ((IrConvert)start).Operand;
        var end = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [new IrBinary(IrBinaryOp.Add, counter, new IrConst(IrType.I64, most.Value)), new IrConvert(IrType.I64, left.Left)]);
        var parts = this.Operands(part.Arguments[0], counter, end);
        return Cut(parts[0], parts[1], parts[2]);
      }

      var operands = this.Operands(part.Arguments);
      var (text, low) = (operands[0], this._ascii.Keeps(start) && count is (null or IrConst) ? this.Expression(((IrConvert)start).Operand) : Length(operands[1]));
      if (start is IrConst { Value: 0 })
        return count is null ? text : Cut(text, null, Length(operands[2]));

      if (count is null)
        return Cut(text, low, null);

      if (start is IrConst { Value: var first } && count is IrConst { Value: var number })
        return Cut(text, low, new GoInt(first + number));

      if ((start is IrConvert { Contract: IrConversion.Wrap, Operand: { Type.IsInteger: true } converted } ? converted : start) is not (IrLocalRef or IrConst))
        return Cut(Cut(text, low, null), null, Length(operands[2]));

      // The end the number was computed from.
      if (count is IrBinary { Op: IrBinaryOp.Subtract } difference && difference.Right == start && IrPurity.IsPure(difference.Left) && operands[2] is GoBinary { Op: "-" } written)
        return Cut(text, low, Length(written.Left));

      return Cut(text, low, new GoBinary(low, "+", operands[2]));
    }

    private static GoSliceExpr Cut(GoExpr text, GoExpr? low, GoExpr? high) => new(text, low, high) { Type = IrType.String };

  }

}
