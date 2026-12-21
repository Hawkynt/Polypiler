using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Polypiler.Core.IR;

/// <summary>
/// Unicode's default full case mapping as functions of a module (Unicode §3.13): each code point
/// replaced by its full lower or upper mapping, which may be several code points, and a capital sigma
/// lowered to the final form where a cased letter comes before it and none after it, case-ignorable
/// code points skipped either way (the Final_Sigma condition); and the case folding. The mappings come
/// from the Unicode Character Database 16.0.0 (UnicodeData.txt, the unconditional lines of
/// SpecialCasing.txt, CaseFolding.txt and the properties Cased and Case_Ignorable), written by
/// <c>Polypiler.Core.Frontends.Python/Syntax/Unicode/generate.py</c>. CPython's <c>str.lower</c>,
/// <c>upper</c> and <c>casefold</c> and ECMA-262's <c>toLowerCase</c> and <c>toUpperCase</c>
/// (§22.1.3.28, §22.1.3.30) are all defined this way; a target's own case mapping is never used, because
/// its Unicode version and its special casings differ.
/// </summary>
/// <remarks>
/// Each frontend names the functions and tables with a prefix of its own. The functions are built
/// once per prefix; a module takes those it calls, as <see cref="Closure"/> gives them, and the
/// tables they read, as <see cref="Constants"/> gives them.
/// </remarks>
public sealed class IrCaseMapping {

  private const int CapitalSigma = 0x3A3;

  private static readonly Lazy<Tables> _tables = new(Load);

  private static readonly IrType _i32 = IrType.I32;
  private static readonly IrType _str = IrType.String;
  private static readonly IrType _bool = IrType.Bool;

  private readonly string _prefix;
  private readonly Lazy<IReadOnlyList<IrFunction>> _functions;
  private readonly Lazy<(string Helper, IrModuleConst[] Tables)[]> _reads;

  /// <summary>Case mapping whose functions and tables are named with a prefix.</summary>
  /// <param name="prefix">What every name starts with, the frontend's own prefix of helpers.</param>
  public IrCaseMapping(string prefix) {
    ArgumentException.ThrowIfNullOrEmpty(prefix);
    this._prefix = prefix;
    this.LowerKeys = Keys(prefix + "LowerKeys", LowerMappings);
    this.LowerValues = Values(prefix + "LowerValues", LowerMappings);
    this.UpperKeys = Keys(prefix + "UpperKeys", UpperMappings);
    this.UpperValues = Values(prefix + "UpperValues", UpperMappings);
    this.FoldKeys = Keys(prefix + "FoldKeys", FoldMappings);
    this.FoldValues = Values(prefix + "FoldValues", FoldMappings);
    this.CasedRanges = Ranges(prefix + "CasedRanges", CasedPoints);
    this.CaseIgnorableRanges = Ranges(prefix + "CaseIgnorableRanges", CaseIgnorablePoints);
    this._functions = new(this.Build);
    this._reads = new(() => [
      (this.LowerIndex, [this.LowerKeys, this.LowerValues]), (this.UpperIndex, [this.UpperKeys, this.UpperValues]), (this.FoldIndex, [this.FoldKeys, this.FoldValues]),
      (this.Cased, [this.CasedRanges]), (this.CaseIgnorable, [this.CaseIgnorableRanges])
    ]);
  }

  /// <summary><c>str → str</c>: the full lower mapping of a string, with the final sigma rule.</summary>
  public string Lower => this._prefix + "StrLower";

  /// <summary><c>str → str</c>: the full upper mapping of a string.</summary>
  public string Upper => this._prefix + "StrUpper";

  /// <summary><c>str → str</c>: the case folding of a string.</summary>
  public string Fold => this._prefix + "StrCasefold";

  private string LowerIndex => this._prefix + "LowerIndex";
  private string UpperIndex => this._prefix + "UpperIndex";
  private string FoldIndex => this._prefix + "FoldIndex";
  private string Cased => this._prefix + "Cased";
  private string CaseIgnorable => this._prefix + "CaseIgnorable";
  private string CasedAfter => this._prefix + "CasedAfter";
  private string CodePointAt => this._prefix + "CodePointAt";

