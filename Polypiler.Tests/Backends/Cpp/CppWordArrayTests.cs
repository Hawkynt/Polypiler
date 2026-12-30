using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;
using static Polypiler.Tests.Backends.Cpp.CppWordFieldTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The words of 64 bits in arrays and lists that go through functions, fields and globals (#4006). Every module is run by
/// the interpreter before and after; the C++ is built and run in <c>tests/features/lang/cpp/be-cpp-words.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWordArrayTests {

  private static readonly IrType _numbers = IrType.Array(IrType.BigInt);

  private static readonly IrType _words = IrType.Array(IrType.U64);

  /// <summary>A class with an array in the field <paramref name="name"/> that <c>set</c> writes, here <c>#</c>, and of which <c>get</c> reads the high bits.</summary>
  private static IrModule Lanes(string set, string name = "_v", string more = "", string get = "this.# [0] >> 3n") => Script($$"""
    class Lanes {
      constructor() { /** @type {bigint[]} */ this.{{name}} = [1n, 2n, 3n, 4n]; }
      {{more}}
      /** @param {int32} n */ set(n) { const q = BigInt(n) * BigInt(n) & M; const z = q ^ (q >> 1n); {{set.Replace("#", "this." + name, StringComparison.Ordinal)}} }
      /** @returns {bigint} */ get() { return {{get.Replace("this.# ", "this." + name, StringComparison.Ordinal)}}; }
    }
    export function f(n) { const c = new Lanes(); c.set(n | 0); c.set(5); return c.get().toString(); }
    """);

  private static IrType Element(IrType type) => type.IsArray || type.IsList ? Element(type.Element!) : type;

  [Test]
  public void AStateGivenToARound_IsOfWords() {
    var words = Same(Lanes("#[3] = z; for (let i = 0; i < 3; ++i) this._round(#);", more: "/** @param {bigint[]} v */ _round(v) { v[0] = (v[0] + v[1]) & M; v[1] = ((v[1] << 13n) | (v[1] >> 51n)) & M; v[2] = v[3] ^ v[0]; v[3] = v[2] ^ v[1]; }"));
    Assert.Multiple(() => {
      Assert.That(Field(words, "_v"), Is.EqualTo(_words));
      Assert.That(Named(words, "_round")!.Parameters[^1].Type, Is.EqualTo(_words));
      Assert.That(IrTree.Nodes(Named(words, "_round")!.Body).Any(node => node.Type.IsBigInt), Is.False);
    });
  }

  /// <summary>The element is shifted to the right, so only the values it is given decide.</summary>
  [TestCase("#[1] = z; #[0] = 0xFFFFFFFFFFFFFFFFn;", true)]
  [TestCase("#[1] = z; #[0] = 0x10000000000000000n;", false)]
  [TestCase("#[1] = z; #[0] = 0n;", true)]
  [TestCase("#[1] = z; #[0] = -1n;", false)]
  [TestCase("#[0] = z; #[1] = -1n;", false)]
  [TestCase("# = [z, z ^ 1n, 7n, 8n];", true)]
  [TestCase("# = [z, z * z, 7n, 8n];", false)]
  [TestCase("# = new Array(4).fill(0n); #[0] = z;", true)]
  public void AnElement_IsAWordWhereTheValuesAre(string set, bool isWord)
    => Assert.That(Element(Field(Same(Lanes(set)), "_v")), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>Where only low bits are read, any value may be cut.</summary>
  [Test]
  public void ElementsReadLow_AreWords()
    => Assert.That(Field(Same(Lanes("#[0] = -z; #[1] = #[0] * #[0];", get: "(this.# [0] + this.# [1] * 3n) & M")), "_v"), Is.EqualTo(_words));

  /// <summary>A number that is no word is found through whatever else may hold the array.</summary>
  [TestCase("const a = #; a[0] = z * z;", "")]
  [TestCase("this._put(#, z * z);", "/** @param {bigint[]} a @param {bigint} x */ _put(a, x) { a[0] = x; }")]
  [TestCase("const a = this._own(); a[0] = z * z;", "/** @returns {bigint[]} */ _own() { return this._v; }")]
  [TestCase("this._w = #; this._w[0] = z * z;", "")]
  [TestCase("const a = [1n, 2n]; const b = n > 1 ? # : a; b[0] = z * z;", "")]
  [TestCase("/** @type {bigint[][]} */ const all = [#, [1n]]; all[0][0] = z * z;", "")]
  public void AnotherNameOfTheArray_IsSeen(string set, string more) {
    var words = Same(Lanes(set, more: more));
    Assert.That(Field(words, "_v"), Is.EqualTo(_numbers));
    // The same with a word in place of the wide number.
    Assert.That(Field(Same(Lanes(set.Replace("z * z", "z", StringComparison.Ordinal), more: more)), "_v"), Is.EqualTo(_words));
  }

  [TestCase("_v", true)]
  [TestCase("v", false)]
  public void AnArrayInAField_ChangesWhereNobodyElseNamesIt(string name, bool isWord)
    => Assert.That(Field(Same(Lanes("#[0] = z;", name)), name), Is.EqualTo(isWord ? _words : _numbers));

  /// <summary>What goes to a closure, or to a function whose signature stays, keeps its type.</summary>
  [TestCase("const a = #; const put = () => { a[1] = z; }; put();", "")]
  [TestCase("this.put(#, z);", "/** @param {bigint[]} a @param {bigint} x */ put(a, x) { a[0] = x; this.last = 1; }")]
  [TestCase("if (#.includes(5n)) #[0] = z;", "")]
  public void AnArrayTheModuleDoesNotFollow_KeepsItsType(string set, string more)
    => Assert.That(Element(Field(Same(Lanes(set, more: more)), "_v")), Is.EqualTo(IrType.BigInt));

  /// <summary>An array of arrays, a copy, and an exported helper the module calls.</summary>
  [Test]
  public void RowsAndCopies_AreOfWords() {
    var words = Same(Script("""
      /** @param {bigint[]} a @returns {bigint[]} */
      export function twist(a) { const b = a.slice(); b[0] = b[0] ^ (b[1] >> 7n); return b; }
      class Rows {
        constructor() { /** @type {bigint[][]} */ this._rows = [[1n, 2n], [3n, 4n]]; }
        /** @param {bigint} z */ _mix(z) { const q = z * z & M; this._rows[1][0] = q ^ (q >> 1n); this._rows[0] = twist(this._rows[1]); }
        /** @returns {bigint} */ _sum() { let s = 0n; for (let i = 0; i < this._rows.length; ++i) s = s ^ (this._rows[i][0] >> 1n); return s; }
      }
      export function f(n) { const r = new Rows(); r._mix(BigInt(n | 0) * 0x9E3779B97F4A7C15n); return r._sum().toString(); }
      """));
    Assert.Multiple(() => {
      Assert.That(Element(Field(words, "_rows")), Is.EqualTo(IrType.U64));
      Assert.That((Named(words, "twist")!.ReturnType, Named(words, "twist")!.Parameters[0].Type), Is.EqualTo((IrType.List(IrType.BigInt), IrType.List(IrType.BigInt))));
      Assert.That((Element(Named(words, "twistWords")!.ReturnType), Element(Named(words, "twistWords")!.Parameters[0].Type)), Is.EqualTo((IrType.U64, IrType.U64)));
    });
  }

  private static IrExpr List(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new IrCollection(op, type, arguments);

  /// <summary>Every operation the pass follows, on a list and on an array, gives the values of before.</summary>
  [Test]
  public void EveryOperation_IsOfWords() {
    var list = IrType.List(IrType.BigInt);
    var (n, a, b, c, t) = (L("n", IrType.I32), L("a", list), L("b", _numbers), L("c", _numbers), L("t", _numbers));
    IrExpr Big(long value) => new IrBigConst(value);
    var sum = Bin(IrBinaryOp.Add, List(IrCollectionOp.ListGet, IrType.BigInt, R(a), I(0)), Bin(IrBinaryOp.Add, new IrArrayLoad(R(c), I(1)), new IrArrayLoad(new IrGlobalRef(_table), I(1))));
    var words = Same(new IrModule("Words", [Function("f", IrType.BigInt, [n],
      new IrDeclare(a, List(IrCollectionOp.ListOf, list, Big(5), new IrConvert(IrType.BigInt, new IrConvert(IrType.U32, R(n))))),
      new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, R(a), Big(9))),
      new IrExprStmt(List(IrCollectionOp.ListInsert, IrType.Void, R(a), I(0), Big(11))),
      new IrExprStmt(List(IrCollectionOp.ListSet, IrType.Void, R(a), I(1), Big(12))),
      new IrExprStmt(List(IrCollectionOp.ListRemoveAt, IrType.Void, R(a), I(0))),
      new IrDeclare(b, List(IrCollectionOp.ListCopyToArray, _numbers, R(a))),
      new IrDeclare(c, new IrNewArray(_numbers, I(3))),
      new IrStore(R(c), I(1), new IrArrayLoad(R(b), I(1))),
      new IrDeclare(t, new IrNull(_numbers)),
      new IrIf(new IrIsNull(R(t)), new([new IrAssign(t, new IrBlockValue(new([new IrExprStmt(I(1))]), R(c)))]), null),
      new IrIf(new IrReferenceEquals(R(t), R(c)), new([new IrStore(R(t), I(0), new IrConvert(IrType.BigInt, List(IrCollectionOp.ListCount, IrType.I32, R(a)))), new IrStore(R(t), I(2), new IrConvert(IrType.BigInt, new IrArrayLength(R(b))))]), null),
      new IrAssign(a, List(IrCollectionOp.ListFromArray, list, R(t))),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, sum, I(1))))]) { Globals = [_table] });
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => CppWordArrays.IsArray(node.Type)), Is.False);
    Assert.That(words.Globals[0].Type, Is.EqualTo(_words));
  }

  private static readonly IrGlobal _table = new("table", _numbers, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _numbers, [new IrBigConst(1), new IrBigConst(ulong.MaxValue)]));

  /// <summary>An array by reference, one with an element by reference, and one in the loop of a collection keep their types.</summary>
  [Test]
  public void WhatIsReached_KeepsItsType() {
    var list = IrType.List(IrType.BigInt);
    var (a, b, c, each) = (L("a", _numbers), L("b", _numbers), L("c", list), L("each", IrType.BigInt));
    var (whole, one) = (new IrLocal("whole", _numbers) { Mode = IrLocalMode.Ref }, new IrLocal("one", IrType.BigInt) { Mode = IrLocalMode.Ref });
    var words = CppWords.Run(new IrModule("Words", [
      Function("f", false, IrType.Void, [],
        new IrDeclare(a, new IrNewArray(_numbers, I(1))), new IrDeclare(b, new IrNewArray(_numbers, I(1))), new IrDeclare(c, List(IrCollectionOp.ListNew, list)),
        new IrExprStmt(new IrCall("g", IrType.Void, [new IrRef(R(a)), new IrRef(new IrArrayLoad(R(b), I(0)))])),
        new IrForEachCollection(R(c), EnumerationMode.Live, each, null, new([]))),
      Function("g", false, IrType.Void, [whole, one], new IrRefStore(one, Bin(IrBinaryOp.Multiply, new IrRefLoad(one), new IrBigConst(-3))))]));
    Assert.That(words.Functions[0].Locals.Where(local => local != each).Select(local => Element(local.Type)), Is.All.EqualTo(IrType.BigInt));
  }

  /// <summary>A static field of a class is named by others.</summary>
  [Test]
  public void AnArrayOfAClass_KeepsItsType() {
    var words = Same(Script("""
      class Table { /** @type {bigint[]} */ static rows = [1n, 2n]; }
      export function f(n) { const q = BigInt(n | 0) * BigInt(n | 0) & M; Table.rows[0] = q ^ (q >> 1n); return (Table.rows[0] >> 3n).toString(); }
      """));
    Assert.That(words.Globals.Where(global => CppWordArrays.Holds(global.Type) || Element(global.Type) == IrType.U64).Select(global => Element(global.Type)), Is.All.EqualTo(IrType.BigInt));
  }

  /// <summary>
  /// A helper two calls share, one with a wide number: the other has a copy, calls of one kind have one together, and a
  /// helper nothing calls any more is gone. <c>twice</c> goes through another helper, <c>down</c> through itself.
  /// </summary>
  [TestCase("put(a, z); put(b, z * z);", new[] { "put", "putWords" })]
  [TestCase("put(a, z); put(a, z ^ 1n); put(b, z * z);", new[] { "put", "putWords" })]
  [TestCase("put(a, z); put(b, z);", new[] { "put" })]
  [TestCase("put(a, z * z); put(b, z * z);", new[] { "put" })]
  [TestCase("twice(a, z); twice(b, z * z);", new[] { "put", "putWords", "twice", "twiceWords" })]
  [TestCase("down(a, z, n & 3); down(b, z * z, n & 3);", new[] { "down", "downWords" })]
  public void AHelperOfAllCalls_HasACopyForThoseWithWords(string calls, string[] expected) {
    const string Put = "/** @param {bigint[]} a @param {bigint} x */ function put(a, x) { a[0] = x; a[1] = a[0] >> 9n; }";
    const string Twice = "/** @param {bigint[]} a @param {bigint} x */ function twice(a, x) { put(a, x); put(a, a[1]); }";
    const string Down = "/** @param {bigint[]} a @param {bigint} x @param {int32} n */ function down(a, x, n) { a[0] = x; if (n > 0) down(a, x >> 1n, n - 1); }";
    var words = Same(Script($$"""
      {{(calls.StartsWith("down", StringComparison.Ordinal) ? Down : calls.StartsWith("put", StringComparison.Ordinal) ? Put : Put + Twice)}}
      export function f(n) { const q = BigInt(n | 0) * BigInt(n | 0) & M; const z = q ^ (q >> 1n); const a = [1n, 2n], b = [3n, 4n]; {{calls}} return ((a[0] >> 1n) + (a[1] >> 1n) + (b[0] >> 1n) + (b[1] >> 1n)).toString(); }
      """));
    Assert.That(words.Functions.Select(function => function.Name).Where(name => name != "f" && !name.StartsWith('$')), Is.EquivalentTo(expected));
    foreach (var copy in words.Functions.Where(function => function.Name.EndsWith("Words", StringComparison.Ordinal)))
      Assert.That(copy.Parameters.Take(2).Select(parameter => Element(parameter.Type)), Is.All.EqualTo(IrType.U64), copy.Name);
  }

  /// <summary>A module with too many calls of its helpers keeps them.</summary>
  [TestCase(3, true)]
  [TestCase((CppWordHelpers.Budget / 100) + 1, false)]
  public void AHelperWithTooManyCalls_HasNoCopy(int count, bool hasCopy) {
    var (n, v, k) = (L("n", IrType.I32), L("v", IrType.BigInt), L("k", IrType.I32));
    var end = new IrReturn(Bin(IrBinaryOp.ShiftRight, R(v), I(1)));
    var g = Function("g", false, IrType.BigInt, [v, k], [.. Enumerable.Range(0, 100 - IrTree.Nodes(end).Count()).Select(_ => new IrExprStmt(R(k))), end]);
    IrExpr Call(IrExpr value) => new IrCall("g", IrType.BigInt, [value, R(n)]);
    var word = new IrConvert(IrType.BigInt, new IrConvert(IrType.U32, R(n)));
    var f = Function("f", IrType.BigInt, [n], [.. Enumerable.Range(1, count - 1).Select(_ => new IrExprStmt(Call(word))), new IrReturn(Call(new IrBigConst(-9)))]);
    var words = Same(new IrModule("Words", [f, g]));
    Assert.That(words.Functions.Select(function => function.Name), Is.EqualTo(hasCopy ? ["f", "g", "gWords"] : new[] { "f", "g" }));
  }

  /// <summary>A constant with a name, one of a table, and what a helper masks are as wide as their values.</summary>
  [TestCase("const K = 0x1234567890n;", "K", true)]
  [TestCase("const K = -5n;", "K", false)]
  [TestCase("const K = [1n, 0x7FFFFFFFFFn];", "K[n & 1]", true)]
  [TestCase("const K = [1n, -7n];", "K[n & 1]", false)]
  [TestCase("/** @param {int32} a @param {int32} b @returns {int32} */ function and(a, b) { return a & b; }", "BigInt(and(n, 255))", true)]
  [TestCase("/** @param {int32} a @param {int32} b @returns {int32} */ function and(a, b) { return a & b; }", "BigInt(and(255, n))", true)]
  [TestCase("/** @param {int32} a @param {int32} b @returns {int32} */ function and(a, b) { return a & b; }", "BigInt(and(n, -2))", false)]
  [TestCase("/** @param {int32} a @param {int32} b @returns {uint32} */ function and(a, b) { return (a & b) >>> 0; }", "BigInt(and(n, 255))", true)]
  [TestCase("/** @param {int32} a @param {int32} b @returns {int32} */ function and(a, b) { return a | b; }", "BigInt(and(n, 255))", false)]
  public void WhatIsKnownOfAValue_IsItsWidth(string constant, string value, bool isWord) {
    var module = Script(constant + $$"""
      class Cell { constructor() { /** @type {bigint[]} */ this._v = [1n, 2n]; }
        /** @param {int32} n */ set(n) { const q = BigInt(n) * BigInt(n) & M; this._v[1] = q ^ (q >> 1n); this._v[0] = {{value}}; }
        /** @returns {bigint} */ get() { return (this._v[0] >> 3n) + (this._v[1] >> 3n); } }
      export function f(n) { const c = new Cell(); c.set(n | 0); return c.get().toString(); }
      """);
    Assert.That(Element(Field(Same(module), "_v")), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));
  }

  /// <summary>An index outside traps as before.</summary>
  [Test]
  public void AnIndexOutside_Traps() {
    var words = Same(Lanes("this._at(#, n);", more: "/** @param {bigint[]} a @param {int32} i */ _at(a, i) { a[i] = a[i + 1] ^ 1n; }"));
    Assert.That(Field(words, "_v"), Is.EqualTo(_words));
    Assert.That(Called(words, 200), Does.Contain("Exception"));
  }

  [Test]
  public void ItIsPartOfO0062_AndDoneOnce() {
    var module = Lanes("#[0] = z;");
    static string Text(IrModule module, TargetPassOptions? passes = null)
      => string.Concat(CppEmitter.Emit(CppEmitter.Legalize(PyIntSpecialization.Run(module).Module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Select(file => file.Content)).ReplaceLineEndings("\n");
    Assert.That(Text(module), Does.Contain("std::vector<std::uint64_t> v{};"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Contain("std::vector<PlyBigInt> v{};"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Contain("std::vector<PlyBigInt> v{};"));
    Assert.That(Text(CppWords.Run(module)), Is.EqualTo(Text(module)));
  }

  /// <summary>Programs drawn at random, whose arrays go through fields, variables, helpers and rows, give what they gave before.</summary>
  [TestCase(0, 10)]
  [TestCase(10, 80, Category = "Slow")]
  [TestCase(80, 150, Category = "Slow")]
  [TestCase(150, 220, Category = "Slow")]
  [TestCase(220, 300, Category = "Slow")]
  public void DrawnPrograms_KeepTheirValues(int first, int end) {
    var (imported, words) = (0, 0);
    // A round of its own seed: one that fails is found again by its number. The frontend cannot type each program.
    for (var round = first; round < end; ++round)
      if (JavaScriptFrontend.Import("Words.mjs", new Drawn(new Random(round)).Module()).Module is { } module) {
        ++imported;
        var after = Same(module);
        words += after.Types.SelectMany(type => type.Fields).Count(field => Element(field.Type) == IrType.U64);
        _ = Same(PyIntSpecialization.Run(module).Module);
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(words, Is.GreaterThan((end - first) / 2), "the programs have too few words");
  }

  /// <summary>A class with two arrays of its own, one others see and rows, and helpers that take and give arrays, in random loops and choices.</summary>
  private sealed class Drawn(Random random) {

    private static readonly string[] _arrays = ["this._a", "this._b", "this.c", "this._r[0]", "this._r[1]", "t", "keep(this._a)", "copied(this._b)", "this._pick(n)"];

    // One program in three has numbers that are cut nowhere.
    private readonly bool _wide = random.Next(3) == 0;

    private int _loops;

    public string Module() => $$"""
      const M = 0xFFFFFFFFFFFFFFFFn;
      /** @param {bigint[]} a @returns {bigint[]} */
      export function keep(a) { a[1] = {{this.Value(2, "a[0]", "a[1]")}}; return a; }
      /** @param {bigint[]} a @returns {bigint[]} */
      function copied(a) { const b = a.slice(); b[0] = {{this.Value(2, "a[2]", "b[1]")}}; return b; }
      class Cell {
        constructor() { /** @type {bigint[]} */ this._a = [1n, 2n, 3n]; /** @type {bigint[]} */ this._b = new Array(3).fill(5n); /** @type {bigint[]} */ this.c = [7n, 8n, 9n]; /** @type {bigint[][]} */ this._r = [[1n, 2n, 3n], [4n, 5n, 6n]]; }
        /** @param {int32} n @returns {bigint[]} */ _pick(n) { return n > 1 ? this._a : this._r[1]; }
        /** @param {bigint[]} t @param {int32} n */ _step(t, n) { {{this.Block(2)}} }
        /** @param {int32} n */ run(n) { let t = [BigInt(n), 1n, 2n]; {{this.Block(2)}} this._step({{this.Array()}}, n); {{this.Block(1)}} }
      }
      export function f(n) { const x = new Cell(); x.run(n | 0); let s = ''; for (let i = 0; i < 3; ++i) s = s + (x._a[i] >> 1n).toString() + ' ' + x._b[i].toString() + ' ' + x.c[i].toString() + ' ' + x._r[i & 1][i].toString() + ' '; return s; }
      """;

    private string Array() => _arrays[random.Next(_arrays.Length)];

    private string Constant() => random.Next(this._wide ? 8 : 40) switch { 0 => "-1n", 1 => "0x1FFFFFFFFFFFFFFFFn", _ => random.Next(1, 1 << 30) + "n" };

    private string Value(int depth, params string[] names) {
      string Inner() => this.Value(depth + 1, names);
      return random.Next(depth > 3 ? 2 : 9) switch {
        0 => names[random.Next(names.Length)],
        1 => this.Constant(),
        2 or 3 => $"(({Inner()} {"+-*"[random.Next(3)]} {Inner()}) & M)",
        4 => $"({Inner()} {"&|^"[random.Next(3)]} {Inner()})",
        5 => $"({Inner()} >> {random.Next(70)}n)",
        6 => $"(({Inner()} << {random.Next(70)}n) & M)",
        7 => $"({Inner()} < {Inner()} ? {Inner()} : {this.Constant()})",
        _ => this._wide ? $"(- {Inner()})" : Inner()
      };
    }

    private string Block(int depth) => string.Join(' ', Enumerable.Range(0, random.Next(1, 4)).Select(_ => this.Statement(depth)));

    private string Statement(int depth) {
      var value = this.Value(0, "this._a[0]", "this._b[1]", "this.c[2]", "t[n & 1]", "this._r[1][2]", "this._pick(n)[1]");
      var loop = $"i{this._loops++}";
      return random.Next(depth == 0 ? 4 : 6) switch {
        0 or 1 => $"{this.Array()}[{random.Next(3)}] = {value}{(random.Next(this._wide ? 4 : 30) == 0 ? "" : " & M")};",
        2 => $"{new[] { "this._a", "this._b", "this._r[1]", "t" }[random.Next(4)]} = {this.Array()};",
        3 => $"this._b = [{value} & M, 1n, {this.Constant()}];",
        4 => $"for (let {loop} = 0; {loop} < {random.Next(1, 4)}; ++{loop}) {{ {this.Array()}[{loop}] = {value} & M; {this.Block(depth - 1)} }}",
        _ => $"if (t[0] > {this.Constant()}) {{ {this.Block(depth - 1)} }} else {{ {this.Block(depth - 1)} }}"
      };
    }

  }

}
