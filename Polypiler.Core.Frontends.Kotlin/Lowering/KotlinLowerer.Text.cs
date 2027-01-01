using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The members of <c>String</c> that map case, compare ignoring case, trim given characters, read
/// numbers and split (#2692), as the Kotlin standard library defines them on the JVM: <c>lowercase</c>
/// and <c>uppercase</c> are <c>java.lang.String.toLowerCase(Locale.ROOT)</c> and
/// <c>toUpperCase(Locale.ROOT)</c>, Unicode's full case mapping with the final sigma rule;
/// <c>ignoreCase</c> compares code unit by code unit as <c>String.regionMatches</c> does, by the
/// simple upper and then the simple lower mapping; <c>toIntOrNull</c> and its siblings take the digits
/// <c>Character.digit</c> takes; <c>toFloatOrNull</c> and <c>toDoubleOrNull</c> read the decimal
/// texts of <c>java.lang.Double.valueOf</c>.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The case mapping of <c>lowercase</c> and <c>uppercase</c>: the IR's, built from Unicode's tables, with a prefix of the Kotlin frontend.</summary>
  private static readonly IrCaseMapping _casing = new("kotlin_case_");

  /// <summary>The functions of the case mapping the module calls, which <see cref="IrCaseMapping.Closure"/> completes.</summary>
  private readonly HashSet<string> _caseMappings = new(System.StringComparer.Ordinal);

  /// <summary>
  /// The first code unit of every run of ten decimal digits (the general category Nd) of the Basic
  /// Multilingual Plane, ascending, which <c>Character.digit</c> reads as the digits 0 to 9: from the
  /// Unicode Character Database as the runtime carries it.
  /// </summary>
  private static readonly long[] _digitZeros = [.. Enumerable.Range(0, 0x10000)
    .Where(code => CharUnicodeInfo.GetUnicodeCategory((char)code) == UnicodeCategory.DecimalDigitNumber && CharUnicodeInfo.GetDecimalDigitValue((char)code) == 0)
    .Select(code => (long)code)];

  /// <summary>The table of <see cref="_digitZeros"/> as a constant of the module, made when first read.</summary>
  private IrModuleConst? _digitTable;

  /// <summary>The functions of the case mapping the module calls and the tables they read, for the module.</summary>
  private (IReadOnlyList<IrFunction> Functions, IReadOnlyList<IrModuleConst> Tables) CaseMappingPart() {
    if (this._caseMappings.Count == 0)
      return ([], []);

    var functions = _casing.Closure(this._caseMappings);
    return (functions, _casing.Constants(functions.Select(function => function.Name).ToHashSet(System.StringComparer.Ordinal)));
  }

  private static IrExpr CodeAt(IrExpr text, IrExpr index) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, index]));

  private static IrExpr TextLength(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);

  private static IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);

  private static IrStmt Increment(IrLocal local) => new IrAssign(local, Binary(IrBinaryOp.Add, Local(local), Integer(1)));

  private static IrBlock Returning(IrExpr value) => new([new IrReturn(value)]);

  /// <summary>Whether an integer lies in a range, both ends included.</summary>
  private static IrExpr Within(IrExpr value, int low, int high)
    => Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, value, Integer(low)), Binary(IrBinaryOp.LessOrEqual, value, Integer(high)));

  #region Case

  /// <summary>
  /// The function of <c>lowercase</c> or <c>uppercase</c>: a text of ASCII alone mapped here, letter
  /// by letter; any other by the full case mapping of Unicode the IR builds.
  /// </summary>
  private string CaseMapped(bool lower) {
    var mapping = lower ? _casing.Lower : _casing.Upper;
    this._caseMappings.Add(mapping);
    return this.Helper($"string {(lower ? "lowercase" : "uppercase")}", IrType.String, [new IrLocal("text", IrType.String)], parameters => {
      var text = Local(parameters[0]);
      var (index, code) = (new IrLocal("index", IrType.I32), new IrLocal("code", IrType.I32));
      var units = new IrLocal("units", IrType.Array(IrType.U16));
      var (first, last) = lower ? ('A', 'Z') : ('a', 'z');
      return [
        new IrDeclare(index, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
          new IrIf(Binary(IrBinaryOp.GreaterOrEqual, CodeAt(text, Local(index)), Integer(0x80)), Returning(new IrCall(mapping, IrType.String, [text])), null),
          Increment(index)
        ])),
        new IrDeclare(units, new IrIntrinsic(IrIntrinsicOp.StrToCodeUnits, IrType.Array(IrType.U16), [text])),
        new IrAssign(index, Integer(0)),
        new IrDeclare(code, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
          new IrAssign(code, new IrConvert(IrType.I32, new IrArrayLoad(Local(units), Local(index)))),
          new IrIf(Within(Local(code), first, last), new IrBlock([
            new IrStore(Local(units), Local(index), new IrConvert(IrType.U16, lower ? Binary(IrBinaryOp.Add, Local(code), Integer(32)) : Binary(IrBinaryOp.Subtract, Local(code), Integer(32))))
          ]), null),
          Increment(index)
        ])),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units)]))
      ];
    });
  }

  /// <summary>
  /// The function of <c>Character.toUpperCase</c> or <c>toLowerCase</c> of a code unit, the simple
  /// mapping: the full mapping of the code unit where it is one code unit, the code unit itself where
  /// it is several - but U+0130, whose simple lower mapping is <c>i</c>.
  /// </summary>
  private string SimpleCase(bool lower) {
    var mapping = lower ? _casing.Lower : _casing.Upper;
    this._caseMappings.Add(mapping);
    return this.Helper($"char {(lower ? "lowercase" : "uppercase")}", IrType.I32, [new IrLocal("code", IrType.I32)], parameters => {
      var code = Local(parameters[0]);
      var mapped = new IrLocal("mapped", IrType.String);
      List<IrStmt> body = lower ? [new IrIf(Binary(IrBinaryOp.Equal, code, Integer(0x130)), Returning(Integer('i')), null)] : [];
      body.Add(new IrDeclare(mapped, new IrCall(mapping, IrType.String, [new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, code)])])));
      body.Add(new IrReturn(new IrConditional(Binary(IrBinaryOp.Equal, TextLength(Local(mapped)), Integer(1)), CodeAt(Local(mapped), Integer(0)), code)));
      return body;
    });
  }

  /// <summary>
  /// The function of <c>String.regionMatches(true, …)</c>: whether a range of one text equals a range
  /// of the other, code unit by code unit, ignoring case as Java does - two code units match where
  /// they are equal, where their simple upper mappings are, or where the simple lower mappings of
  /// those are; an ASCII pair is compared by its letters alone. A range outside either text matches
  /// nothing.
  /// </summary>
  private string RegionIgnoringCase() => this.Helper("string regionMatches ignoreCase", IrType.Bool,
    [new IrLocal("text", IrType.String), new IrLocal("start", IrType.I32), new IrLocal("other", IrType.String), new IrLocal("otherStart", IrType.I32), new IrLocal("length", IrType.I32)],
    parameters => {
      var (text, start, other, otherStart, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]), Local(parameters[4]));
      var (index, a, b, upperA, upperB) = (new IrLocal("index", IrType.I32), new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32), new IrLocal("upperA", IrType.I32), new IrLocal("upperB", IrType.I32));
      IrExpr Folded(IrExpr code) => new IrConditional(Within(code, 'A', 'Z'), Binary(IrBinaryOp.Add, code, Integer(32)), code);
      var (upper, lower) = (this.SimpleCase(false), this.SimpleCase(true));
      var outside = Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, start, Integer(0)), Binary(IrBinaryOp.Less, otherStart, Integer(0))),
        Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Greater, start, Binary(IrBinaryOp.Subtract, TextLength(text), length)),
          Binary(IrBinaryOp.Greater, otherStart, Binary(IrBinaryOp.Subtract, TextLength(other), length))));
      return [
        new IrIf(outside, Returning(new IrConst(IrType.Bool, 0)), null),
        new IrDeclare(index, Integer(0)),
        new IrDeclare(a, Integer(0)),
        new IrDeclare(b, Integer(0)),
        new IrDeclare(upperA, Integer(0)),
        new IrDeclare(upperB, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), length), new IrBlock([
          new IrAssign(a, CodeAt(text, Binary(IrBinaryOp.Add, start, Local(index)))),
          new IrAssign(b, CodeAt(other, Binary(IrBinaryOp.Add, otherStart, Local(index)))),
          Increment(index),
          new IrIf(Binary(IrBinaryOp.Equal, Local(a), Local(b)), new IrBlock([new IrContinue()]), null),
          new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Local(a), Integer(0x80)), Binary(IrBinaryOp.Less, Local(b), Integer(0x80))), new IrBlock([
            new IrIf(Binary(IrBinaryOp.Equal, Folded(Local(a)), Folded(Local(b))), new IrBlock([new IrContinue()]), null),
            new IrReturn(new IrConst(IrType.Bool, 0))
          ]), null),
          new IrAssign(upperA, new IrCall(upper, IrType.I32, [Local(a)])),
          new IrAssign(upperB, new IrCall(upper, IrType.I32, [Local(b)])),
          new IrIf(Binary(IrBinaryOp.Equal, Local(upperA), Local(upperB)), new IrBlock([new IrContinue()]), null),
          new IrIf(Binary(IrBinaryOp.NotEqual, new IrCall(lower, IrType.I32, [Local(upperA)]), new IrCall(lower, IrType.I32, [Local(upperB)])), Returning(new IrConst(IrType.Bool, 0)), null)
        ])),
        new IrReturn(new IrConst(IrType.Bool, 1))
      ];
    });

  /// <summary>
  /// The function of <c>contains(other, ignoreCase = true)</c>: whether a range of the text from some
  /// start matches the other text ignoring case, as <c>regionMatches</c> compares (#2922); the empty
  /// text is in every text.
  /// </summary>
  private string ContainsIgnoringCase() {
    var region = this.RegionIgnoringCase();
    return this.Helper("string contains ignoreCase", IrType.Bool, [new IrLocal("text", IrType.String), new IrLocal("other", IrType.String)], parameters => {
      var (text, other) = (Local(parameters[0]), Local(parameters[1]));
      var start = new IrLocal("start", IrType.I32);
      return [
        new IrDeclare(start, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.LessOrEqual, Local(start), Binary(IrBinaryOp.Subtract, TextLength(text), TextLength(other))), new IrBlock([
          new IrIf(new IrCall(region, IrType.Bool, [text, Local(start), other, Integer(0), TextLength(other)]), Returning(new IrConst(IrType.Bool, 1)), null),
          Increment(start)
        ])),
        new IrReturn(new IrConst(IrType.Bool, 0))
      ];
    });
  }

  /// <summary>
  /// <c>value in text</c> (#2922): an ordinal search of the text for a <c>String</c> or a <c>Char</c>, as
  /// Kotlin's <c>CharSequence.contains</c> searches; the empty string is in every text.
  /// </summary>
  private IrExpr StringContains(IrExpr text, IrExpr value, KNode at) {
    var element = this.Value(value);
    if (element.Type.IsString)
      return new IrIntrinsic(IrIntrinsicOp.StrContains, IrType.Bool, [text, element]);

    // A String contains a Char only: a u16 here is one, as no UShort is in a String.
    if (element.Type == IrType.U16)
      return Binary(IrBinaryOp.GreaterOrEqual, new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [text, element]), Integer(0));

    throw Refuse(KotlinFrontend.Memory, at, $"an in test of a {Spelled(element.Type)} in a String is outside the imported subset");
  }

  /// <summary>
  /// <c>equals</c>, <c>startsWith</c>, <c>endsWith</c> or <c>contains</c> with <c>ignoreCase</c>, named or in its
  /// place: where it is <see langword="false"/> as a constant the plain comparison, else the
  /// comparison ignoring case where it holds and the plain one where it does not.
  /// </summary>
  private IrExpr Compared(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    if (arguments[1] is KNamedArgument { Name: not "ignoreCase" } named)
      throw Refuse(KotlinFrontend.Memory, named, $"{name} of a string has no parameter '{named.Name}'");

    var flag = arguments[1] is KNamedArgument { Value: var value } ? value : arguments[1];
    var ignore = this.Coerce(this.Expression(flag, IrType.Bool), IrType.Bool, flag);
    var text = this.Once(receiver, "text");
    var other = this.Once(name == "contains" && this.ProbedType(arguments[0]) == IrType.U16
      ? new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [this.CharArgument(arguments[0], name)])
      : this.TextArgument(arguments[0], name), "other");
    IrExpr plain = new IrIntrinsic(name switch {
      "startsWith" => IrIntrinsicOp.StrStartsWith,
      "endsWith" => IrIntrinsicOp.StrEndsWith,
      "contains" => IrIntrinsicOp.StrContains,
      _ => IrIntrinsicOp.StrEquals
    }, IrType.Bool, [text, other]);
    if (ignore is IrConst { Value: 0 })
      return plain;

    var region = this.RegionIgnoringCase();
    IrExpr ignoring = name switch {
      "startsWith" => new IrCall(region, IrType.Bool, [text, Integer(0), other, Integer(0), TextLength(other)]),
      "endsWith" => new IrCall(region, IrType.Bool, [text, Binary(IrBinaryOp.Subtract, TextLength(text), TextLength(other)), other, Integer(0), TextLength(other)]),
      "contains" => new IrCall(this.ContainsIgnoringCase(), IrType.Bool, [text, other]),
      _ => Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Equal, TextLength(text), TextLength(other)), new IrCall(region, IrType.Bool, [text, Integer(0), other, Integer(0), TextLength(text)]))
    };
    return ignore is IrConst ? ignoring : new IrConditional(ignore, ignoring, plain);
  }

  #endregion

  #region Trimming and splitting

  /// <summary>The characters of a <c>vararg chars: Char</c> as one string, which a function of the module searches.</summary>
  private IrExpr CharSet(IReadOnlyList<KExpression> arguments, string name) {
    var units = arguments.Select(argument => (IrExpr)new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [this.CharArgument(argument, name)])).ToList();
    return units.Count == 1 ? units[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, units);
  }

  /// <summary>The function of <c>trim</c>, <c>trimStart</c> or <c>trimEnd</c> with characters: those of a set dropped at the start, the end or both.</summary>
  private string TrimmedOf(bool start, bool end) {
    var key = start && end ? "trim" : start ? "trimStart" : "trimEnd";
    return this.Helper($"string {key} chars", IrType.String, [new IrLocal("text", IrType.String), new IrLocal("chars", IrType.String)], parameters => {
      var (text, chars) = (Local(parameters[0]), Local(parameters[1]));
      var (first, last) = (new IrLocal("first", IrType.I32), new IrLocal("last", IrType.I32));
      IrExpr Listed(IrExpr index) => Binary(IrBinaryOp.GreaterOrEqual,
        new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [chars, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, index])]), Integer(0));
      var body = new List<IrStmt> { new IrDeclare(first, Integer(0)), new IrDeclare(last, TextLength(text)) };
      if (start)
        body.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Local(first), Local(last)), Listed(Local(first))), new IrBlock([Increment(first)])));
      if (end)
        body.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, Local(last), Local(first)), Listed(Binary(IrBinaryOp.Subtract, Local(last), Integer(1)))),
          new IrBlock([new IrAssign(last, Binary(IrBinaryOp.Subtract, Local(last), Integer(1)))])));
      body.Add(new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Local(first), Binary(IrBinaryOp.Subtract, Local(last), Local(first))])));
      return body;
    });
  }

  /// <summary>
  /// <c>split</c> of one delimiter, a <c>Char</c> or a <c>String</c>, or of several characters: the
  /// parts between the delimiters, empty ones kept, as a <c>List&lt;String&gt;</c>. An empty string
  /// delimiter stands before every character and at the end, as Kotlin splits it. A limit, several
  /// strings and <c>ignoreCase</c> are refused.
  /// </summary>
  private IrExpr Split(IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    if (arguments.Count == 0 || arguments.Any(argument => argument is KNamedArgument))
      throw Refuse(KotlinFrontend.Memory, call, "split with a limit, ignoreCase or no delimiter is outside the imported subset");

    var list = IrType.List(IrType.String);
    if (arguments.Count > 1)
      return new IrCall(this.SplitAny(), list, [receiver, this.CharSet(arguments, "split")]);

    var delimiter = this.Delimiter(arguments[0], "split");
    if (delimiter.Type.IsString && delimiter is not IrStrConst { Value.Length: > 0 })
      return new IrCall(this.SplitText(), list, [receiver, delimiter]);

    return new IrCollection(IrCollectionOp.ListFromArray, list, [new IrIntrinsic(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [receiver, delimiter, Integer(-1)])]);
  }

  /// <summary>The function of <c>split</c> of a string that may be empty: Kotlin's parts, an empty part at both ends where it is.</summary>
  private string SplitText() => this.Helper("string split text", IrType.List(IrType.String), [new IrLocal("text", IrType.String), new IrLocal("delimiter", IrType.String)], parameters => {
    var (text, delimiter) = (Local(parameters[0]), Local(parameters[1]));
    var parts = new IrLocal("parts", IrType.List(IrType.String));
    var empty = new IrStrConst("");
    return [
      new IrIf(Binary(IrBinaryOp.NotEqual, TextLength(delimiter), Integer(0)), Returning(new IrCollection(IrCollectionOp.ListFromArray, IrType.List(IrType.String),
        [new IrIntrinsic(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [text, delimiter, Integer(-1)])])), null),
      new IrDeclare(parts, new IrCollection(IrCollectionOp.ListFromArray, IrType.List(IrType.String), [new IrIntrinsic(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [text, empty, Integer(-1)])])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [Local(parts), Integer(0), empty])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parts), empty])),
      new IrReturn(Local(parts))
    ];
  });

  /// <summary>The function of <c>split</c> of several characters: a part ends at any of them.</summary>
  private string SplitAny() => this.Helper("string split chars", IrType.List(IrType.String), [new IrLocal("text", IrType.String), new IrLocal("chars", IrType.String)], parameters => {
    var (text, chars) = (Local(parameters[0]), Local(parameters[1]));
    var parts = new IrLocal("parts", IrType.List(IrType.String));
    var (index, from) = (new IrLocal("index", IrType.I32), new IrLocal("from", IrType.I32));
    IrExpr Part(IrExpr end) => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Local(from), Binary(IrBinaryOp.Subtract, end, Local(from))]);
    return [
      new IrDeclare(parts, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])),
      new IrDeclare(index, Integer(0)),
      new IrDeclare(from, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
        new IrIf(Binary(IrBinaryOp.GreaterOrEqual, new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [chars, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, Local(index)])]), Integer(0)), new IrBlock([
          new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parts), Part(Local(index))])),
          new IrAssign(from, Binary(IrBinaryOp.Add, Local(index), Integer(1)))
        ]), null),
        Increment(index)
      ])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parts), Part(TextLength(text))])),
      new IrReturn(Local(parts))
    ];
  });

  #endregion

  #region Numbers

  /// <summary>The function of <c>Character.digit</c>: the value of a code unit as a digit of a radix, -1 where it is none.</summary>
  private string Digit() {
    this._digitTable ??= this.DigitTable();
    var table = this._digitTable;
    return this.Helper("char digit", IrType.I32, [new IrLocal("code", IrType.I32), new IrLocal("radix", IrType.I32)], parameters => {
      var (code, radix) = (Local(parameters[0]), Local(parameters[1]));
      var (value, low, high, middle) = (new IrLocal("value", IrType.I32), new IrLocal("low", IrType.I32), new IrLocal("high", IrType.I32), new IrLocal("middle", IrType.I32));
      IrExpr Zero(IrExpr at) => new IrConvert(IrType.I32, new IrArrayLoad(new IrConstRef(table), at));
      return [
        new IrDeclare(value, Integer(-1)),
        new IrIf(Within(code, '0', '9'), new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Integer('0')))]), new IrBlock([
          new IrIf(Within(code, 'a', 'z'), new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Integer('a' - 10)))]), null),
          new IrIf(Within(code, 'A', 'Z'), new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Integer('A' - 10)))]), null),
          new IrIf(Within(code, 0xFF41, 0xFF5A), new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Integer(0xFF41 - 10)))]), null),
          new IrIf(Within(code, 0xFF21, 0xFF3A), new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Integer(0xFF21 - 10)))]), null),
          // The run of decimal digits a code unit is in: the last zero at or below it, by a binary search.
          new IrIf(Binary(IrBinaryOp.Less, Local(value), Integer(0)), new IrBlock([
            new IrDeclare(low, Integer(0)),
            new IrDeclare(high, Integer(_digitZeros.Length - 1)),
            new IrDeclare(middle, Integer(0)),
            new IrWhile(Binary(IrBinaryOp.Less, Local(low), Local(high)), new IrBlock([
              new IrAssign(middle, Binary(IrBinaryOp.Divide, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Add, Local(low), Local(high)), Integer(1)), Integer(2))),
              new IrIf(Binary(IrBinaryOp.LessOrEqual, Zero(Local(middle)), code), new IrBlock([new IrAssign(low, Local(middle))]),
                new IrBlock([new IrAssign(high, Binary(IrBinaryOp.Subtract, Local(middle), Integer(1)))]))
            ])),
            new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, code, Zero(Local(low))), Binary(IrBinaryOp.Less, code, Binary(IrBinaryOp.Add, Zero(Local(low)), Integer(10)))),
              new IrBlock([new IrAssign(value, Binary(IrBinaryOp.Subtract, code, Zero(Local(low))))]), null)
          ]), null)
        ])),
        new IrReturn(new IrConditional(Binary(IrBinaryOp.Less, Local(value), radix), Local(value), Integer(-1)))
      ];
    });
  }

  private IrModuleConst DigitTable() {
    var table = new IrModuleConst(this.TakeName("kotlin_digit_zeros"), IrType.Array(IrType.I32), _digitZeros);
    this._constants.Add(table);
    return table;
  }

  /// <summary>
  /// The function of <c>toIntOrNull(radix)</c> or <c>toLongOrNull(radix)</c>, Kotlin's own: an
  /// optional sign and at least one digit of the radix, the value accumulated negative so the
  /// smallest one fits; <see langword="null"/> for any other text and for a value outside the type.
  /// </summary>
  private string ParsedInteger(IrType type) => this.Helper($"string to {type} or null", IrType.Optional(type), [new IrLocal("text", IrType.String), new IrLocal("radix", IrType.I32)], parameters => {
    var (text, radix) = (Local(parameters[0]), Local(parameters[1]));
    var (start, negative, limit, result, digit, index, before) = (new IrLocal("start", IrType.I32), new IrLocal("negative", IrType.Bool), new IrLocal("limit", type),
      new IrLocal("result", type), new IrLocal("digit", IrType.I32), new IrLocal("index", IrType.I32), new IrLocal("limitBeforeMul", type));
    var (min, max) = type == IrType.I64 ? (long.MinValue, long.MaxValue) : (int.MinValue, int.MaxValue);
    IrExpr Constant(long value) => new IrConst(type, value);
    IrExpr Wide(IrExpr value) => new IrConvert(type, value);
    var none = Returning(new IrNone(IrType.Optional(type)));
    var first = CodeAt(text, Integer(0));
    var forMaxRadix = -max / 36;
    return [
      new IrIf(Binary(IrBinaryOp.Equal, TextLength(text), Integer(0)), none, null),
      new IrDeclare(start, Integer(0)),
      new IrDeclare(negative, new IrConst(IrType.Bool, 0)),
      new IrDeclare(limit, Constant(-max)),
      new IrIf(Binary(IrBinaryOp.Less, first, Integer('0')), new IrBlock([
        new IrIf(Binary(IrBinaryOp.Equal, TextLength(text), Integer(1)), none, null),
        new IrAssign(start, Integer(1)),
        new IrIf(Binary(IrBinaryOp.Equal, first, Integer('-')), new IrBlock([new IrAssign(negative, new IrConst(IrType.Bool, 1)), new IrAssign(limit, Constant(min))]),
          new IrBlock([new IrIf(Binary(IrBinaryOp.NotEqual, first, Integer('+')), none, null)]))
      ]), null),
      new IrDeclare(before, Constant(forMaxRadix)),
      new IrDeclare(result, Constant(0)),
      new IrDeclare(digit, Integer(0)),
      new IrDeclare(index, Local(start)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
        new IrAssign(digit, new IrCall(this.Digit(), IrType.I32, [CodeAt(text, Local(index)), radix])),
        new IrIf(Binary(IrBinaryOp.Less, Local(digit), Integer(0)), none, null),
        new IrIf(Binary(IrBinaryOp.Less, Local(result), Local(before)), new IrBlock([
          new IrIf(Binary(IrBinaryOp.Equal, Local(before), Constant(forMaxRadix)), new IrBlock([
            new IrAssign(before, Binary(IrBinaryOp.Divide, Local(limit), Wide(radix))),
            new IrIf(Binary(IrBinaryOp.Less, Local(result), Local(before)), none, null)
          ]), none)
        ]), null),
        new IrAssign(result, Binary(IrBinaryOp.Multiply, Local(result), Wide(radix))),
        new IrIf(Binary(IrBinaryOp.Less, Local(result), Binary(IrBinaryOp.Add, Local(limit), Wide(Local(digit)))), none, null),
        new IrAssign(result, Binary(IrBinaryOp.Subtract, Local(result), Wide(Local(digit)))),
        Increment(index)
      ])),
      new IrReturn(new IrSome(new IrConditional(Local(negative), Local(result), new IrUnary(IrUnaryOp.Negate, Local(result)))))
    ];
  });

  /// <summary>
  /// The function of <c>toDoubleOrNull</c> or <c>toFloatOrNull</c>: the text without the code units
  /// up to U+0020 at both ends, as <c>String.trim</c> drops them, read where it is <c>NaN</c> or
  /// <c>Infinity</c> after an optional sign, or a decimal number - digits with an optional point and
  /// exponent and one of the suffixes <c>f</c>, <c>F</c>, <c>d</c>, <c>D</c> - correctly rounded;
  /// <see langword="null"/> for any other text.
  /// </summary>
  private string ParsedFloat(IrType type) => this.Helper($"string to {type} or null", IrType.Optional(type), [new IrLocal("text", IrType.String)], parameters => {
    var (text, index, digits, end) = (new IrLocal("trimmed", IrType.String), new IrLocal("index", IrType.I32), new IrLocal("digits", IrType.I32), new IrLocal("end", IrType.I32));
    var rest = new IrLocal("rest", IrType.String);
    var none = Returning(new IrNone(IrType.Optional(type)));
    IrExpr At(IrExpr at) => CodeAt(Local(text), at);
    IrExpr Here() => At(Local(index));
    IrExpr More() => Binary(IrBinaryOp.Less, Local(index), TextLength(Local(text)));
    IrExpr Is(char unit) => Binary(IrBinaryOp.LogicalAnd, More(), Binary(IrBinaryOp.Equal, Here(), Integer(unit)));
    IrExpr IsDigit() => Binary(IrBinaryOp.LogicalAnd, More(), Within(Here(), '0', '9'));
    IrStmt SkipDigits() => new IrWhile(IsDigit(), new IrBlock([Increment(index), Increment(digits)]));
    IrExpr Special(double value) => new IrSome(type == IrType.F32 ? new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, value)) : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value)));
    IrExpr Negative() => Binary(IrBinaryOp.Equal, At(Integer(0)), Integer('-'));
    return [
      new IrDeclare(text, new IrCall(this.JavaTrimmed(), IrType.String, [Local(parameters[0])])),
      new IrIf(Binary(IrBinaryOp.Equal, TextLength(Local(text)), Integer(0)), none, null),
      new IrDeclare(index, Integer(0)),
      new IrIf(Binary(IrBinaryOp.LogicalOr, Is('+'), Is('-')), new IrBlock([Increment(index)]), null),
      new IrDeclare(rest, new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Local(index)])),
      // Java's NaN, whose bits are those of the canonical quiet NaN with the sign clear.
      new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [Local(rest), new IrStrConst("NaN")]),
        Returning(new IrSome(new IrConst(type, type == IrType.F32 ? JavaFloatNaN : JavaDoubleNaN))), null),
      new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [Local(rest), new IrStrConst("Infinity")]),
        Returning(new IrConditional(Negative(), Special(double.NegativeInfinity), Special(double.PositiveInfinity))), null),
      new IrDeclare(digits, Integer(0)),
      SkipDigits(),
      new IrIf(Is('.'), new IrBlock([Increment(index), SkipDigits()]), null),
      new IrIf(Binary(IrBinaryOp.Equal, Local(digits), Integer(0)), none, null),
      new IrIf(Binary(IrBinaryOp.LogicalOr, Is('e'), Is('E')), new IrBlock([
        Increment(index),
        new IrIf(Binary(IrBinaryOp.LogicalOr, Is('+'), Is('-')), new IrBlock([Increment(index)]), null),
        new IrAssign(digits, Integer(0)),
        SkipDigits(),
        new IrIf(Binary(IrBinaryOp.Equal, Local(digits), Integer(0)), none, null)
      ]), null),
      new IrDeclare(end, Local(index)),
      new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.LogicalOr, Is('f'), Is('F')), Binary(IrBinaryOp.LogicalOr, Is('d'), Is('D'))), new IrBlock([Increment(index)]), null),
      new IrIf(More(), none, null),
      new IrReturn(new IrSome(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, type, [new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Integer(0), Local(end)])])))
    ];
  });

  /// <summary>The function of <c>java.lang.String.trim</c>: the code units up to U+0020 dropped at both ends.</summary>
  private string JavaTrimmed() => this.Helper("string java trim", IrType.String, [new IrLocal("text", IrType.String)], parameters => {
    var given = Local(parameters[0]);
    var (first, last) = (new IrLocal("first", IrType.I32), new IrLocal("last", IrType.I32));
    return [
      new IrDeclare(first, Integer(0)),
      new IrDeclare(last, TextLength(given)),
      new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Local(first), Local(last)), Binary(IrBinaryOp.LessOrEqual, CodeAt(given, Local(first)), Integer(' '))), new IrBlock([Increment(first)])),
      new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, Local(last), Local(first)), Binary(IrBinaryOp.LessOrEqual, CodeAt(given, Binary(IrBinaryOp.Subtract, Local(last), Integer(1))), Integer(' '))),
        new IrBlock([new IrAssign(last, Binary(IrBinaryOp.Subtract, Local(last), Integer(1)))])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [given, Local(first), Binary(IrBinaryOp.Subtract, Local(last), Local(first))]))
    ];
  });

  /// <summary>
  /// A number of a string: <c>toIntOrNull</c>, <c>toLongOrNull</c>, <c>toFloatOrNull</c>,
  /// <c>toDoubleOrNull</c>, and <c>toInt</c>, <c>toLong</c>, <c>toFloat</c>, <c>toDouble</c>, which
  /// throw <c>NumberFormatException</c> with Java's message where the other gives
  /// <see langword="null"/>; a radix outside 2 to 36 throws <c>IllegalArgumentException</c>.
  /// </summary>
  private IrExpr? StringNumber(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments) {
    if (!name.StartsWith("to", System.StringComparison.Ordinal))
      return null;

    var orNull = name.EndsWith("OrNull", System.StringComparison.Ordinal);
    var type = (orNull ? name[2..^6] : name[2..]) switch { "Int" => IrType.I32, "Long" => IrType.I64, "Float" => IrType.F32, "Double" => IrType.F64, _ => null };
    if (type is null || arguments.Count > (type.IsFloat ? 0 : 1))
      return null;

    var text = this.Once(receiver, "text");
    IrExpr parsed;
    IrExpr? radix = null;
    if (type.IsFloat) {
      parsed = new IrCall(this.ParsedFloat(type), IrType.Optional(type), [text]);
    } else {
      radix = arguments.Count == 0 ? Integer(10) : this.Once(this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]), "radix");
      parsed = new IrCall(this.ParsedInteger(type), IrType.Optional(type), [text, radix]);
      if (radix is not IrConst { Value: >= 2 and <= 36 })
        parsed = new IrConditional(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, radix, Integer(2)), Binary(IrBinaryOp.Greater, radix, Integer(36))),
          new IrThrowExpression(parsed.Type, this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("radix "), Concat(Decimal(radix), new IrStrConst(" was not in valid range 2..36"))))),
          parsed);
    }

    if (orNull)
      return parsed;

    var value = this.Once(parsed, "parsed");
    IrExpr message;
    if (type.IsFloat) {
      // Java tests the trimmed text for emptiness, and quotes the text as it was given.
      var trimmed = new IrCall(this.JavaTrimmed(), IrType.String, [text]);
      message = new IrConditional(Binary(IrBinaryOp.Equal, TextLength(trimmed), Integer(0)), new IrStrConst("empty String"), Concat(new IrStrConst("For input string: \""), Concat(text, new IrStrConst("\""))));
    } else {
      IrExpr quoted = Concat(new IrStrConst("For input string: \""), Concat(text, new IrStrConst("\"")));
      message = radix is IrConst { Value: 10 } ? quoted
        : new IrConditional(Binary(IrBinaryOp.Equal, radix!, Integer(10)), quoted, Concat(quoted, Concat(new IrStrConst(" under radix "), Decimal(radix!))));
    }

    return new IrConditional(new IrIsNone(value), new IrThrowExpression(type, this.NewException(IrExceptionClass.FormatException, message)), new IrUnwrap(value) { IsTested = true });
  }

  /// <summary>
  /// The function of <c>toString(radix)</c> of a signed integer, Java's <c>Long.toString(value, radix)</c> (#2920):
  /// the digits 0-9 and a-z, a minus sign before a negative value; a radix outside 2..36 throws
  /// <c>IllegalArgumentException</c> with Kotlin's <c>checkRadix</c> message. The digits are taken from the
  /// negative remainders, so that the smallest value needs no negation.
  /// </summary>
  private string RadixText() => this.Helper("integer toString radix", IrType.String, [new IrLocal("value", IrType.I64), new IrLocal("radix", IrType.I32)], parameters => {
    var (value, radix) = (parameters[0], Local(parameters[1]));
    var (digits, at, rest, digit) = (new IrLocal("digits", IrType.Array(IrType.U16)), new IrLocal("at", IrType.I32), new IrLocal("rest", IrType.I64), new IrLocal("digit", IrType.I32));
    var wide = new IrConvert(IrType.I64, radix);
    var negative = Binary(IrBinaryOp.Less, Local(value), new IrConst(IrType.I64, 0));
    IrStmt Put(IrExpr unit) => new IrBlock([
      new IrAssign(at, Binary(IrBinaryOp.Subtract, Local(at), Integer(1))),
      new IrStore(Local(digits), Local(at), new IrConvert(IrType.U16, unit))
    ]);
    return [
      new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, radix, Integer(2)), Binary(IrBinaryOp.Greater, radix, Integer(36))), new IrBlock([
        new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(Concat(new IrStrConst("radix "), Decimal(radix)), new IrStrConst(" was not in valid range 2..36"))))
      ]), null),
      new IrIf(Binary(IrBinaryOp.Equal, Local(value), new IrConst(IrType.I64, 0)), new IrBlock([new IrReturn(new IrStrConst("0"))]), null),
      new IrDeclare(digits, new IrNewArray(IrType.Array(IrType.U16), Integer(65))),
      new IrDeclare(at, Integer(65)),
      new IrDeclare(rest, new IrConditional(negative, Local(value), new IrUnary(IrUnaryOp.Negate, Local(value)))),
      new IrDeclare(digit, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.NotEqual, Local(rest), new IrConst(IrType.I64, 0)), new IrBlock([
        new IrAssign(digit, new IrUnary(IrUnaryOp.Negate, new IrConvert(IrType.I32, Binary(IrBinaryOp.Remainder, Local(rest), wide)))),
        Put(new IrConditional(Binary(IrBinaryOp.Less, Local(digit), Integer(10)), Binary(IrBinaryOp.Add, Integer('0'), Local(digit)), Binary(IrBinaryOp.Add, Integer('a' - 10), Local(digit)))),
        new IrAssign(rest, Binary(IrBinaryOp.Divide, Local(rest), wide))
      ])),
      new IrIf(negative, new IrBlock([Put(Integer('-'))]), null),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(digits), Local(at), Binary(IrBinaryOp.Subtract, Integer(65), Local(at))]))
    ];
  });

  #endregion

  /// <summary>
  /// <c>ifEmpty { … }</c> or <c>ifBlank { … }</c>: the string itself, or what the lambda gives where it
  /// is empty or blank - the lambda run only then. A lambda of <c>null</c> makes the result a
  /// <c>String?</c>.
  /// </summary>
  private IrExpr IfEmpty(string name, IrExpr receiver, KLambda lambda) {
    var text = this.Once(receiver, "text");
    var produced = IsNullLambda(lambda) ? IrType.Optional(IrType.String) : this.InferResult(lambda, [], name);
    var type = produced.IsString ? IrType.String : produced.IsOptional && produced.Underlying is { IsString: true } ? IrType.Optional(IrType.String)
      : throw Refuse(KotlinFrontend.Memory, lambda, $"{name} with a lambda of a {produced} is outside the imported subset");
    var result = this.NewLocal("text", type);
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var value = this.Inline(lambda, name, [], produced, statements)!;
    var empty = Binary(IrBinaryOp.Equal, TextLength(name == "ifBlank" ? new IrCall(this.Trimmed(true, true), IrType.String, [text]) : text), Integer(0));
    statements.InsertRange(0, this._pending);
    this._pending.Clear();
    this._pending.AddRange(saved);
    IrExpr kept = type.IsOptional ? new IrSome(text) : text;
    IrExpr given = type == value.Type ? Local(value) : new IrSome(Local(value));
    statements.Add(new IrAssign(result, given));
    this._pending.Add(new IrDeclare(result, kept));
    this._pending.Add(new IrIf(empty, new IrBlock(statements), null));
    return Local(result);
  }

  /// <summary>Whether a lambda's body is the literal <c>null</c> alone.</summary>
  private static bool IsNullLambda(KLambda lambda) => lambda.Body is [KExpressionStatement { Expression: KNull }];

  #region Code units

  /// <summary>
  /// <c>String(chars)</c> and <c>String(chars, offset, length)</c> of a <c>CharArray</c>: the string of its
  /// code units, of all of them or of a range (#2703); a range outside the array traps as <c>substring</c>
  /// does. <c>String(bytes)</c> and <c>String(bytes, charset)</c> decode all of a <c>ByteArray</c>, in UTF-8 where no charset is named (#2920),
  /// <c>String(bytes, offset, length)</c> and <c>String(bytes, offset, length, charset)</c> a range of it (#3374).
  /// </summary>
  private IrExpr StringOfCodeUnits(IReadOnlyList<KExpression> arguments, KCall call) {
    var units = this.Value(this.Expression(arguments[0], IrType.Array(IrType.U16)));
    if (units.Type == IrType.Array(IrType.I8)) {
      // String(bytes, offset, length) and String(bytes, offset, length, charset) decode a range (#3374).
      var bytes = arguments.Count >= 3
        ? new IrCall(this.BytesRange(), IrType.Array(IrType.I8), [units, this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1]),
          this.Coerce(this.Expression(arguments[2], IrType.I32), IrType.I32, arguments[2])])
        : units;
      return arguments.Count is 2 or 4 ? this.DecodedIn(bytes, arguments[^1]) : this.Decoded(bytes, Charset.Utf8);
    }

    if (units.Type != IrType.Array(IrType.U16) || arguments.Count is 2 or 4)
      throw Refuse(KotlinFrontend.Function, call, $"String of a {Spelled(units.Type)} is outside the imported subset: a CharArray, or a ByteArray with a charset, is in it");

    if (arguments.Count == 1)
      return new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [units]);

    IrExpr Int(int index) => this.Coerce(this.Expression(arguments[index], IrType.I32), IrType.I32, arguments[index]);
    return new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [units, Int(1), Int(2)]);
  }

  /// <summary>
  /// The function of <c>Character.toChars(codePoint)</c>: one code unit below U+10000, the surrogate pair
  /// from there to U+10FFFF; any other value throws <c>IllegalArgumentException</c> naming its 32 bits in
  /// hexadecimal capitals, as Java's message does (#2703).
  /// </summary>
  private string CodeUnitsOfCodePoint() => this.Helper("char toChars", IrType.Array(IrType.U16), [new IrLocal("code", IrType.I32)], parameters => {
    var code = Local(parameters[0]);
    var (units, bits, digits) = (new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("bits", IrType.I32), new IrLocal("digits", IrType.String));
    IrStmt Digit() => new IrAssign(digits, Concat(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String,
      [new IrStrConst("0123456789ABCDEF"), Binary(IrBinaryOp.And, Local(bits), Integer(15)), Integer(1)]), Local(digits)));
    IrStmt Shift() => new IrAssign(bits, Binary(IrBinaryOp.ShiftRightLogical, Local(bits), Integer(4)));
    var supplementary = Binary(IrBinaryOp.Subtract, code, Integer(0x10000));
    return [
      new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, code, Integer(0)), Binary(IrBinaryOp.Greater, code, Integer(0x10FFFF))), new IrBlock([
        new IrDeclare(bits, code),
        new IrDeclare(digits, new IrStrConst("")),
        Digit(),
        Shift(),
        new IrWhile(Binary(IrBinaryOp.NotEqual, Local(bits), Integer(0)), new IrBlock([Digit(), Shift()])),
        new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("Not a valid Unicode code point: 0x"), Local(digits))))
      ]), null),
      new IrIf(Binary(IrBinaryOp.Less, code, Integer(0x10000)), new IrBlock([
        new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), Integer(1))),
        new IrStore(Local(units), Integer(0), new IrConvert(IrType.U16, code)),
        new IrReturn(Local(units))
      ]), null),
      new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), Integer(2))),
      new IrStore(Local(units), Integer(0), new IrConvert(IrType.U16, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.ShiftRight, supplementary, Integer(10)), Integer(0xD800)))),
      new IrStore(Local(units), Integer(1), new IrConvert(IrType.U16, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.And, supplementary, Integer(0x3FF)), Integer(0xDC00)))),
      new IrReturn(Local(units))
    ];
  });

  #endregion

}