  /// <summary>The code points the lower mapping changes, ascending.</summary>
  public IrModuleConst LowerKeys { get; }

  /// <summary>What each of <see cref="LowerKeys"/> lowers to, in their order.</summary>
  public IrModuleConst LowerValues { get; }

  /// <summary>The code points the upper mapping changes, ascending.</summary>
  public IrModuleConst UpperKeys { get; }

  /// <summary>What each of <see cref="UpperKeys"/> uppers to, in their order.</summary>
  public IrModuleConst UpperValues { get; }

  /// <summary>The code points the case folding changes, ascending.</summary>
  public IrModuleConst FoldKeys { get; }

  /// <summary>What each of <see cref="FoldKeys"/> folds to, in their order.</summary>
  public IrModuleConst FoldValues { get; }

  /// <summary>The code points of the property Cased: the low and the high end of each range, the ranges ascending.</summary>
  public IrModuleConst CasedRanges { get; }

  /// <summary>The code points of the property Case_Ignorable, as <see cref="CasedRanges"/> holds Cased.</summary>
  public IrModuleConst CaseIgnorableRanges { get; }

  /// <summary>Every function of the case mapping: the three mappings and what they call.</summary>
  public IReadOnlyList<IrFunction> Functions => this._functions.Value;

  /// <summary>The functions some called functions need: those named, and what they call in turn, in the order of <see cref="Functions"/>.</summary>
  /// <param name="names">The names of the functions called, of which those not of the case mapping are left out.</param>
  /// <returns>The functions.</returns>
  public IReadOnlyList<IrFunction> Closure(IEnumerable<string> names) {
    ArgumentNullException.ThrowIfNull(names);
    var byName = this.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var wanted = new HashSet<string>(StringComparer.Ordinal);
    var pending = new Stack<string>(names.Where(byName.ContainsKey));
    while (pending.TryPop(out var name))
      if (wanted.Add(name))
        foreach (var called in Calls(byName[name].Body).Where(byName.ContainsKey))
          pending.Push(called);
    return [.. this.Functions.Where(function => wanted.Contains(function.Name))];
  }

  /// <summary>The tables some functions of the case mapping read.</summary>
  /// <param name="names">The names of the functions a module holds.</param>
  /// <returns>The tables, in a fixed order.</returns>
  public IReadOnlyList<IrModuleConst> Constants(ISet<string> names) {
    ArgumentNullException.ThrowIfNull(names);
    return [.. this._reads.Value.Where(entry => names.Contains(entry.Helper)).SelectMany(entry => entry.Tables)];
  }

  #region The tables

  private sealed class Tables {
    public readonly List<(int Point, string Mapping)> Lower = [];
    public readonly List<(int Point, string Mapping)> Upper = [];
    public readonly List<(int Point, string Mapping)> Fold = [];
    public readonly List<(int Low, int High)> Cased = [];
    public readonly List<(int Low, int High)> Ignorable = [];
  }

  /// <summary>The full lower mappings of the code points the lower mapping changes, ascending.</summary>
  public static IReadOnlyList<(int Point, string Mapping)> LowerMappings => _tables.Value.Lower;

  /// <summary>The full upper mappings of the code points the upper mapping changes, ascending.</summary>
  public static IReadOnlyList<(int Point, string Mapping)> UpperMappings => _tables.Value.Upper;

  /// <summary>The case foldings of the code points the case folding changes, ascending.</summary>
  public static IReadOnlyList<(int Point, string Mapping)> FoldMappings => _tables.Value.Fold;

  /// <summary>The ranges of the property Cased, ascending.</summary>
  public static IReadOnlyList<(int Low, int High)> CasedPoints => _tables.Value.Cased;

  /// <summary>The ranges of the property Case_Ignorable, ascending.</summary>
  public static IReadOnlyList<(int Low, int High)> CaseIgnorablePoints => _tables.Value.Ignorable;

