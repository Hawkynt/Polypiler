using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>The string functions that need more than a helper of the subset (#1592): the case of a string, and <c>Split</c> and <c>Join</c>, which make and read arrays of <c>Variant</c>s.</summary>
internal sealed partial class VbaLowerer {

  /// <summary>The comparison an argument of <c>InStr</c> names: <c>vbBinaryCompare</c> (0) or <c>vbTextCompare</c> (1), a constant.</summary>
  private long Compare(VbaExpr argument, string function, int line)
    => this.Expression(argument).Expr is IrConst { Type.IsInteger: true, Value: 0 or 1 } constant
      ? constant.Value
      : throw this.Unsupported(line, $"{function} with a comparison other than the constant vbBinaryCompare (0) or vbTextCompare (1)");

  /// <summary>A string in upper or lower case: the letters of ASCII and of Latin-1.</summary>
  private VbaValue Cased(VbaValue text, bool upper) => this.Helper("PlyCase", text, new(new IrConst(IrType.Bool, upper ? 1 : 0), VbaType.Boolean));

  /// <summary>
  /// <c>Split</c>: the parts between the separators, as an array of <c>Variant</c>s from 0 that hold
  /// strings; with a <paramref name="limit"/> other than -1 at most that many, the last of which holds
  /// the rest of the string. An empty string gives no part, an empty separator the whole string.
  /// </summary>
  private VbaValue Split(VbaValue text, VbaValue separator, VbaValue limit) {
    var source = this.Temporary(IrType.String, text.Expr);
    var by = this.Temporary(IrType.String, separator.Expr);
    var most = this.Temporary(IrType.I32, limit.Expr);
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Length(IrLocal local) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Ref(local)]);
    IrExpr Add(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);
    var strings = IrType.Array(IrType.String);
    var parts = this.Temporary(strings, new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(source), I32(0)), new IrIntrinsic(IrIntrinsicOp.ArrayOf, strings, []),
      new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(by), I32(0)), new IrIntrinsic(IrIntrinsicOp.ArrayOf, strings, [Ref(source)]),
        new IrIntrinsic(IrIntrinsicOp.StrSplit, strings, [Ref(source), Ref(by), I32(-1)]))));
    // The number of parts: all of them, or the limit where it is smaller; a limit below -1 is error 5.
    var count = this.Temporary(IrType.I32, new IrArrayLength(Ref(parts)));
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Less, Ref(most), I32(-1)), new IrBlock([new IrThrow(New(IrExceptionClass.ArgumentException))]), null));
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, Ref(most), I32(0)), new IrBinary(IrBinaryOp.Less, Ref(most), Ref(count))),
      new IrBlock([new IrAssign(count, Ref(most))]), null));
    var result = VbaType.ArrayOf(VbaType.Variant, 0);
    var items = this.Temporary(result.Ir, new IrNewArray(result.Ir, Ref(count)));
    var index = this.Temporary(IrType.I32, I32(0));
    var offset = this.Temporary(IrType.I32, I32(0));
    var rest = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Equal, Ref(index), new IrBinary(IrBinaryOp.Subtract, Ref(count), I32(1))),
      new IrBinary(IrBinaryOp.Less, Ref(count), new IrArrayLength(Ref(parts))));
    var part = new IrConditional(rest,
      new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Ref(source), Ref(offset)]),
      new IrArrayLoad(Ref(parts), Ref(index)));
    this._pending.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(index), Ref(count)), new IrBlock([
      new IrStore(Ref(items), Ref(index), new IrVariantOf(IrVariantTag.String, part)),
      new IrAssign(offset, Add(Add(Ref(offset), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrArrayLoad(Ref(parts), Ref(index))])), Length(by))),
      new IrAssign(index, Add(Ref(index), I32(1)))
    ])));
    return new(Ref(items), result);
  }

  /// <summary><c>Join</c>: the text of every element of an array, the separator between each two.</summary>
  private VbaValue Join(VbaValue array, VbaValue separator, int line) {
    var source = this.Temporary(array.Type.Ir, array.Expr);
    var by = this.Temporary(IrType.String, separator.Expr);
    var joined = this.Temporary(IrType.String, new IrStrConst(""));
    var index = this.Temporary(IrType.I32, I32(0));
    var saved = this._pending;
    this._pending = [];
    var text = this.Text(this.Element(new IrArrayLoad(new IrLocalRef(source), new IrLocalRef(index)), array.Type.Element!), line);
    var converting = this._pending;
    this._pending = saved;
    IrExpr Concat(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]);
    this._pending.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(new IrLocalRef(source))), new IrBlock([
      .. converting,
      new IrIf(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(index), I32(0)), new IrBlock([new IrAssign(joined, Concat(new IrLocalRef(joined), new IrLocalRef(by)))]), null),
      new IrAssign(joined, Concat(new IrLocalRef(joined), text)),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I32(1)))
    ])));
    return new(new IrLocalRef(joined), VbaType.String);
  }

}
