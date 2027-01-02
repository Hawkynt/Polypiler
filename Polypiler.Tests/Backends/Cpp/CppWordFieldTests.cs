using System;
using System.Collections.Generic;
using System.Globalization;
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

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The words of 64 bits in fields, globals, methods and exported functions (#3748). Every module is run by the interpreter
/// before and after; the C++ is built and run in <c>tests/features/lang/cpp/be-cpp-words.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWordFieldTests {

  private const string M = "0xFFFFFFFFFFFFFFFFn";

  private static readonly int[] _numbers = [0, 1, 2, 7, 63, 200];

  internal static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", $"const M = {M};\n" + source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Words" };
  }

  internal static string Called(IrModule module, int number) {
    var type = module.Functions.Single(function => function.Name == "f").Parameters[0].Type;
    try {
      object[] arguments = [type == IrType.F64 ? (object)(double)number : type == IrType.U32 ? (uint)number : number];
      return Convert.ToString(IrInterpreter.Call(module, "f", arguments), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException or IrBudgetException or NullReferenceException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  /// <summary>The module with its words, well typed and with the results and traps of before.</summary>
  internal static IrModule Same(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var words = CppWords.Run(CppOperatorCalls.RunOfAnySize(module));
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Called(words, number), Is.EqualTo(Called(module, number)), $"f({number})");
    return words;
  }

  internal static IrType Field(IrModule module, string name) => module.Types.SelectMany(type => type.Fields).First(field => field.Name == name).Type;

  internal static IrFunction? Named(IrModule module, string name) => module.Functions.SingleOrDefault(function => function.Name == name || function.Name.EndsWith("." + name, StringComparison.Ordinal));

  /// <summary>A class with a field that a statement in <c>set</c> writes, whose high bits <c>get</c> reads; <c>#</c> is the field.</summary>
  private static IrModule Cell(string set, string name = "_v") => Script($$"""
    class Cell {
      constructor() { /** @type {bigint} */ this.{{name}} = 0n; }
      /** @param {int32} n */ set(n) { {{set.Replace("#", "this." + name, StringComparison.Ordinal)}} }
      /** @returns {bigint} */ get() { return this.{{name}} >> 3n; }
    }
    export function f(n) { const c = new Cell(); c.set(n | 0); return c.get().toString(); }
    """);

  [Test]
  public void AGenerator_ComputesOnWords() {
    var words = Same(Script("""
      let calls = 0n;
      /** @param {bigint} z @returns {bigint} */
      export function mix(z) { z = z & M; z = ((z ^ (z >> 30n)) * 0xBF58476D1CE4E5B9n) & M; return z ^ (z >> 27n); }
      class Generator {
        constructor() { /** @type {bigint} */ this._state = 0n; }
        /** @param {int32} n */ seed(n) { this._state = 0n; for (let i = 0; i < 8; ++i) this._state = this._state | (BigInt((n + i) & 255) << BigInt(i * 8)); }
        /** @returns {bigint} */ _next() { this._state = (this._state + 0x9E3779B97F4A7C15n) & M; calls = (calls + 1n) & M; return mix(this._state); }
      }
      export function f(n) { const g = new Generator(); g.seed(n | 0); let sum = 0n; for (let i = 0; i < 4; ++i) sum = (sum + g._next()) & M; return ((sum ^ calls) >> 1n).toString(); }
      """));
    Assert.Multiple(() => {
      Assert.That(Field(words, "_state"), Is.EqualTo(IrType.U64));
      Assert.That(words.Globals.Single(global => global.Name == "calls").Type, Is.EqualTo(IrType.U64));
      Assert.That(Named(words, "_next")!.ReturnType, Is.EqualTo(IrType.U64));
      Assert.That((Named(words, "mix")!.IsPublic, Named(words, "mix")!.ReturnType, Named(words, "mix")!.Parameters[0].Type), Is.EqualTo((true, IrType.BigInt, IrType.BigInt)));
      Assert.That((Named(words, "mixWords")!.IsPublic, Named(words, "mixWords")!.ReturnType, Named(words, "mixWords")!.Parameters[0].Type), Is.EqualTo((false, IrType.U64, IrType.U64)));
    });
  }

  /// <summary>The field is shifted to the right, so only the values it is given decide.</summary>
  [TestCase("# = 0xFFFFFFFFFFFFFFFFn;", true)]
  [TestCase("# = 0x10000000000000000n;", false)]
  [TestCase("# = -1n;", false)]
  [TestCase("# = BigInt(n) * BigInt(n) & M;", true)]
  [TestCase("# = BigInt(n) * BigInt(n);", false)]
  [TestCase("for (let i = 0; i < 7; ++i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < 8; ++i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < 9; ++i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", false)]
  [TestCase("for (let i = 0; i <= 7; ++i) # = # | (BigInt((n + i) & 255) << BigInt(56 - i * 8));", true)]
  [TestCase("for (let i = 7; i >= 0; --i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 7; i > -1; i--) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 8; i >= 0; --i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", false)]
  [TestCase("for (let i = 0; i < 8 && i < n; ++i) # = # | (BigInt((n + i) & 255) << BigInt(i * 8));", true)]
  [TestCase("for (let i = 0; i < Math.min(8, n); ++i) # = # | (BigInt((n + i) & 255) << BigInt(8 * i));", true)]
  [TestCase("for (let i = 0; i < Math.max(8, n & 15); ++i) # = # | (BigInt((n + i) & 255) << BigInt(8 * i));", false)]
  [TestCase("for (let i = 0; i < 64; i += 8) # = # | (BigInt((n + i) & 255) << BigInt(i));", true)]
  [TestCase("for (let i = 0; i < 65; i += 8) # = # | (BigInt((n + i) & 255) << BigInt(i));", false)]
  [TestCase("for (let i = 0; i < 2; ++i) for (let k = 0; k < 4; ++k) # = # | (BigInt((n + i) & 255) << BigInt((i * 4 + k) * 8));", true)]
  [TestCase("# = 0n; for (let i = 0; i < 8; ++i) # = (# << 8n) | BigInt((n + i) & 255);", true)]
  [TestCase("# = 0n; for (let i = 0; i < Math.min(8, n); ++i) # = (# << 8n) | BigInt((n + i) & 255);", true)]
  [TestCase("# = 0n; for (let i = 0; i < 9; ++i) # = (# << 8n) | BigInt((n + i) & 255);", false)]
  [TestCase("# = 1n; for (let i = 0; i < 8; ++i) # = (# << 8n) | BigInt((n + i) & 255);", false)]
  [TestCase("for (let i = 0; i < 8; ++i) # = (# << 8n) | BigInt((n + i) & 255);", false)]
  [TestCase("# = 0n; for (let i = 0; i < 8; ++i) { # = (# << 8n) | BigInt((n + i) & 255); # = # * 3n; }", false)]
  [TestCase("# = 0n; for (let i = 0; i < 8; ++i) { # = (# << 8n) | BigInt((n + i) & 255); this.get(); }", false)]
  [TestCase("# = 0n; this.get(); for (let i = 0; i < 8; ++i) # = (# << 8n) | BigInt((n + i) & 255);", false)]
  [TestCase("# = 0n; for (let k = 0; k < 2; ++k) for (let i = 0; i < 8; ++i) # = (# << 8n) | BigInt((n + i) & 255);", false)]
  public void AField_IsAWordWhereItsValuesAre(string set, bool isWord)
    // The frontend holds what it knows to be small in a type of its own.
    => Assert.That(Field(Same(Cell(set)), "_v"), isWord ? Is.EqualTo(IrType.U64) : Is.Not.EqualTo(IrType.U64), set);

  /// <summary>A counter that a closure writes is not where the loop says.</summary>
  [Test]
  public void ACounterAClosureWrites_IsNotKnown() {
    var words = Same(Script("""
      class Cell { constructor() { /** @type {bigint} */ this._v = 0n; }
        /** @param {int32} n */ set(n) { this._v = 0n; let i = 0, left = 4; const back = () => { if (left > 0) { left--; i = 0; } }; while (i < 8) { back(); this._v = (this._v << 8n) | 255n; i++; } }
        /** @returns {bigint} */ get() { return this._v >> 3n; } }
      export function f(n) { const c = new Cell(); c.set(n | 0); return c.get().toString(); }
      """));
    Assert.That(Field(words, "_v"), Is.EqualTo(IrType.BigInt));
  }

  /// <summary>Another object of the class may be the same one, so what is stored into it ends what is known.</summary>
  [Test]
  public void AFieldOfAnotherObject_EndsWhatIsKnown() {
    var words = Same(Script("""
      class Cell { constructor() { /** @type {bigint} */ this._v = 0n; }
        /** @param {Cell} other @param {int32} n */ take(other, n) { this._v = 0n; other._v = 1n; for (let i = 0; i < 8; ++i) this._v = (this._v << 8n) | BigInt((n + i) & 255); }
        /** @returns {bigint} */ get() { return this._v >> 60n; } }
      export function f(n) { const c = new Cell(); c.take(c, n | 0); return c.get().toString(); }
      """));
    Assert.That(Field(words, "_v"), Is.EqualTo(IrType.BigInt));
  }

  /// <summary>An underscore says in JavaScript that others leave the field alone.</summary>
  [TestCase("_v", true)]
  [TestCase("v", false)]
  public void AField_IsAWordWhereNobodyElseNamesIt(string name, bool isWord)
    => Assert.That(Field(Same(Cell("const z = BigInt(n) * BigInt(n) & M; # = z ^ (z >> 1n);", name)), name), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>Fields of one name are one place: where a class shows its own, that of another stays too.</summary>
  [Test]
  public void AFieldOfOneName_StaysWithAnother() {
    var (cell, other) = (new IrClassType("Cell"), new IrClassType("Other"));
    cell.Define([new IrField("Value", IrType.BigInt, false) { Visibility = IrVisibility.Internal }, new IrField("Own", IrType.BigInt, false) { Visibility = IrVisibility.Private }]);
    other.Define([new IrField("Value", IrType.BigInt, false)]);
    Assert.That(CppWordFacts.Fields(new IrModule("Words", []) { Types = [cell, other] }), Is.EqualTo(new[] { "Own" }));
  }

  /// <summary>A field or a global something refers to may be written through the reference.</summary>
  [Test]
  public void APlaceWithAReference_KeepsItsType() {
    var cell = new IrClassType("Cell");
    var (field, global) = (new IrField("_v", IrType.BigInt, false), new IrGlobal("g", IrType.BigInt, new IrBigConst(1)));
    cell.Define([field]);
    var place = new IrLocal("place", IrType.BigInt) { Mode = IrLocalMode.Ref };
    var self = L("self", IrType.Object(cell));
    var by = Function("by", false, IrType.Void, [place], new IrRefStore(place, Bin(IrBinaryOp.Multiply, new IrRefLoad(place), new IrBigConst(-3))));
    var f = Function("f", false, IrType.Void, [self],
      new IrExprStmt(new IrCall("by", IrType.Void, [new IrRef(new IrFieldLoad(R(self), field))])),
      new IrExprStmt(new IrCall("by", IrType.Void, [new IrRef(new IrGlobalRef(global))])));
    var words = CppWords.Run(new IrModule("Words", [f, by]) { Types = [cell], Globals = [global] });
    Assert.That((Field(words, "_v"), words.Globals[0].Type), Is.EqualTo((IrType.BigInt, IrType.BigInt)));
  }

  /// <summary>A global is read whole, so its values decide, the first one among them.</summary>
  [TestCase("let g = 5n;", "g = (g * 3n) & M;", true)]
  [TestCase("let g = 5n;", "g = g * 0x1234567890123n;", false)]
  [TestCase("let g = 0x10000000000000000n;", "g = 1n;", false)]
  [TestCase("let g = -1n;", "g = 1n;", false)]
  public void AGlobal_IsAWordWhereItsValuesAre(string global, string set, bool isWord) {
    var words = Same(Script($"{global} export function f(n) {{ for (let i = 0; i < (n & 7); ++i) {{ {set} }} return (g >> 3n).toString(); }}"));
    Assert.That(words.Globals.Single(value => value.Name == "g").Type, isWord ? Is.EqualTo(IrType.U64) : Is.Not.EqualTo(IrType.U64));
  }

  /// <summary>Of a global of which only low bits are read the first value is cut, and one another first value reads stays.</summary>
  [Test]
  public void AFirstValue_IsCut_AndTheOneItReadsStays() {
    var (n, copy) = (L("n", IrType.I32), L("copy", IrType.BigInt));
    var (low, read, none) = (new IrGlobal("low", IrType.BigInt, new IrBigConst(-1)), new IrGlobal("read", IrType.BigInt, new IrBigConst(7)), new IrGlobal("none", IrType.BigInt, null));
    var second = new IrGlobal("second", IrType.BigInt, new IrGlobalRef(read));
    var words = Same(new IrModule("Words", [Function("f", IrType.U64, [n],
      new IrGlobalAssign(none, new IrConvert(IrType.BigInt, new IrConvert(IrType.U32, R(n)))),
      new IrDeclare(copy, Bin(IrBinaryOp.Add, new IrGlobalRef(low), new IrGlobalRef(second))),
      new IrReturn(new IrConvert(IrType.U64, Bin(IrBinaryOp.Add, R(copy), new IrGlobalRef(none)))))]) { Globals = [low, read, second, none] });
    Assert.That(words.Globals.Select(global => global.Type), Is.EqualTo(new[] { IrType.U64, IrType.BigInt, IrType.U64, IrType.U64 }));
    Assert.That(words.Globals[0].Initializer, Is.EqualTo(new IrConst(IrType.U64, -1)));
  }

  /// <summary>A method is one of words where only the module calls it and the call names the method that runs.</summary>
  [TestCase("class A { constructor() { this.k = 3n; } /** @param {bigint} v @returns {bigint} */ _g(v) { return (v * this.k) & M; } }", "new A()._g(z)", true)]
  [TestCase("class A { constructor() { this.k = 3n; } /** @param {bigint} v @returns {bigint} */ g(v) { return (v * this.k) & M; } }", "new A().g(z)", false)]
  [TestCase("class A { /** @param {bigint} v @returns {bigint} */ static _g(v) { return (v * v) & M; } }", "A._g(z)", true)]
  [TestCase("class A { /** @param {bigint} v @returns {bigint} */ _g(v) { return (v * v) & M; } } class B extends A { /** @param {bigint} v @returns {bigint} */ _g(v) { return super._g(v) + 1n; } }", "new B()._g(z)", false)]
  public void AMethod_TakesWordsWhereOnlyTheModuleCallsIt(string type, string call, bool isWord) {
    var words = Same(Script($"{type} export function f(n) {{ const z = (BigInt(n) * 0x9E3779B97F4A7C15n) & M; return ({call} >> 5n).toString(); }}"));
    var method = words.Functions.First(function => function.Name.EndsWith('g'));
    Assert.That(method.Parameters[^1].Type, Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));
  }

  /// <summary>A public method that does not use its object has a copy without it, also through others of the kind.</summary>
  [Test]
  public void AMethodWithoutItsObject_HasACopy() {
    var words = Same(Script("""
      class Hash {
        constructor() { /** @type {bigint} */ this.k = 0x9AE16A3B2F90404Fn; this.last = 0; }
        /** @param {bigint} v @returns {bigint} */ mask(v) { return v & M; }
        /** @param {bigint} a @param {bigint} b @returns {bigint} */ mul(a, b) { return this.mask(a * b * 3n + 1n); }
        /** @param {bigint} a @returns {bigint} */ keyed(a) { return this.mul(a, this.k); }
        /** @param {bigint} a @returns {bigint} */ noted(a) { this.last = 1; return this.mask(a); }
        /** @param {int32} n @returns {bigint} */ run(n) { const z = this.mask(BigInt(n) * 0x9E3779B97F4A7C15n); return this.mul(z, z >> 7n) + this.keyed(z) + this.noted(z); }
      }
      export function f(n) { const h = new Hash(); const r = h.run(n | 0); return (r >> 5n).toString() + h.mask(BigInt(n | 0)).toString(); }
      """));
    var copies = words.Functions.Where(function => function.Name.EndsWith("Words", StringComparison.Ordinal)).ToDictionary(function => function.Name);
    Assert.That(copies.Keys, Is.EquivalentTo(new[] { "maskWords", "mulWords" }));
    Assert.That(copies["mulWords"].Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.U64, IrType.U64 }));
    Assert.That(copies.Values.Any(function => function.IsPublic), Is.False);
    // Called on another object the method itself runs: that one may be null.
    Assert.That(IrTree.Nodes(Named(words, "f")!.Body).OfType<IrMethodCall>().Any(call => call.Method.Name == "mask"), Is.True);
  }

  /// <summary>An exported function has a copy where another one calls it and the copy holds a word.</summary>
  [TestCase("export function g(v) { const r = ((v ^ (v >> 7n)) * 5n) & M; return r ^ (r >> 9n); }", "g(z)", true)]
  [TestCase("export function g(v) { if (v < 9n) return v & M; const r = g(v / 2n) & M; return r ^ (r >> 9n); }", "g(z)", true)]
  [TestCase("export function g(v) { const r = ((v ^ (v >> 7n)) * 5n) & M; return r ^ (r >> 9n); }", "z", false)]
  [TestCase("export function g(v) { if (v < 9n) return v & M; const r = g(v / 2n) & M; return r ^ (r >> 9n); }", "z", false)]
  [TestCase("export function g(v) { return (v * v * v) >> 9n; }", "g(z * z)", false)]
  [TestCase("export function gWords(v) { return 1n; } /** @param {bigint} v @returns {bigint} */ export function g(v) { const r = ((v ^ (v >> 7n)) * 5n) & M; return r ^ (r >> 9n); }", "g(z)", true)]
  public void AnExportedFunction_HasACopyForTheModule(string function, string value, bool hasCopy) {
    var words = Same(Script($"/** @param {{bigint}} v @returns {{bigint}} */ {function} export function f(n) {{ const z = (BigInt(n) * 0x9E3779B97F4A7C15n) & M; return ({value}).toString(); }}"));
    var copy = words.Functions.SingleOrDefault(candidate => candidate is { IsPublic: false } && candidate.Name.StartsWith("gWords", StringComparison.Ordinal));
    Assert.That(copy?.Name, Is.EqualTo(!hasCopy ? null : function.Contains("gWords", StringComparison.Ordinal) ? "gWords2" : "gWords"));
    Assert.That((Named(words, "g")!.IsPublic, Named(words, "g")!.ReturnType), Is.EqualTo((true, IrType.BigInt)));
  }

  /// <summary>A function up to the limit is copied, one node more is not.</summary>
  [TestCase(0, true)]
  [TestCase(1, false)]
  public void ALargeFunction_HasNoCopy(int more, bool hasCopy) {
    var (n, v, k) = (L("n", IrType.I32), L("v", IrType.BigInt), L("k", IrType.I32));
    var end = new IrReturn(Bin(IrBinaryOp.And, R(v), new IrBigConst(ulong.MaxValue)));
    var g = Function("g", true, IrType.BigInt, [v, k], [.. Enumerable.Range(0, CppWordHelpers.Limit + more - IrTree.Nodes(end).Count()).Select(_ => new IrExprStmt(R(k))), end]);
    var f = Function("f", IrType.BigInt, [n], new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrCall("g", IrType.BigInt, [new IrConvert(IrType.BigInt, R(n)), R(n)]), I(3))));
    Assert.That(Same(new IrModule("Words", [f, g])).Functions.Any(function => function.Name == "gWords"), Is.EqualTo(hasCopy));
  }

  /// <summary>What is known of the result of a function that keeps its type, here one too long for a copy: whether every return of it is a word.</summary>
  [TestCase("return v & M;", true)]
  [TestCase("if (v > 5n) return 1n; return v;", false)]
  public void TheResultOfAFunctionThatStays_IsKnown(string body, bool isWord) {
    var filler = string.Concat(Enumerable.Repeat("k = (k * 3 + 1) | 0; ", CppWordHelpers.Limit / 7));
    var words = Same(Script($"/** @param {{bigint}} v @returns {{bigint}} */ export function g(v) {{ let k = 0; {filler} if (k === 7) return 0n; {body} }} export function f(n) {{ const y = g(BigInt(n) * -7n); return (y >> 3n).toString(); }}"));
    Assert.That(words.Functions.Any(function => function.Name == "gWords"), Is.False);
    Assert.That(Named(words, "f")!.Locals.Single(local => local.Name == "y").Type, Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));
  }

  [TestCase("(z / this._d) & M")]
  [TestCase("z % this._d")]
  public void AQuotientOfFields_TrapsByZero(string value) {
    var words = Same(Script($$"""
      class Cell { constructor() { /** @type {bigint} */ this._d = 1n; } /** @param {bigint} z @param {int32} n @returns {bigint} */ _by(z, n) { const q = BigInt(n) * BigInt(n) & M; this._d = q ^ (q >> 40n); return {{value}}; } }
      export function f(n) { return new Cell()._by((BigInt(n) * 77n) & M, n | 0).toString(); }
      """));
    Assert.That(Field(words, "_d"), Is.EqualTo(IrType.U64));
    Assert.That(Called(words, 0), Does.Contain("Exception"));
  }

  /// <summary>The C++ holds the words where the module does, and nothing changes with O0062 off or run twice.</summary>
  [Test]
  public void ItIsPartOfO0062_AndDoneOnce() {
    var module = Cell("const z = BigInt(n) * BigInt(n) & M; # = z ^ (z >> 1n);");
    static string Text(IrModule module, TargetPassOptions? passes = null)
      => string.Concat(CppEmitter.Emit(CppEmitter.Legalize(PyIntSpecialization.Run(module).Module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Select(file => file.Content)).ReplaceLineEndings("\n");
    Assert.That(Text(module), Does.Contain("std::uint64_t v{};"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Contain("PlyBigInt v{};"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Contain("PlyBigInt v{};"));
    Assert.That(Text(CppWords.Run(module)), Is.EqualTo(Text(module)));
  }

  /// <summary>Programs drawn at random, with a class, a global and an exported helper, give what they gave before.</summary>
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
        words += after.Types.SelectMany(type => type.Fields).Count(field => field.Type == IrType.U64) + after.Globals.Count(global => global.Name == "g" && global.Type == IrType.U64) + after.Functions.Count(function => function.Name.EndsWith("Words", StringComparison.Ordinal));
        _ = Same(PyIntSpecialization.Run(module).Module);
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(words, Is.GreaterThan(end - first), "the programs have too few words");
  }

  /// <summary>A class with two fields of its own and one others see, a global and an exported helper in random loops and choices.</summary>
  private sealed class Drawn(Random random) {

    private int _loops;

    public string Module() => $$"""
      const M = {{M}};
      let g = {{this.Constant()}};
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      export function mix(a, b) { return {{this.Value(1, "a", "b", "g")}}{{this.Cut()}}; }
      class Cell {
        constructor() { /** @type {bigint} */ this._a = {{this.Constant()}}; /** @type {bigint} */ this._b = 1n; /** @type {bigint} */ this.c = 2n; }
        /** @param {bigint} v @returns {bigint} */ plain(v) { return mix(v, 3n){{this.Cut()}}; }
        /** @param {bigint} v @param {int32} n @returns {bigint} */ _step(v, n) { {{this.Block(2)}} return {{this.Value(1, "this._a", "this._b", "v")}}; }
        /** @param {int32} n */ run(n) { let v = BigInt(n); {{this.Block(3)}} v = this._step(v{{this.Cut()}}, n); {{this.Block(2)}} g = v{{this.Cut()}}; }
      }
      export function f(n) { const x = new Cell(), y = new Cell(); x.run(n | 0); y.run((n + 1) | 0); return x._a.toString() + ' ' + (y._b >> 1n).toString() + ' ' + x.c.toString() + ' ' + g.toString(); }
      """;

    private string Cut() => random.Next(5) == 0 ? "" : " & M";

    private string Constant() => random.Next(10) switch { 0 => "-1n", 1 => "0x1FFFFFFFFFFFFFFFFn", 2 => "0n", 3 => M, _ => random.Next(1, 1 << 30) + "n" };

    private string Value(int depth, params string[] names) {
      string Inner() => this.Value(depth + 1, names);
      return random.Next(depth > 3 ? 2 : 10) switch {
        0 => names[random.Next(names.Length)],
        1 => this.Constant(),
        2 or 3 => $"(({Inner()} {"+-*"[random.Next(3)]} {Inner()}) & M)",
        4 => $"({Inner()} {"&|^"[random.Next(3)]} {Inner()})",
        5 => $"({Inner()} >> {random.Next(70)}n)",
        6 => $"(({Inner()} << {random.Next(70)}n) & M)",
        7 => $"({Inner()} {(random.Next(2) == 0 ? "/" : "%")} {random.Next(1, 99)}n)",
        8 => $"({Inner()} < {Inner()} ? {Inner()} : {this.Constant()})",
        _ => $"(- {Inner()})"
      };
    }

    private string Block(int depth) => string.Join(' ', Enumerable.Range(0, random.Next(1, 4)).Select(_ => this.Statement(depth)));

    private string Statement(int depth) {
      string[] all = ["this._a", "this._b", "this.c", "g", "v", "mix(this._a, v & M)", "this.plain(this._b)"];
      var target = all[random.Next(5)];
      var loop = $"i{this._loops++}";
      return random.Next(depth == 0 ? 2 : 6) switch {
        0 or 1 => $"{target} = {this.Value(0, all)}{(random.Next(12) == 0 ? "" : " & M")};",
        2 => $"for (let {loop} = 0; {loop} < {random.Next(1, 5)}; ++{loop}) {{ {this.Block(depth - 1)} }}",
        3 => $"{target} = 0n; {(random.Next(4) == 0 ? this.Statement(0) : "")} for (let {loop} = 0; {loop} < {random.Next(6, 10)}; ++{loop}) {{ {target} = ({target} << 8n) | BigInt((n + {loop}) & 255); {(random.Next(4) == 0 ? this.Statement(0) : "")} }}",
        4 => $"{target} = 0n; for (let {loop} = 0; {loop} < {random.Next(6, 10)}; ++{loop}) {target} = {target} | (BigInt((n * {loop}) & 255) << BigInt({(random.Next(2) == 0 ? $"{loop} * 8" : $"72 - {loop} * 8")}));",
        _ => $"if ({target} > {this.Constant()}) {{ {this.Block(depth - 1)} }} else {{ {this.Block(depth - 1)} }}"
      };
    }

  }

}
