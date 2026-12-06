using System.Linq;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>An encoding <c>bytes.decode</c> imports (#1854).</summary>
internal enum PyCodec {

  /// <summary>UTF-8, as CPython's decoder reads it.</summary>
  Utf8,

  /// <summary>ASCII: the bytes 0 to 127.</summary>
  Ascii,

  /// <summary>Latin-1: every byte the code point of its value.</summary>
  Latin1

}

/// <summary>An error handler <c>bytes.decode</c> imports (#1854).</summary>
internal enum PyDecodeErrors {

  /// <summary><c>strict</c>: <c>UnicodeDecodeError</c>.</summary>
  Strict,

  /// <summary><c>replace</c>: one U+FFFD for each invalid part.</summary>
  Replace,

  /// <summary><c>ignore</c>: the invalid part left out.</summary>
  Ignore

}

internal sealed partial class PythonHelpers {

  /// <summary>
  /// <c>b.decode(encoding, errors)</c>: the text of the bytes. UTF-8 reads as CPython's decoder does
  /// (RFC 3629; the Unicode Standard §3.9, Table 3-7): a byte that starts no sequence, a byte that does
  /// not continue one - which leaves out surrogates, overlong forms and values beyond U+10FFFF - and a
  /// sequence the end cuts off are each one invalid part; ASCII refuses each byte from 128 on. A strict
  /// decode raises <c>UnicodeDecodeError</c>, an <see cref="IrExceptionClass.IoError"/> of the kind
  /// <see cref="IrIoErrorKind.InvalidData"/>, with CPython's message; <c>replace</c> puts U+FFFD in the
  /// place of each invalid part, <c>ignore</c> leaves it out. Latin-1 cannot fail.
  /// </summary>
  public IrCall Decode(IrExpr bytes, PyCodec codec, PyDecodeErrors errors)
    => codec == PyCodec.Latin1 ? this.DecodeLatin1(bytes) : this.Call($"PyDecode{codec}{errors}", IrType.String, [bytes], name => {
      var (b, n, i, c, need, k, d, low, high, point, state, units, m) = (Local("bytes", _bytes), Local("n", IrType.I32), Local("i", IrType.I32), Local("c", IrType.I32),
        Local("need", IrType.I32), Local("k", IrType.I32), Local("d", IrType.I32), Local("low", IrType.I32), Local("high", IrType.I32), Local("point", IrType.I32),
        Local("state", IrType.I32), Local("units", IrType.Array(IrType.U16)), Local("m", IrType.I32));
      IrExpr Byte(IrExpr index) => Convert(IrType.I32, new IrArrayLoad(Ref(b), index));
      IrExpr Text(string text) => new IrStrConst(text);
      IrExpr Cat(IrExpr left, IrExpr right) => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, left, right);
      IrExpr Decimal(IrExpr value) => Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, value);
      IrStmt Put(IrExpr unit) => Block(new IrStore(Ref(units), Ref(m), Convert(IrType.U16, unit)), Assign(m, Plus(Ref(m), Int32(1))));
      IrExpr Pick(IrExpr condition, int whenTrue, IrExpr whenFalse) => Choose(condition, Int32(whenTrue), whenFalse);

      // The invalid part from i to end: raised, replaced or left out; the decode goes on at end.
      IrStmt Fail(IrExpr end, string reason, bool one) {
        var single = Cat(Cat(Text("byte 0x"), Intrinsic(IrIntrinsicOp.FormatRadix, IrType.String, Ref(c), Int32(16), Int32(2), Bool(false), Int32((int)RadixMode.SignMagnitude))),
          Cat(Text(" in position "), Decimal(Ref(i))));
        var range = Cat(Cat(Text("bytes in position "), Decimal(Ref(i))), Cat(Text("-"), Decimal(Binary(IrBinaryOp.Subtract, end, Int32(1)))));
        var message = Cat(Cat(Text($"'{(codec == PyCodec.Ascii ? "ascii" : "utf-8")}' codec can't decode "), one ? single : Choose(Equal(end, Plus(Ref(i), Int32(1))), single, range)), Text(": " + reason));
        IrStmt handled = errors switch {
          PyDecodeErrors.Strict => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [message, Int32((int)IrIoErrorKind.InvalidData)])),
          PyDecodeErrors.Replace => Put(Int32(0xFFFD)),
          _ => Block()
        };
        return errors == PyDecodeErrors.Strict ? handled : Block(handled, Assign(i, end));
      }

      IrStmt Sequence() => Block(
        Assign(need, Pick(Less(Ref(c), Int32(0xE0)), 1, Pick(Less(Ref(c), Int32(0xF0)), 2, Int32(3)))),
        Assign(low, Pick(Equal(Ref(c), Int32(0xE0)), 0xA0, Pick(Equal(Ref(c), Int32(0xF0)), 0x90, Int32(0x80)))),
        Assign(high, Pick(Equal(Ref(c), Int32(0xED)), 0x9F, Pick(Equal(Ref(c), Int32(0xF4)), 0x8F, Int32(0xBF)))),
        Assign(point, Binary(IrBinaryOp.And, Ref(c), Pick(Equal(Ref(need), Int32(1)), 0x1F, Pick(Equal(Ref(need), Int32(2)), 0x0F, Int32(0x07))))),
        Assign(state, Int32(0)),
        Assign(k, Int32(1)),
        new IrWhile(And(Equal(Ref(state), Int32(0)), Binary(IrBinaryOp.LessOrEqual, Ref(k), Ref(need))), Block(
          new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Plus(Ref(i), Ref(k)), Ref(n)), Block(Assign(state, Int32(1))), Block(
            Assign(d, Byte(Plus(Ref(i), Ref(k)))),
            new IrIf(Or(Less(Ref(d), Ref(low)), Binary(IrBinaryOp.Greater, Ref(d), Ref(high))), Block(Assign(state, Int32(2))), Block(
              Assign(point, Binary(IrBinaryOp.Or, Binary(IrBinaryOp.ShiftLeft, Ref(point), Int32(6)), Binary(IrBinaryOp.And, Ref(d), Int32(0x3F)))),
              Assign(low, Int32(0x80)),
              Assign(high, Int32(0xBF)),
              Assign(k, Plus(Ref(k), Int32(1))))))))),
        new IrIf(Equal(Ref(state), Int32(1)), Block(Fail(Ref(n), "unexpected end of data", false)), Block(
          new IrIf(Equal(Ref(state), Int32(2)), Block(Fail(Plus(Ref(i), Ref(k)), "invalid continuation byte", false)), Block(
            new IrIf(Less(Ref(point), Int32(0x10000)), Block(Put(Ref(point))), Block(
              Put(Plus(Int32(0xD800), Binary(IrBinaryOp.ShiftRight, Binary(IrBinaryOp.Subtract, Ref(point), Int32(0x10000)), Int32(10)))),
              Put(Plus(Int32(0xDC00), Binary(IrBinaryOp.And, Ref(point), Int32(0x3FF)))))),
            Assign(i, Plus(Plus(Ref(i), Ref(need)), Int32(1))))))));

      IrStmt NonAscii() => codec switch {
        PyCodec.Ascii => Fail(Plus(Ref(i), Int32(1)), "ordinal not in range(128)", true),
        _ => new IrIf(Or(Less(Ref(c), Int32(0xC2)), Binary(IrBinaryOp.Greater, Ref(c), Int32(0xF4))), Block(Fail(Plus(Ref(i), Int32(1)), "invalid start byte", true)), Block(Sequence()))
      };

      // A byte gives at most one code unit: the UTF-16 of the text is never longer than the bytes.
      // Only UTF-8 reads sequences of more than one byte.
      IrLocal[] sequence = codec == PyCodec.Utf8 ? [need, k, d, low, high, point, state] : [];
      return Function(name, IrType.String, [b], [n, i, c, units, m, .. sequence], [
        new IrDeclare(n, new IrArrayLength(Ref(b))),
        new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), Ref(n))),
        new IrDeclare(m, Int32(0)),
        new IrDeclare(i, Int32(0)),
        new IrDeclare(c, Int32(0)),
        .. sequence.Select(local => (IrStmt)new IrDeclare(local, Int32(0))),
        new IrWhile(Less(Ref(i), Ref(n)), Block(
          Assign(c, Byte(Ref(i))),
          new IrIf(Less(Ref(c), Int32(0x80)), Block(Put(Ref(c)), Assign(i, Plus(Ref(i), Int32(1)))), Block(NonAscii())))),
        Return(Intrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, Ref(units), Int32(0), Ref(m)))]);
    });

  /// <summary><c>b.decode("latin-1")</c>: every byte the code point of its value.</summary>
  private IrCall DecodeLatin1(IrExpr bytes)
    => this.Call("PyDecodeLatin1", IrType.String, [bytes], name => {
      var (b, units, i) = (Local("bytes", _bytes), Local("units", IrType.Array(IrType.U16)), Local("i", IrType.I32));
      return Function(name, IrType.String, [b], [units, i],
        new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), new IrArrayLength(Ref(b)))),
        new IrDeclare(i, Int32(0)),
        Counted(i, new IrArrayLength(Ref(b)), new IrStore(Ref(units), Ref(i), Convert(IrType.U16, new IrArrayLoad(Ref(b), Ref(i))))),
        Return(Intrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, Ref(units), Int32(0), new IrArrayLength(Ref(b)))));
    });

}
