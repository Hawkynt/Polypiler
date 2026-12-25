using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Bytes and text in the charsets every JVM has (#2920): <c>bytes.toString(Charsets.UTF_8)</c>,
/// <c>String(bytes, charset)</c>, <c>String(bytes)</c>, <c>decodeToString()</c>, <c>text.toByteArray(charset)</c>,
/// <c>toByteArray()</c> and <c>encodeToByteArray()</c>, of <c>Charsets</c> and <c>StandardCharsets</c>'s
/// <c>UTF_8</c>, <c>US_ASCII</c> and <c>ISO_8859_1</c>; UTF-8 where none is named, as Kotlin has it whatever the
/// platform. The functions of the module that decode and encode replace what a charset cannot hold as the JDK's
/// decoders and encoders do: a byte sequence that is no UTF-8 by its maximal subpart (Unicode 3.9, D93b) with one
/// U+FFFD, the three bytes of a surrogate's encoding with one; a byte above 0x7F in US-ASCII with one; a code unit
/// a charset cannot encode, an unpaired surrogate or - in US-ASCII and ISO-8859-1 - a surrogate pair, with one '?'.
/// The other charsets, and a charset held in a variable, are refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Charsets

  /// <summary>The charsets the subset decodes and encodes.</summary>
  private enum Charset { Utf8, Ascii, Latin1 }

  /// <summary>The charset an argument names: a constant of <c>Charsets</c> or <c>StandardCharsets</c>; refused for any other.</summary>
  private Charset CharsetOf(KExpression argument)
    => argument is KMember { Name: "UTF_8" or "US_ASCII" or "ISO_8859_1", Receiver: KName { Name: "Charsets" or "StandardCharsets" } or KMember { Name: "Charsets" or "StandardCharsets" } } member
      && (member.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is null && this.TypeNamed(owner) is null)
      ? member.Name switch { "UTF_8" => Charset.Utf8, "US_ASCII" => Charset.Ascii, _ => Charset.Latin1 }
      : throw Refuse(KotlinFrontend.Function, argument, "a charset other than Charsets.UTF_8, US_ASCII and ISO_8859_1, named where it is used, is outside the imported subset");

  /// <summary>Bytes decoded into text: a function of the module per charset.</summary>
  private IrExpr Decoded(IrExpr bytes, Charset charset) => new IrCall(charset switch {
    Charset.Utf8 => this.DecodeUtf8(),
    _ => this.DecodeSingleByte(charset)
  }, IrType.String, [bytes]);

  /// <summary>Text encoded into bytes: a function of the module per charset.</summary>
  private IrExpr Encoded(IrExpr text, Charset charset) => new IrCall(this.Encode(charset), IrType.Array(IrType.I8), [text]);

  /// <summary>The byte at an index of a byte array, as the unsigned value 0 to 255.</summary>
  private static IrExpr Octet(IrExpr bytes, IrExpr index) => Binary(IrBinaryOp.And, new IrConvert(IrType.I32, new IrArrayLoad(bytes, index)), Integer(0xFF));

  /// <summary>The code unit of an <c>i32</c>.</summary>
  private static IrExpr CodeUnit(IrExpr value) => new IrConvert(IrType.U16, value);

  /// <summary><c>local = local + amount</c>.</summary>
  private static IrStmt Advance(IrLocal local, IrExpr amount) => new IrAssign(local, Binary(IrBinaryOp.Add, Local(local), amount));

  /// <summary>
  /// The function of UTF-8 decoding: a well-formed sequence (Unicode 3.9, table 3-7) is its code point, a
  /// supplementary one a surrogate pair; a byte that starts none, or the start of a sequence cut short by a byte
  /// outside the range its place allows or by the end, is one U+FFFD, decoding going on at that byte; the
  /// encoding of a surrogate, ED A0..BF 80..BF, is one U+FFFD for its three bytes. No text is longer than its bytes.
  /// </summary>
  private string DecodeUtf8() => this.Helper("decode utf8", IrType.String, [new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => {
    var bytes = Local(parameters[0]);
    var (count, units, at, read) = (new IrLocal("count", IrType.I32), new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("at", IrType.I32), new IrLocal("read", IrType.I32));
    var (lead, need, low, high) = (new IrLocal("lead", IrType.I32), new IrLocal("need", IrType.I32), new IrLocal("low", IrType.I32), new IrLocal("high", IrType.I32));
    var (code, taken, whole, next) = (new IrLocal("code", IrType.I32), new IrLocal("taken", IrType.I32), new IrLocal("whole", IrType.Bool), new IrLocal("next", IrType.I32));
    IrStmt Put(IrExpr unit) => new IrBlock([new IrStore(Local(units), Local(at), CodeUnit(unit)), Advance(at, Integer(1))]);
    var continuation = new IrBlock([
      new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Binary(IrBinaryOp.Add, Local(read), Local(taken)), Local(count)), new IrBlock([new IrAssign(whole, new IrConst(IrType.Bool, 0))]), new IrBlock([
        new IrAssign(next, Octet(bytes, Binary(IrBinaryOp.Add, Local(read), Local(taken)))),
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, Local(next), Local(low)), Binary(IrBinaryOp.Greater, Local(next), Local(high))),
          new IrBlock([new IrAssign(whole, new IrConst(IrType.Bool, 0))]),
          new IrBlock([
            new IrAssign(code, Binary(IrBinaryOp.Or, Binary(IrBinaryOp.ShiftLeft, Local(code), Integer(6)), Binary(IrBinaryOp.And, Local(next), Integer(0x3F)))),
            new IrAssign(low, Integer(0x80)),
            new IrAssign(high, Integer(0xBF)),
            Advance(taken, Integer(1))
          ]))
      ]))
    ]);
    var supplementary = Binary(IrBinaryOp.Subtract, Local(code), Integer(0x10000));
    var sequence = new IrBlock([
      new IrAssign(need, new IrConditional(Within(Local(lead), 0xC2, 0xDF), Integer(1),
        new IrConditional(Within(Local(lead), 0xE0, 0xEF), Integer(2), new IrConditional(Within(Local(lead), 0xF0, 0xF4), Integer(3), Integer(0))))),
      new IrAssign(low, new IrConditional(Binary(IrBinaryOp.Equal, Local(lead), Integer(0xE0)), Integer(0xA0),
        new IrConditional(Binary(IrBinaryOp.Equal, Local(lead), Integer(0xF0)), Integer(0x90), Integer(0x80)))),
      new IrAssign(high, new IrConditional(Binary(IrBinaryOp.Equal, Local(lead), Integer(0xF4)), Integer(0x8F), Integer(0xBF))),
      new IrIf(Binary(IrBinaryOp.Equal, Local(need), Integer(0)), new IrBlock([Put(Integer(0xFFFD)), Advance(read, Integer(1))]), new IrBlock([
        new IrAssign(code, Binary(IrBinaryOp.And, Local(lead), Binary(IrBinaryOp.ShiftRightLogical, Integer(0x3F), Local(need)))),
        new IrAssign(taken, Integer(1)),
        new IrAssign(whole, new IrConst(IrType.Bool, 1)),
        new IrWhile(Binary(IrBinaryOp.LogicalAnd, Local(whole), Binary(IrBinaryOp.LessOrEqual, Local(taken), Local(need))), continuation),
        new IrIf(Local(whole), new IrBlock([
          Advance(read, Binary(IrBinaryOp.Add, Local(need), Integer(1))),
          new IrIf(Within(Local(code), 0xD800, 0xDFFF), new IrBlock([Put(Integer(0xFFFD))]),
            new IrBlock([new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Local(code), Integer(0x10000)), new IrBlock([
              Put(Binary(IrBinaryOp.Add, Integer(0xD800), Binary(IrBinaryOp.ShiftRightLogical, supplementary, Integer(10)))),
              Put(Binary(IrBinaryOp.Add, Integer(0xDC00), Binary(IrBinaryOp.And, supplementary, Integer(0x3FF))))
            ]), new IrBlock([Put(Local(code))]))]))
        ]), new IrBlock([Put(Integer(0xFFFD)), Advance(read, Local(taken))]))
      ]))
    ]);
    return [
      new IrDeclare(count, new IrArrayLength(bytes)),
      new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), Local(count))),
      new IrDeclare(at, Integer(0)),
      new IrDeclare(read, Integer(0)),
      new IrDeclare(lead, Integer(0)),
      new IrDeclare(need, Integer(0)),
      new IrDeclare(low, Integer(0)),
      new IrDeclare(high, Integer(0)),
      new IrDeclare(code, Integer(0)),
      new IrDeclare(taken, Integer(0)),
      new IrDeclare(whole, new IrConst(IrType.Bool, 0)),
      new IrDeclare(next, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(read), Local(count)), new IrBlock([
        new IrAssign(lead, Octet(bytes, Local(read))),
        new IrIf(Binary(IrBinaryOp.Less, Local(lead), Integer(0x80)), new IrBlock([Put(Local(lead)), Advance(read, Integer(1))]), sequence)
      ])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units), Integer(0), Local(at)]))
    ];
  });

  /// <summary>The function of ISO-8859-1 decoding, a byte its code unit, or of US-ASCII, a byte above 0x7F U+FFFD.</summary>
  private string DecodeSingleByte(Charset charset) => this.Helper($"decode {charset}", IrType.String, [new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => {
    var bytes = Local(parameters[0]);
    var (units, index) = (new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("index", IrType.I32));
    IrExpr octet = Octet(bytes, Local(index));
    var unit = charset == Charset.Latin1 ? octet : new IrConditional(Binary(IrBinaryOp.Less, octet, Integer(0x80)), octet, Integer(0xFFFD));
    return [
      new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), new IrArrayLength(bytes))),
      new IrDeclare(index, Integer(0)),
      new IrFor(Binary(IrBinaryOp.Less, Local(index), new IrArrayLength(bytes)), new IrBlock([new IrStore(Local(units), Local(index), CodeUnit(unit))]),
        new IrBlock([Advance(index, Integer(1))])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units)]))
    ];
  });

  /// <summary>
  /// The function of encoding into a charset: UTF-8 of each code point, a surrogate pair four bytes, an unpaired
  /// surrogate '?'; US-ASCII and ISO-8859-1 a code unit up to 0x7F or 0xFF its byte, any other '?', a surrogate
  /// pair one '?'. The bytes are copied into an array of their count.
  /// </summary>
  private string Encode(Charset charset) => this.Helper($"encode {charset}", IrType.Array(IrType.I8), [new IrLocal("text", IrType.String)], parameters => {
    var text = Local(parameters[0]);
    var (count, bytes, at, index, unit, other) = (new IrLocal("count", IrType.I32), new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("at", IrType.I32),
      new IrLocal("index", IrType.I32), new IrLocal("unit", IrType.I32), new IrLocal("other", IrType.I32));
    var result = new IrLocal("result", IrType.Array(IrType.I8));
    IrStmt Put(IrExpr value) => new IrBlock([new IrStore(Local(bytes), Local(at), new IrConvert(IrType.I8, value)), Advance(at, Integer(1))]);
    IrExpr UnitAt(IrExpr position) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, position]));
    // A high surrogate before a low one: the pair is one code point.
    var paired = Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xD800, 0xDBFF), Binary(IrBinaryOp.LogicalAnd,
      Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Add, Local(index), Integer(1)), Local(count)),
      Within(UnitAt(Binary(IrBinaryOp.Add, Local(index), Integer(1))), 0xDC00, 0xDFFF)));
    var point = Binary(IrBinaryOp.Add, Integer(0x10000), Binary(IrBinaryOp.Or, Binary(IrBinaryOp.ShiftLeft, Binary(IrBinaryOp.Subtract, Local(unit), Integer(0xD800)), Integer(10)),
      Binary(IrBinaryOp.Subtract, Local(other), Integer(0xDC00))));
    IrStmt step = charset == Charset.Utf8
      ? new IrIf(Binary(IrBinaryOp.Less, Local(unit), Integer(0x80)), new IrBlock([Put(Local(unit))]),
        new IrBlock([new IrIf(Binary(IrBinaryOp.Less, Local(unit), Integer(0x800)), new IrBlock([
          Put(Binary(IrBinaryOp.Or, Integer(0xC0), Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(6)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Local(unit), Integer(0x3F))))
        ]), new IrBlock([new IrIf(paired, new IrBlock([
          new IrAssign(other, UnitAt(Binary(IrBinaryOp.Add, Local(index), Integer(1)))),
          new IrAssign(unit, point),
          Put(Binary(IrBinaryOp.Or, Integer(0xF0), Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(18)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(12)), Integer(0x3F)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(6)), Integer(0x3F)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Local(unit), Integer(0x3F)))),
          Advance(index, Integer(1))
        ]), new IrBlock([new IrIf(Within(Local(unit), 0xD800, 0xDFFF), new IrBlock([Put(Integer('?'))]), new IrBlock([
          Put(Binary(IrBinaryOp.Or, Integer(0xE0), Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(12)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(6)), Integer(0x3F)))),
          Put(Binary(IrBinaryOp.Or, Integer(0x80), Binary(IrBinaryOp.And, Local(unit), Integer(0x3F))))
        ]))]))]))]))
      : new IrIf(paired, new IrBlock([Put(Integer('?')), Advance(index, Integer(1))]),
        new IrBlock([Put(new IrConditional(Binary(IrBinaryOp.LessOrEqual, Local(unit), Integer(charset == Charset.Ascii ? 0x7F : 0xFF)), Local(unit), Integer('?')))]));
    return [
      new IrDeclare(count, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text])),
      new IrDeclare(bytes, new IrNewArray(IrType.Array(IrType.I8), Binary(IrBinaryOp.Multiply, Local(count), Integer(charset == Charset.Utf8 ? 3 : 1)))),
      new IrDeclare(at, Integer(0)),
      new IrDeclare(unit, Integer(0)),
      .. charset == Charset.Utf8 ? [new IrDeclare(other, Integer(0))] : (IrStmt[])[],
      new IrDeclare(index, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), Local(count)), new IrBlock([
        new IrAssign(unit, UnitAt(Local(index))),
        step,
        Advance(index, Integer(1))
      ])),
      new IrDeclare(result, new IrNewArray(IrType.Array(IrType.I8), Local(at))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [Local(bytes), Integer(0), Local(result), Integer(0), Local(at)])),
      new IrReturn(Local(result))
    ];
  });

  #endregion

}
