using System.Collections.Generic;
using System.Linq;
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
/// UTF-16, UTF-16BE and UTF-16LE (#3374) follow the JDK's byte order marks and replace with U+FFFD. A charset may be a
/// value of <c>java.nio.charset.Charset</c> (#3374), a parameter, a variable or a property, which the functions of the
/// module dispatch on by its code; <c>String(bytes, offset, length)</c> decodes a range. The other charsets,
/// <c>Charset.forName</c> and <c>charset(name)</c> are refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Charsets

  /// <summary>The charsets the subset decodes and encodes, in the order of their codes in a <c>Charset</c> value.</summary>
  private enum Charset { Utf8, Ascii, Latin1, Utf16, Utf16Be, Utf16Le }

  /// <summary>The members of <c>Charsets</c> and <c>StandardCharsets</c>, by the code of their charset.</summary>
  private static readonly string[] _charsetMembers = ["UTF_8", "US_ASCII", "ISO_8859_1", "UTF_16", "UTF_16BE", "UTF_16LE"];

  /// <summary>The canonical names of the charsets, as <c>name()</c> gives them, by the code of their charset.</summary>
  private static readonly string[] _charsetNames = ["UTF-8", "US-ASCII", "ISO-8859-1", "UTF-16", "UTF-16BE", "UTF-16LE"];

  /// <summary>The class of the charsets as values (#3374), made at the first use: the code of the charset.</summary>
  private Container? _charset;

  private Container CharsetClass(KNode at) => this._charset ??= this.LibraryClass("Charset", [("code", TypeRef("Int"), IrType.I32)], at);

  /// <summary>Whether a type is the class of the charsets.</summary>
  private bool IsCharset(IrType type) => this._charset is { } made && type == IrType.Object(made.Type!);

  private IrType CharsetType(KNode at) => IrType.Object(this.CharsetClass(at).Type!);

  /// <summary>The code of a charset value.</summary>
  private IrExpr CharsetCode(IrExpr charset) => new IrFieldLoad(charset, this._charset!.Fields[0]);

  /// <summary>A charset as a value.</summary>
  private IrExpr NewCharset(Charset charset, KNode at) {
    var type = this.CharsetClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [Integer((int)charset)]);
  }

  /// <summary><c>java.nio.charset.Charset</c>, also by its simple name imported, or <see langword="null"/>.</summary>
  private IrType? CharsetTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.nio.charset.Charset" => this.CharsetType(type),
    "Charset" when this._imports.Any(import => import is "java.nio.charset.Charset" or "java.nio.charset.*") && this.TypeNamed("Charset") is null => this.CharsetType(type),
    _ => null
  };

  /// <summary>
  /// The charset a member of <c>Charsets</c> or <c>StandardCharsets</c> names, also qualified; <see langword="null"/> for any
  /// other expression, and refused for a member of either the subset does not have.
  /// </summary>
  private Charset? ConstantCharset(KExpression expression) {
    if (expression is not KMember { Receiver: KName { Name: "Charsets" or "StandardCharsets" } or KMember { Name: "Charsets" or "StandardCharsets" } } member
        || member.Receiver is KName { Name: var owner } && (this.Scope.Find(owner) is not null || this.TypeNamed(owner) is not null))
      return null;

    var code = System.Array.IndexOf(_charsetMembers, member.Name);
    return code >= 0 ? (Charset)code
      : throw Refuse(KotlinFrontend.Function, member, $"the charset '{member.Name}' is outside the imported subset: {string.Join(", ", _charsetMembers)} of Charsets and StandardCharsets are in it");
  }

  /// <summary><c>Charsets.UTF_8</c> and its siblings read as values, or <see langword="null"/>.</summary>
  private IrExpr? CharsetConstant(KMember member) => this.ConstantCharset(member) is { } charset ? this.NewCharset(charset, member) : null;

  /// <summary>A charset argument that is not a constant: a value of the type <c>Charset</c>; <c>Charset.forName</c> and <c>charset(name)</c> are refused by name.</summary>
  private IrExpr CharsetValue(KExpression argument) {
    if (argument is KCall { Callee: KMember { Name: "forName", Receiver: KName { Name: "Charset" } or KMember { Name: "Charset" } } })
      throw Refuse(KotlinFrontend.Function, argument, "Charset.forName is outside the imported subset: a charset is a member of Charsets or StandardCharsets");

    if (argument is KCall { Callee: KName { Name: "charset" } } && !this.DeclaresFunction("charset"))
      throw Refuse(KotlinFrontend.Function, argument, "charset(name) is outside the imported subset: a charset is a member of Charsets or StandardCharsets");

    var value = this.Value(this.Expression(argument, null));
    return this.IsCharset(value.Type) ? value
      : throw Refuse(KotlinFrontend.Function, argument, $"a charset of a {Spelled(value.Type)} is outside the imported subset: a member of Charsets or StandardCharsets, or a Charset value, is in it");
  }

  /// <summary>Bytes decoded in the charset an argument names, a constant directly and a value through the function that dispatches on its code.</summary>
  private IrExpr DecodedIn(IrExpr bytes, KExpression charset) {
    if (this.ConstantCharset(charset) is { } constant)
      return this.Decoded(bytes, constant);

    // The value first: it makes the class of the charsets, which the function's parameter is of.
    var value = this.CharsetValue(charset);
    return new IrCall(this.DecodeAny(), IrType.String, [bytes, value]);
  }

  /// <summary>Text encoded in the charset an argument names.</summary>
  private IrExpr EncodedIn(IrExpr text, KExpression charset) {
    if (this.ConstantCharset(charset) is { } constant)
      return this.Encoded(text, constant);

    var value = this.CharsetValue(charset);
    return new IrCall(this.EncodeAny(), IrType.Array(IrType.I8), [text, value]);
  }

  /// <summary>Bytes decoded into text: a function of the module per charset.</summary>
  private IrExpr Decoded(IrExpr bytes, Charset charset) => new IrCall(this.Decoder(charset), IrType.String, [bytes]);

  private string Decoder(Charset charset) => charset switch {
    Charset.Utf8 => this.DecodeUtf8(),
    Charset.Ascii or Charset.Latin1 => this.DecodeSingleByte(charset),
    _ => this.DecodeUtf16(charset)
  };

  /// <summary>Text encoded into bytes: a function of the module per charset.</summary>
  private IrExpr Encoded(IrExpr text, Charset charset) => new IrCall(this.Encoder(charset), IrType.Array(IrType.I8), [text]);

  private string Encoder(Charset charset) => charset is Charset.Utf8 or Charset.Ascii or Charset.Latin1 ? this.Encode(charset) : this.EncodeUtf16(charset);

  /// <summary>The statements of a function that calls the function of the charset a value's code names, with the value it was given.</summary>
  private static List<IrStmt> Dispatched(IrExpr code, System.Func<Charset, IrExpr> call) {
    var all = System.Enum.GetValues<Charset>();
    var statements = new List<IrStmt>();
    foreach (var charset in all[..^1])
      statements.Add(new IrIf(Binary(IrBinaryOp.Equal, code, Integer((int)charset)), new IrBlock([new IrReturn(call(charset))]), null));

    statements.Add(new IrReturn(call(all[^1])));
    return statements;
  }

  /// <summary>The function that decodes bytes in a charset value.</summary>
  private string DecodeAny() => this.Helper("decode charset", IrType.String, [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("charset", IrType.Object(this._charset!.Type!))], parameters
    => Dispatched(this.CharsetCode(Local(parameters[1])), charset => this.Decoded(Local(parameters[0]), charset)));

  /// <summary>The function that encodes text in a charset value.</summary>
  private string EncodeAny() => this.Helper("encode charset", IrType.Array(IrType.I8), [new IrLocal("text", IrType.String), new IrLocal("charset", IrType.Object(this._charset!.Type!))], parameters
    => Dispatched(this.CharsetCode(Local(parameters[1])), charset => this.Encoded(Local(parameters[0]), charset)));

  /// <summary>The canonical name of a charset value, as <c>name()</c>, <c>toString()</c> and <c>displayName()</c> give it.</summary>
  private IrExpr CharsetName(IrExpr charset) => new IrCall(this.Helper("charset name", IrType.String, [new IrLocal("charset", charset.Type)], parameters
    => Dispatched(this.CharsetCode(Local(parameters[0])), code => new IrStrConst(_charsetNames[(int)code]))), IrType.String, [charset]);

  /// <summary><c>name()</c>, <c>toString()</c> and <c>displayName()</c> of a charset value; <see langword="null"/> for any other member.</summary>
  private IrExpr? CharsetCall(IrExpr receiver, KMember member, KCall call)
    => member.Name is "name" or "toString" or "displayName" && call.Arguments.Count == 0 && call.Trailing is null ? this.CharsetName(receiver) : null;

  /// <summary>
  /// The bytes of <c>[offset, offset + length)</c> of an array, for <c>String(bytes, offset, length)</c>: a copy, after
  /// the JDK's check, which throws an index out of bounds with its message where the range leaves the array.
  /// </summary>
  private string BytesRange() => this.Helper("bytes range", IrType.Array(IrType.I8), [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
    var (bytes, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
    var range = new IrLocal("range", IrType.Array(IrType.I8));
    IrExpr Number(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [value]);
    var message = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("Range ["), Number(offset), new IrStrConst(", "), Number(offset), new IrStrConst(" + "), Number(length),
      new IrStrConst(") out of bounds for length "), Number(new IrArrayLength(bytes))]);
    var outside = Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, offset, Integer(0)), Binary(IrBinaryOp.Less, length, Integer(0))),
      Binary(IrBinaryOp.Greater, offset, Binary(IrBinaryOp.Subtract, new IrArrayLength(bytes), length)));
    return [
      new IrIf(outside, new IrBlock([new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException, message))]), null),
      new IrDeclare(range, new IrNewArray(IrType.Array(IrType.I8), length)),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [bytes, offset, Local(range), Integer(0), length])),
      new IrReturn(Local(range))
    ];
  });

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

  /// <summary>
  /// The function of UTF-16 decoding (#3374), as the JDK's decoder does it: <c>UTF_16</c> takes a byte order mark at the
  /// start, FE FF big-endian and FF FE little-endian, drops it and is big-endian without one; <c>UTF_16BE</c> and
  /// <c>UTF_16LE</c> keep a mark as U+FEFF. A byte left over at the end is one U+FFFD; a low surrogate alone one U+FFFD; a
  /// high surrogate before a unit that is no low one one U+FFFD for both units, and one the end cuts short one U+FFFD.
  /// </summary>
  private string DecodeUtf16(Charset charset) => this.Helper($"decode {charset}", IrType.String, [new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => {
    var bytes = Local(parameters[0]);
    var (count, units, at, read) = (new IrLocal("count", IrType.I32), new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("at", IrType.I32), new IrLocal("read", IrType.I32));
    var (little, unit, next) = (new IrLocal("little", IrType.Bool), new IrLocal("unit", IrType.I32), new IrLocal("next", IrType.I32));
    IrStmt Put(IrExpr value) => new IrBlock([new IrStore(Local(units), Local(at), CodeUnit(value)), Advance(at, Integer(1))]);
    IrExpr Byte(int offset) => Octet(bytes, Binary(IrBinaryOp.Add, Local(read), Integer(offset)));
    IrExpr UnitHere(int offset) => new IrConditional(Local(little), Binary(IrBinaryOp.Or, Byte(offset), Binary(IrBinaryOp.ShiftLeft, Byte(offset + 1), Integer(8))),
      Binary(IrBinaryOp.Or, Binary(IrBinaryOp.ShiftLeft, Byte(offset), Integer(8)), Byte(offset + 1)));
    IrExpr Short(int more) => Binary(IrBinaryOp.GreaterOrEqual, Binary(IrBinaryOp.Add, Local(read), Integer(more)), Local(count));
    List<IrStmt> mark = charset != Charset.Utf16 ? [] : [
      new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Local(count), Integer(2)), new IrBlock([
        new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Equal, Octet(bytes, Integer(0)), Integer(0xFE)), Binary(IrBinaryOp.Equal, Octet(bytes, Integer(1)), Integer(0xFF))),
          new IrBlock([new IrAssign(read, Integer(2))]),
          new IrBlock([new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Equal, Octet(bytes, Integer(0)), Integer(0xFF)), Binary(IrBinaryOp.Equal, Octet(bytes, Integer(1)), Integer(0xFE))),
            new IrBlock([new IrAssign(read, Integer(2)), new IrAssign(little, new IrConst(IrType.Bool, 1))]), null)]))
      ]), null)
    ];
    var step = new IrIf(Short(1), new IrBlock([Put(Integer(0xFFFD)), new IrAssign(read, Local(count))]), new IrBlock([
      new IrAssign(unit, UnitHere(0)),
      Advance(read, Integer(2)),
      new IrIf(Within(Local(unit), 0xD800, 0xDBFF), new IrBlock([
        new IrIf(Short(1), new IrBlock([Put(Integer(0xFFFD)), new IrAssign(read, Local(count))]), new IrBlock([
          new IrAssign(next, UnitHere(0)),
          Advance(read, Integer(2)),
          new IrIf(Within(Local(next), 0xDC00, 0xDFFF), new IrBlock([Put(Local(unit)), Put(Local(next))]), new IrBlock([Put(Integer(0xFFFD))]))
        ]))
      ]), new IrBlock([Put(new IrConditional(Within(Local(unit), 0xDC00, 0xDFFF), Integer(0xFFFD), Local(unit)))]))
    ]));
    return [
      new IrDeclare(count, new IrArrayLength(bytes)),
      new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Divide, Local(count), Integer(2)), Integer(1)))),
      new IrDeclare(at, Integer(0)),
      new IrDeclare(read, Integer(0)),
      new IrDeclare(little, new IrConst(IrType.Bool, charset == Charset.Utf16Le ? 1 : 0)),
      new IrDeclare(unit, Integer(0)),
      new IrDeclare(next, Integer(0)),
      .. mark,
      new IrWhile(Binary(IrBinaryOp.Less, Local(read), Local(count)), new IrBlock([step])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units), Integer(0), Local(at)]))
    ];
  });

  /// <summary>
  /// The function of UTF-16 encoding (#3374), as the JDK's encoder does it: <c>UTF_16</c> writes the mark FE FF before the
  /// first unit and then big-endian, nothing for the empty text; a surrogate pair is its two units, an unpaired surrogate
  /// U+FFFD.
  /// </summary>
  private string EncodeUtf16(Charset charset) => this.Helper($"encode {charset}", IrType.Array(IrType.I8), [new IrLocal("text", IrType.String)], parameters => {
    var text = Local(parameters[0]);
    var (count, bytes, at, index, unit) = (new IrLocal("count", IrType.I32), new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("at", IrType.I32),
      new IrLocal("index", IrType.I32), new IrLocal("unit", IrType.I32));
    var result = new IrLocal("result", IrType.Array(IrType.I8));
    IrStmt Put(IrExpr value) => new IrBlock([new IrStore(Local(bytes), Local(at), new IrConvert(IrType.I8, value)), Advance(at, Integer(1))]);
    IrStmt PutUnit(IrExpr value) {
      var high = Binary(IrBinaryOp.ShiftRightLogical, value, Integer(8));
      var low = Binary(IrBinaryOp.And, value, Integer(0xFF));
      return charset == Charset.Utf16Le ? new IrBlock([Put(low), Put(high)]) : new IrBlock([Put(high), Put(low)]);
    }
    IrExpr UnitAt(IrExpr position) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, position]));
    var after = Binary(IrBinaryOp.Add, Local(index), Integer(1));
    var paired = Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xD800, 0xDBFF), Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, after, Local(count)), Within(UnitAt(after), 0xDC00, 0xDFFF)));
    return [
      new IrDeclare(count, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text])),
      new IrDeclare(bytes, new IrNewArray(IrType.Array(IrType.I8), Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(count), Integer(2)), Integer(2)))),
      new IrDeclare(at, Integer(0)),
      new IrDeclare(unit, Integer(0)),
      new IrDeclare(index, Integer(0)),
      .. charset == Charset.Utf16 ? [new IrIf(Binary(IrBinaryOp.Greater, Local(count), Integer(0)), new IrBlock([Put(Integer(0xFE)), Put(Integer(0xFF))]), null)] : (IrStmt[])[],
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), Local(count)), new IrBlock([
        new IrAssign(unit, UnitAt(Local(index))),
        new IrIf(paired, new IrBlock([PutUnit(Local(unit)), PutUnit(UnitAt(after)), Advance(index, Integer(1))]),
          new IrBlock([PutUnit(new IrConditional(Within(Local(unit), 0xD800, 0xDFFF), Integer(0xFFFD), Local(unit)))])),
        Advance(index, Integer(1))
      ])),
      new IrDeclare(result, new IrNewArray(IrType.Array(IrType.I8), Local(at))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [Local(bytes), Integer(0), Local(result), Integer(0), Local(at)])),
      new IrReturn(Local(result))
    ];
  });

  #endregion

}