  private static int Hex(string text) => int.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static Tables Load() {
    var tables = new Tables();
    using var stream = typeof(IrCaseMapping).Assembly.GetManifestResourceStream("Polypiler.Core.IR.String.Unicode.casing.txt.gz")!;
    using var unzipped = new GZipStream(stream, CompressionMode.Decompress);
    using var reader = new StreamReader(unzipped, Encoding.UTF8);
    while (reader.ReadLine() is { } line) {
      var parts = line.Split(' ');
      if (parts[0] is "A" or "I") {
        (parts[0] == "A" ? tables.Cased : tables.Ignorable).Add((Hex(parts[1]), Hex(parts[2])));
        continue;
      }

      var mapping = string.Concat(parts[2].Split(',').Select(point => char.ConvertFromUtf32(Hex(point))));
      (parts[0] switch { "L" => tables.Lower, "U" => tables.Upper, _ => tables.Fold }).Add((Hex(parts[1]), mapping));
    }

    return tables;
  }

  private static IrModuleConst Keys(string name, IReadOnlyList<(int Point, string Mapping)> mappings)
    => new(name, IrType.Array(IrType.I32), [.. mappings.Select(mapping => (long)mapping.Point)]);

  private static IrModuleConst Values(string name, IReadOnlyList<(int Point, string Mapping)> mappings)
    => IrModuleConst.OfStrings(name, IrType.Array(IrType.String), [.. mappings.Select(mapping => mapping.Mapping)]);

  private static IrModuleConst Ranges(string name, IReadOnlyList<(int Low, int High)> ranges)
    => new(name, IrType.Array(IrType.I32), [.. ranges.SelectMany(range => new long[] { range.Low, range.High })]);

  #endregion

  #region The functions

  private IReadOnlyList<IrFunction> Build() => [
    BuildIndex(this.LowerIndex, this.LowerKeys), BuildIndex(this.UpperIndex, this.UpperKeys), BuildIndex(this.FoldIndex, this.FoldKeys),
    BuildInRanges(this.Cased, this.CasedRanges), BuildInRanges(this.CaseIgnorable, this.CaseIgnorableRanges), this.BuildCodePointAt(), this.BuildCasedAfter(),
    this.BuildCaseMap(this.Lower, this.LowerIndex, this.LowerValues, true), this.BuildCaseMap(this.Upper, this.UpperIndex, this.UpperValues, false),
    this.BuildCaseMap(this.Fold, this.FoldIndex, this.FoldValues, false)
  ];

  /// <summary><c>i32 → i32</c>: where a code point stands among the keys of a table, a binary search; -1 where it is not one.</summary>
  private static IrFunction BuildIndex(string name, IrModuleConst keys) {
    var c = Local("c", _i32);
    var (low, high, middle) = (Local("low", _i32), Local("high", _i32), Local("middle", _i32));
    IrExpr Key() => new IrArrayLoad(new IrConstRef(keys), Ref(middle));
    return Function(name, _i32, [c],
      Declare(low, Int32(0)),
      Declare(high, new IrArrayLength(new IrConstRef(keys))),
      While(Less(Ref(low), Ref(high)),
        Declare(middle, Binary(IrBinaryOp.Divide, Plus(Ref(low), Ref(high)), Int32(2))),
        IfElse(Less(Ref(c), Key()), [Assign(high, Ref(middle))], [
          IfElse(Less(Key(), Ref(c)), [Assign(low, Plus(Ref(middle), Int32(1)))], [Return(Ref(middle))])
        ])),
      Return(Int32(-1)));
  }

  /// <summary><c>i32 → bool</c>: whether a code point lies in one of the ranges of a table, a binary search.</summary>
  private static IrFunction BuildInRanges(string name, IrModuleConst ranges) {
    var c = Local("c", _i32);
    var (low, high, middle) = (Local("low", _i32), Local("high", _i32), Local("middle", _i32));
    IrExpr Bound(int end) => new IrArrayLoad(new IrConstRef(ranges), Plus(Binary(IrBinaryOp.Multiply, Ref(middle), Int32(2)), Int32(end)));
    return Function(name, _bool, [c],
      Declare(low, Int32(0)),
      Declare(high, Binary(IrBinaryOp.Divide, new IrArrayLength(new IrConstRef(ranges)), Int32(2))),
      While(Less(Ref(low), Ref(high)),
        Declare(middle, Binary(IrBinaryOp.Divide, Plus(Ref(low), Ref(high)), Int32(2))),
        IfElse(Less(Ref(c), Bound(0)), [Assign(high, Ref(middle))], [
          IfElse(Less(Bound(1), Ref(c)), [Assign(low, Plus(Ref(middle), Int32(1)))], [Return(Bool(true))])
        ])),
      Return(Bool(false)));
  }

  /// <summary>
  /// <c>(str, i32) → i32</c>: the code point at a position, a high surrogate and the low one after it
  /// joined, a lone surrogate the code unit itself (ECMA-262 §11.1.4, CodePointAt). It reads code units
  /// only, which every backend writes.
  /// </summary>
  private IrFunction BuildCodePointAt() {
    var (s, i, c, low) = (Local("s", _str), Local("i", _i32), Local("c", _i32), Local("low", _i32));
    IrExpr Unit(IrExpr at) => new IrConvert(_i32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(s), at));
    IrExpr Within(IrLocal unit, int first, int last) => Binary(IrBinaryOp.LogicalAnd, Less(Int32(first - 1), Ref(unit)), Less(Ref(unit), Int32(last + 1)));
    return Function(this.CodePointAt, _i32, [s, i],
      Declare(c, Unit(Ref(i))),
      new IrIf(Binary(IrBinaryOp.LogicalAnd, Within(c, 0xD800, 0xDBFF), Less(Plus(Ref(i), Int32(1)), Length(Ref(s)))), new IrBlock([
        Declare(low, Unit(Plus(Ref(i), Int32(1)))),
        new IrIf(Within(low, 0xDC00, 0xDFFF), new IrBlock([
          Return(Plus(Plus(Binary(IrBinaryOp.Multiply, Binary(IrBinaryOp.Subtract, Ref(c), Int32(0xD800)), Int32(0x400)), Binary(IrBinaryOp.Subtract, Ref(low), Int32(0xDC00))), Int32(0x10000)))
        ]), null)
      ]), null),
      Return(Ref(c)));
  }

  /// <summary><c>(str, i32) → bool</c>: whether the first code point from a position on that is not case-ignorable is cased; <see langword="false"/> at the end.</summary>
  private IrFunction BuildCasedAfter() {
    var (s, i, c) = (Local("s", _str), Local("i", _i32), Local("c", _i32));
    return Function(this.CasedAfter, _bool, [s, i],
      While(Less(Ref(i), Length(Ref(s))),
        Declare(c, Call(this.CodePointAt, _i32, Ref(s), Ref(i))),
        new IrIf(Not(Call(this.CaseIgnorable, _bool, Ref(c))), new IrBlock([Return(Call(this.Cased, _bool, Ref(c)))]), null),
        Assign(i, Plus(Ref(i), Width(Ref(c))))),
      Return(Bool(false)));
  }

  /// <summary>
  /// <c>str → str</c>: every code point replaced by its mapping in a table, or kept where the table
  /// has none; with <paramref name="sigma"/>, a capital sigma lowered by the final sigma rule, the
  /// cased letter before it tracked as the walk goes.
  /// </summary>
  private IrFunction BuildCaseMap(string name, string index, IrModuleConst values, bool sigma) {
    var (s, r) = (Local("s", _str), Local("r", _str));
    var (i, w, c, at) = (Local("i", _i32), Local("w", _i32), Local("c", _i32), Local("at", _i32));
    var cased = Local("cased", _bool);
    IrStmt mapped = Append(r, new IrConditional(Less(Ref(at), Int32(0)), Intrinsic(IrIntrinsicOp.StrSubstring, _str, Ref(s), Ref(i), Ref(w)), new IrArrayLoad(new IrConstRef(values), Ref(at))));
    IrStmt[] step = sigma
      ? [
        Declare(at, Call(index, _i32, Ref(c))),
        IfElse(new IrBinary(IrBinaryOp.Equal, Ref(c), Int32(CapitalSigma)),
          [Append(r, new IrConditional(Binary(IrBinaryOp.LogicalAnd, Ref(cased), Not(Call(this.CasedAfter, _bool, Ref(s), Plus(Ref(i), Ref(w))))), new IrStrConst("ς"), new IrStrConst("σ")))],
          [mapped]),
        new IrIf(Not(Call(this.CaseIgnorable, _bool, Ref(c))), new IrBlock([Assign(cased, Call(this.Cased, _bool, Ref(c)))]), null)
      ]
      : [Declare(at, Call(index, _i32, Ref(c))), mapped];
    return Function(name, _str, [s], [
      Declare(r, new IrStrConst("")),
      Declare(i, Int32(0)),
      .. sigma ? new[] { Declare(cased, Bool(false)) } : [],
      While(Less(Ref(i), Length(Ref(s))), [
        Declare(c, Call(this.CodePointAt, _i32, Ref(s), Ref(i))),
        Declare(w, Width(Ref(c))),
        .. step,
        Assign(i, Plus(Ref(i), Ref(w)))]),
      Return(Ref(r))]);
  }

  #endregion

  #region The vocabulary

  private static IrLocal Local(string name, IrType type) => new(name, type);

  private static IrConst Int32(int value) => new(IrType.I32, value);

  private static IrConst Bool(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrBinary Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);

  private static IrExpr Plus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Add, left, right);

  private static IrExpr Less(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Less, left, right);

  private static IrUnary Not(IrExpr operand) => new(IrUnaryOp.LogicalNot, operand);

  private static IrIntrinsic Intrinsic(IrIntrinsicOp op, IrType type, params IReadOnlyList<IrExpr> arguments) => new(op, type, arguments);

  private static IrExpr Call(string function, IrType type, params IrExpr[] arguments) => new IrCall(function, type, arguments);

  private static IrExpr Length(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, _i32, text);

  /// <summary>How many code units a code point takes: two past the basic plane, else one.</summary>
  private static IrExpr Width(IrExpr point) => new IrConditional(Less(Int32(0xFFFF), point), Int32(2), Int32(1));

  private static IrStmt Declare(IrLocal local, IrExpr value) => new IrDeclare(local, value);

  private static IrStmt Assign(IrLocal local, IrExpr value) => new IrAssign(local, value);

  private static IrStmt Append(IrLocal text, IrExpr part) => Assign(text, Intrinsic(IrIntrinsicOp.StrConcat, _str, Ref(text), part));

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrStmt IfElse(IrExpr condition, IrStmt[] then, IrStmt[] otherwise) => new IrIf(condition, new IrBlock(then), new IrBlock(otherwise));

  private static IrStmt While(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, new IrBlock(body));

  /// <summary>A function whose locals are those its body declares, in the order of their declarations.</summary>
  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) {
    var locals = new List<IrLocal>();
    foreach (var statement in Statements(body))
      if (statement is IrDeclare declare && !locals.Contains(declare.Local))
        locals.Add(declare.Local);
    return new(name, false, result, parameters, locals, new IrBlock(body));
  }

  /// <summary>The statements of a body, those of nested blocks included, in pre-order.</summary>
  private static IEnumerable<IrStmt> Statements(IEnumerable<IrStmt> statements)
    => statements.SelectMany(statement => Statements(IrTree.Blocks(statement).SelectMany(block => block.Statements)).Prepend(statement));

  /// <summary>The functions a body calls.</summary>
  private static IEnumerable<string> Calls(IrBlock body)
    => IrTree.Nodes(body).OfType<IrCall>().Select(call => call.Function);

  #endregion

}
