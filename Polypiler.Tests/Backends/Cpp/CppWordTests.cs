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
/// The words of 64 bits among the integers of any size (#3626). Every module is run by the interpreter before and after.
/// The C++ is built and run in <c>tests/features/lang/cpp/be-cpp-words.feature</c>, against the values of node.
/// </summary>
[TestFixture]
public sealed class CppWordTests {

  private const string Helpers = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function xor(a, b) { return a ^ b; }
    /** @param {bigint} v @param {int32} n @returns {bigint} */
    function shr(v, n) { return v >> BigInt(n); }
    /** @param {bigint} v @param {int32} n @returns {bigint} */
    function rotr(v, n) { v = v & M; n = n & 63; if (n === 0) return v; return ((v >> BigInt(n)) | (v << BigInt(64 - n))) & M; }
    /** @param {bigint} v @param {int32} n @returns {bigint} */
    function rotl(v, n) { v = v & M; n = n & 63; if (n === 0) return v; return ((v << BigInt(n)) | (v >> BigInt(64 - n))) & M; }

    """;

  private static readonly int[] _numbers = [0, 1, 2, 3, 7, 63, 64, 200];

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Words" };
  }

  private static IrModule F(string body) => Script(Helpers + $"export function f(n) {{ {body} }}");

  private static string Called(IrModule module, params object[] arguments) {
    try {
      return Convert.ToString(module.Globals.Count > 0 ? IrInterpreter.Call(module, "f", arguments) : IrInterpreter.Call(module, "f", arguments, 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException or IrBudgetException or NullReferenceException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  /// <summary>The module with its words, well typed and with the results and traps of before.</summary>
  private static IrModule Same(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var words = CppWords.Run(CppOperatorCalls.RunOfAnySize(module));
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    foreach (var number in _numbers) {
      object[] arguments = [.. module.Functions.Single(function => function.Name == "f").Parameters.Select(parameter => parameter.Type == IrType.F64 ? (object)(double)number : parameter.Type == IrType.U32 ? (uint)number : number)];
      Assert.That(Called(words, arguments), Is.EqualTo(Called(module, arguments)), $"f({number})");
    }

    return words;
  }

  /// <summary>A function that only throws returns a word like its calls do, though no BigInt stands in it: the TypeError of an operator on a BigInt or a Number (#3015).</summary>
  [Test]
  public void AFunctionThatOnlyThrows_ReturnsAWordAsItsCallsDo() {
    var words = Same(F("let v = 1n; if (n > 2) v = 2; v += 1n; return String(v);"));
    var thrower = words.Functions.Single(function => function.Name == "$mixed0");
    Assert.That(thrower.ReturnType, Is.EqualTo(IrType.U64));
  }

  /// <summary>The variables, parameters and results of a type or of arrays of it, as <c>function.name</c>, a result without a name.</summary>
  private static string[] Of(IrModule module, IrType type) => [.. module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Distinct()
    .Where(local => local.Type == type || local.Type == IrType.Array(type)).Select(local => $"{function.Name}.{local.Name}").Concat(function.ReturnType == type ? [function.Name] : []))];

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    // As the command line does: O0062 has seen each function by itself.
    => CppEmitter.Emit(CppEmitter.Legalize(PyIntSpecialization.Run(module).Module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static void Holds(string body, string name, bool isWord) {
    var words = Same(F(body));
    // The frontend holds what it knows to be small in a type of its own, which is neither.
    Assert.That(Of(words, isWord ? IrType.BigInt : IrType.U64), Does.Not.Contain(name), body);
  }

  private const string Hash = """
    const w = new Array(4);
    for (let t = 0; t < 4; t++) { let v = 0n; for (let i = 0; i < 8; i++) v = (v << 8n) | BigInt((n * (t * 8 + i + 1)) & 255); w[t] = v; }
    let a = w[0], e = w[1];
    for (let t = 0; t < 16; t++) { const s = xor(rotr(a, 14), rotl(e, t)); const x = (s + w[t & 3] + shr(e, 7)) & M; a = (x + xor(a, e)) & M; e = xor(e, x); }
    return (a ^ e).toString();
    """;

  [Test]
  public void AHash_ComputesOnWords() {
    var words = Same(F(Hash));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.w", "f.v", "f.a", "f.e", "f.s", "f.x", "rotr", "rotr.v", "rotl", "rotl.v" }));
    Assert.That(words.Functions.Where(function => function.Name is "f" or "rotr" or "rotl").SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
    Assert.That(Text(F(Hash)), Does.Contain("std::rotr(").And.Contain("std::rotl(").And.Contain("std::array<std::uint64_t, 4> w{};"));
  }

  // What is shifted right is read whole: only the values given decide.
  [TestCase("0n", true)]
  [TestCase("0xFFFFFFFFFFFFFFFFn", true)]
  [TestCase("0x10000000000000000n", false)]
  [TestCase("-1n", false)]
  [TestCase("BigInt(n >>> 0)", true)]
  [TestCase("BigInt(n | 0)", false)]
  [TestCase("(BigInt(n) << 70n) & M", true)]
  [TestCase("M & (BigInt(n) - 9n)", true)]
  [TestCase("(BigInt(n >>> 0) * 0xFFFFFFFFn) | 1n", true)]
  [TestCase("BigInt(n >>> 0) * 0x1FFFFFFFFn", false)]
  [TestCase("BigInt(n >>> 0) + 1n", true)]
  [TestCase("(BigInt(n >>> 0) << 32n) ^ 5n", true)]
  [TestCase("BigInt(n >>> 0) << 33n", false)]
  [TestCase("(BigInt(n >>> 0) << 40n) >> 8n", true)]
  [TestCase("BigInt(n >>> 0) - 1n", false)]
  [TestCase("BigInt(n >>> 0) / 3n", true)]
  [TestCase("(BigInt(n) & M) % 1000n", true)]
  [TestCase("BigInt(n) % 1000n", false)]
  [TestCase("n > 2 ? 7n : BigInt(n) & M", true)]
  [TestCase("n > 2 ? 7n : -7n", false)]
  [TestCase("rotr(BigInt(n), 5)", true)]
  [TestCase("(BigInt(n) & M) >> BigInt(n & 63)", true)]
  [TestCase("(BigInt(n) & M) >> BigInt(n)", false)]
  public void AVariable_IsAWordWhereItsValuesAre(string value, bool isWord)
    // The product with n keeps O0062 from knowing the range; the variable is written twice.
    => Holds($"let z = BigInt(n) & M; z = z * 3n & M; let y = {value}; if (n > 7) y = {value}; return (y >> 3n).toString() + z.toString();", "f.y", isWord);

  [TestCase("(z + 1n) & M", true)]
  [TestCase("BigInt.asUintN(64, z * z - 1n)", true)]
  [TestCase("(-z ^ ~z) & M", true)]
  [TestCase("((z << 5n) | 3n) & 0xFFFFn", true)]
  [TestCase("(n > 1 ? z : z * 2n) & M", true)]
  [TestCase("(z << BigInt(n & 63)) & M", true)]
  [TestCase("rotr(z, 3)", true)]
  [TestCase("(z << BigInt(n - 5)) & M", false)]
  [TestCase("(z >> 1n) & M", false)]
  [TestCase("(z / 3n) & M", false)]
  [TestCase("(z % 3n) & M", false)]
  [TestCase("z + 1n", false)]
  [TestCase("(z & 0x1FFFFFFFFFFFFFFFFn)", false)]
  [TestCase("(z > 5n ? 1n : 2n)", false)]
  [TestCase("(z & M) + z", false)]
  public void AVariable_IsAWordWhereItsLowBitsAreRead(string read, bool isWord)
    => Holds($"let z = BigInt(n) * 0x9E3779B97F4A7C15F39Cn; z = z * z - 5n; return ({read}).toString();", "f.z", isWord);

  [TestCase(7, 8, "0n", true)]
  [TestCase(8, 8, "0n", true)]
  [TestCase(9, 8, "0n", false)]
  [TestCase(8, 7, "0n", false)]
  [TestCase(8, 9, "0n", false)]
  [TestCase(8, 8, "1n", false)]
  public void ACountedLoop_GathersAWord(int passes, int count, string first, bool isWord) {
    Holds($"let z = {first}; for (let i = 0; i < {passes}; i++) z = (z << {count}n) | BigInt((n + i) & 255); return (z >> 3n).toString();", "f.z", isWord);
    Holds($"let z = {first}; for (let i = 0; i < {passes}; i++) {{ const b = xor(3n, 5n); z = BigInt((n + i) & 255) + (z << {count}n); if (b > 9n) break; }} return (z >> 3n).toString();", "f.z", isWord);
  }

  /// <summary>What the counter can be bounds the passes, whichever way and by whatever step it goes (#3748).</summary>
  [TestCase("for (let i = 0; i < 8; i += 2) z = (z << 8n) | 1n;")]
  [TestCase("for (let i = 7; i >= 0; i--) z = (z << 8n) | 1n;")]
  [TestCase("for (let i = 0; i < Math.min(8, n); i++) z = (z << 8n) | 1n;")]
  [TestCase("for (let i = 0; i < n && i <= 7; i++) z = (z << 8n) | 1n;")]
  public void ABoundedCounter_GathersAWord(string loop) => Holds($"let z = 0n; {loop} return (z >> 3n).toString();", "f.z", true);

  /// <summary>What is put behind the word may be cut out of another number, or stand in a variable of the same pass (#4815).</summary>
  [TestCase("let y = BigInt(n) & M; for (let i = 0; i < 8; i++) { z = (z << 8n) | (y & 0xFFn); y = y >> 8n; }", true)]
  [TestCase("for (let i = 0; i < 8; i++) { const b = BigInt((n + i) & 255); z = (z << 8n) | b; }", true)]
  [TestCase("for (let i = 0; i < 8; i++) { const at = 8 * (7 - i); z = z | BigInt((n + i) & 255) << BigInt(at); }", true)]
  [TestCase("for (let i = 0; i < 8; i++) { const b = BigInt((n + i) & 511); z = (z << 8n) | b; }", false)]
  [TestCase("for (let i = 0; i < 8; i++) { let b = BigInt((n + i) & 255); if (n > 5) b = BigInt(n) * 1000n; z = (z << 8n) | b; }", false)]
  [TestCase("let b = 5n; for (let i = 0; i < 8; i++) { z = (z << 8n) | b; b = BigInt(n) * 1000n; }", false)]
  public void WhatIsGathered_MayBeAVariableOfThePass(string loop, bool isWord) => Holds($"let z = 0n; {loop} return (z >> 3n).toString();", "f.z", isWord);

  [TestCase("for (let i = 0; i < n; i++) z = (z << 8n) | 1n;")]
  [TestCase("for (let i = 0; i < 8; i++) { z = (z << 8n) | 1n; if (z < 0x10000000000n) i--; }")]
  [TestCase("for (let i = 0; i < 8; i++) { z = (z << 8n) | 1n; z = (z << 8n) | 1n; }")]
  [TestCase("for (let i = 0; i < 8; i++) z = (z << 8n) | z;")]
  [TestCase("for (let i = 0; i < 8; i++) z = (z << 8n) | BigInt(n);")]
  [TestCase("for (let i = 0; i < 18; i += 2) z = (z << 8n) | 1n;")]
  [TestCase("for (let j = 0; j < 2; j++) for (let i = 0; i < 8; i++) z = (z << 8n) | 1n;")]
  [TestCase("if (n > 1) z = 1n << 70n; for (let i = 0; i < 8; i++) z = (z << 8n) | 1n;")]
  [TestCase("let i = 0; while (n > 90 || i < 8) { z = (z << 8n) | 1n; i++; if (i > 20) return ''; }")]
  public void AnyOtherLoop_KeepsTheNumber(string loop) => Holds($"let z = 0n; {loop} return (z >> 3n).toString();", "f.z", false);

  [Test]
  public void ARotation_IsOneByEveryCount() {
    foreach (var count in new[] { 0, 1, 2, 32, 62, 63, 64 }) {
      var words = Same(F($"const z = BigInt(n) * 0x9E3779B97F4A7C15n & M; return (((z >> {count}n) | (z << {64 - count}n)) & M).toString() + rotr(z, {count}).toString() + rotl(z, n).toString();"));
      Assert.That(IrTree.Nodes(words.Functions.Single(function => function.Name == "f").Body).OfType<IrIntrinsic>().Count(node => node.Op is IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight), Is.EqualTo(1), $"{count}");
    }
  }

  [TestCase("(z >> 5n) | (z << 60n)")]
  [TestCase("(z >> 5n) | (y << 59n)")]
  [TestCase("(z >> 5n) | (z >> 59n)")]
  [TestCase("(z >> 5n) ^ (z << 59n)")]
  [TestCase("(z >> BigInt(n & 63)) | (z << BigInt(63 - (n & 63)))")]
  [TestCase("(z >> BigInt(n & 127)) | (z << BigInt(64 - (n & 127)))")]
  public void AnyOtherPairOfShifts_IsNoRotation(string value) {
    var words = Same(F($"const z = BigInt(n) * 0x9E3779B97F4A7C15n & M, y = z ^ 77n; return ((({value}) & M) + y).toString();"));
    Assert.That(words.Functions.Single(function => function.Name == "f") is var f && IrTree.Nodes(f.Body).OfType<IrIntrinsic>().Any(node => node.Op is IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight), Is.False);
  }

  [TestCase("z / y")]
  [TestCase("z % y")]
  [TestCase("z / (y + 1n)")]
  [TestCase("(z / y) & 0xFFFFn")]
  public void AQuotient_IsThatOfWords_AndTrapsByZero(string value) => Same(F($"const z = (BigInt(n) * 0x9E3779B97F4A7C15n) & M, y = (BigInt(n) * 3n) & M; return ({value}).toString();"));

  [TestCase("<"), TestCase("<="), TestCase(">"), TestCase(">="), TestCase("==="), TestCase("!==")]
  public void AComparison_IsOneOfWords(string op) {
    var words = Same(F($"const z = BigInt(n) * 0x9E3779B97F4A7C15n; const a = rotr(z, 3), b = rotr(z, n); return (a {op} b ? 'a' : 'b') + Number(a);"));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.a", "f.b" }));
    Assert.That(IrTree.Nodes(words.Functions.Single(function => function.Name == "f").Body).OfType<IrBinary>().Any(node => node is { Op: >= IrBinaryOp.Equal, Left.Type.IsBigInt: true }), Is.False);
  }

  /// <summary>Who may call a function decides whether its parameter and its result are words.</summary>
  [TestCase("function g(v) { const w = v * 3n; return w & M; }", "g(BigInt(n))", "g.v g", true)]
  [TestCase("export function g(v) { const w = v * 3n; return w & M; }", "g(BigInt(n))", "g.v g", false)]
  [TestCase("function g(v) { const w = v * 3n; return w & M; }", "[BigInt(n)].map(g)[0] + g(5n)", "g.v g", false)]
  [TestCase("function g(v) { const w = v * 3n; return w & M; } const p = [g(5n)];", "g(BigInt(n)) + p[0]", "g.v g", false)]
  public void AFunction_TakesWordsWhereOnlyTheModuleCallsIt(string function, string value, string names, bool isWord) {
    var words = Same(Script(Helpers + "/** @param {bigint} v @returns {bigint} */ " + function + $" export function f(n) {{ return ({value}).toString(); }}"));
    Assert.That(Of(words, isWord ? IrType.U64 : IrType.BigInt), Is.SupersetOf(names.Split(' ').Where(name => name != "g" || isWord)));
  }

  [Test]
  public void AMethodAndAConstructor_KeepTheirTypes() {
    var words = Same(Script(Helpers + """
      class Box { /** @param {bigint} v */ constructor(v) { /** @type {bigint} */ this.v = v & M; } /** @param {bigint} by @returns {bigint} */ add(by) { const sum = this.v + by; return sum & M; } }
      export function f(n) { return new Box(BigInt(n)).add(5n).toString(); }
      """));
    Assert.That(Of(words, IrType.BigInt).Where(name => name.EndsWith(".v", StringComparison.Ordinal) || name.EndsWith(".by", StringComparison.Ordinal)).Count(), Is.EqualTo(2));
    Assert.That(Of(words, IrType.U64).Any(name => name.EndsWith(".sum", StringComparison.Ordinal)), Is.True);
  }

  [TestCase("let z = BigInt(n) & M; const add = () => { z = z * 3n; }; add(); return z.toString();", "f.z")]
  [TestCase("const w = new Array(2); w[0] = 5n; w[1] = 6n; const g = () => w[0]; return (g() + w[1]).toString();", "f.w")]
  [TestCase("const w = new Array(2); w[0] = 5n; w[1] = 6n; const u = w; u[0] = 1n << 70n; return (w[0] + w[1]).toString();", "f.w")]
  [TestCase("const w = new Array(2); w[0] = 5n; w[1] = -6n; return (w[0] + w[1]).toString();", "f.w")]
  public void AVariableOthersSee_KeepsItsType(string body, string name) => Holds(body, name, false);

  [Test]
  public void AnArrayIndexOutside_TrapsAsBefore() {
    var w = L("w", IrType.Array(IrType.BigInt));
    var n = L("n", IrType.I32);
    var module = new IrModule("Words", [Function("f", IrType.BigInt, [n],
      new IrDeclare(w, new IrIntrinsic(IrIntrinsicOp.ArrayOf, w.Type, [new IrBigConst(5), new IrConvert(IrType.BigInt, new IrConvert(IrType.U32, R(n)))])),
      new IrStore(R(w), I(0), Bin(IrBinaryOp.Xor, new IrArrayLoad(R(w), I(1)), new IrConvert(IrType.BigInt, new IrArrayLength(R(w))))),
      new IrReturn(new IrArrayLoad(R(w), R(n))))]);
    Assert.That(Of(Same(module), IrType.BigInt), Is.EqualTo(new[] { "f" }));
  }

  /// <summary>A parameter that is assigned is a variable of its own only where nothing in front of the assignment names it otherwise.</summary>
  [TestCase("v = v & M; v = v + 1n; return v & M;", true)]
  [TestCase("const b = v; v = v & M; return (b + v) & M;", true)]
  [TestCase("if (n > 2) v = v * v; v = v & M; return v >> 3n;", false)]
  [TestCase("const s = () => v; v = v & M; return s() >> 3n;", false)]
  [TestCase("v = v & M; for (let i = 0; i < 3; i++) { v = xor(v, v >> 7n); } return v;", true)]
  public void AParameterThatIsMasked_IsAVariableOfItsOwn(string body, bool isSplit) {
    var words = Same(Script(Helpers + $"/** @param {{bigint}} v @param {{int32}} n @returns {{bigint}} */ function g(v, n) {{ {body} }} export function f(n) {{ return g(BigInt(n) * 0x9E3779B97F4A7C15F39Cn, n).toString(); }}"));
    Assert.That(Of(words, IrType.U64).Contains("g.v_2"), Is.EqualTo(isSplit));
  }

  [Test]
  public void AModuleWithoutArithmeticOfAnySize_IsItself() {
    var module = Script("export function f(n) { return n + 1; }");
    Assert.That(CppWords.Run(module), Is.SameAs(module));
  }

  [Test]
  public void ItIsPartOfO0062_AndDoneOnce() {
    var module = F(Hash);
    Assert.That(CppEmitter.Words.Id, Is.EqualTo(PyIntSpecialization.Id));
    Assert.That(Text(module), Does.Not.Contain("PlyBigInt value"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Contain("std::vector<PlyBigInt> w"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Contain("std::vector<PlyBigInt> w"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0006" } }), Does.Contain("xor_("));
    var calls = CppOperatorCalls.RunOfAnySize(module);
    var once = CppOperatorCalls.WithoutEmptied(calls, CppWords.Run(calls));
    Assert.That(Text(once), Is.EqualTo(Text(module)));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Not.Contain("ply_js_integer"), "the last call of the test is gone with the integer of any size");
  }

  private static readonly IrBigConst _mask = new(ulong.MaxValue);

  private static IrExpr Big(IrExpr value) => new IrConvert(IrType.BigInt, value);

  private static IrBinary Masked(IrExpr value) => Bin(IrBinaryOp.And, value, _mask);

  /// <summary>A variable that an expression assigns, or that a loop over values gives its value, keeps its type.</summary>
  [Test]
  public void AVariableWrittenElsewhere_KeepsItsType() {
    var n = L("n", IrType.I32);
    IrLocal Any(string name) => L(name, IrType.BigInt);
    var (bound, item, element, sum, list) = (Any("bound"), Any("item"), Any("element"), Any("sum"), L("list", IrType.List(IrType.BigInt)));
    var module = new IrModule("Words", [Function("f", IrType.BigInt, [n],
      new IrDeclare(bound, new IrBigConst(1)),
      new IrDeclare(sum, new IrBigConst(0)),
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.BigInt), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), new IrBigConst(-7)])),
      new IrExprStmt(new IrBind(bound, Bin(IrBinaryOp.Subtract, Big(R(n)), new IrBigConst(9)))),
      new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(item))))),
      new IrForEachSequence(element, new IrArraySequence(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.BigInt), [new IrBigConst(-3)])),
        Block(new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(element))))),
      new IrReturn(Bin(IrBinaryOp.Add, R(bound), R(sum))))]);
    Assert.That(Of(Same(module), IrType.U64), Is.Empty);
  }

  /// <summary>What follows the assignment of a parameter reads the new variable, inside a block that is a value and where an expression assigns it too.</summary>
  [Test]
  public void ASplitParameter_IsReadInsideExpressions() {
    var (n, v, taken, k) = (L("n", IrType.I32), L("v", IrType.BigInt), L("v_2", IrType.I32), L("k", IrType.I32));
    var type = IrType.Function(IrType.I32, IrType.I32);
    var g = Function("g", false, IrType.BigInt, [v, taken],
      new IrAssign(v, Masked(R(v))) { Origins = [new Synthetic("O1")] },
      new IrExprStmt(new IrBind(v, Masked(Bin(IrBinaryOp.Multiply, R(v), new IrBigConst(3))))),
      new IrExprStmt(new IrInvoke(IrType.I32, new IrLambda(type, [], [k], [], Block(new IrReturn(R(k)))), [R(taken)])),
      new IrReturn(new IrBlockValue(Block(new IrAssign(v, Masked(Bin(IrBinaryOp.Add, R(v), Big(R(taken)))))), Bin(IrBinaryOp.ShiftRight, R(v), I(3)))));
    var f = Function("f", IrType.BigInt, [n], new IrReturn(new IrCall("g", IrType.BigInt, [Bin(IrBinaryOp.Multiply, Big(R(n)), new IrBigConst(-5)), R(n)])));
    var words = Same(new IrModule("Words", [f, g]));
    Assert.That(words.Functions[1].Locals.Select(local => local.Name), Does.Contain("v_3"));
  }

  /// <summary>A parameter nothing reads is still given a word, and a function of a fixed width is left alone.</summary>
  [Test]
  public void AParameterNothingReads_IsAWord() {
    var words = Same(Script(Helpers + "/** @param {bigint} v @returns {int32} */ function g(v) { return 1; } export function f(n) { return g(BigInt(n) * 3n) + n; }"));
    Assert.That(Of(words, IrType.U64), Does.Contain("g.v"));
  }

  /// <summary>The count of a rotation is read through a function only where that one gives back its argument or throws.</summary>
  [TestCase("", true)]
  [TestCase("equal", false)]
  [TestCase("floor", false)]
  [TestCase("argument", false)]
  [TestCase("compared", false)]
  [TestCase("else", false)]
  [TestCase("returned", false)]
  [TestCase("goes on", false)]
  [TestCase("longer", false)]
  [TestCase("two", false)]
  [TestCase("operand", false)]
  [TestCase("constant", false)]
  public void ACountThroughAFunction_IsReadOnlyThroughATest(string change, bool isRotation) {
    var (n, x, k, number, other) = (L("n", IrType.I32), L("x", IrType.BigInt), L("k", IrType.I32), L("number", IrType.F64), L("other", IrType.F64));
    IrExpr Whole(IrLocal of) => new IrIntrinsic(change == "floor" ? IrIntrinsicOp.Floor : IrIntrinsicOp.Truncate, IrType.F64, [change == "operand" ? new IrUnary(IrUnaryOp.Negate, R(of)) : R(of)]);
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("fraction")]));
    var condition = Bin(change == "equal" ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Whole(change == "argument" ? other : number), change == "constant" ? F64(-1) : R(change == "compared" ? other : number));
    var test = new IrIf(condition, change == "goes on" ? Block(new IrExprStmt(R(number))) : change == "two" ? Block(new IrExprStmt(R(number)), thrown) : Block(thrown), change == "else" ? Block() : null);
    var given = new IrReturn(R(change == "returned" ? other : number));
    var whole = Function("whole", false, IrType.F64, [number, other], change == "longer" ? [new IrExprStmt(R(number)), test, given] : [test, given]);
    // One parameter where the case does not need the other one.
    var isAlone = !new[] { "argument", "compared", "returned" }.Contains(change);
    if (isAlone)
      whole = whole with { Parameters = [number], Locals = [.. whole.Locals.Where(local => local != other)] };
    var rest = new IrConvert(IrType.F64, Bin(IrBinaryOp.Subtract, I(64), R(k)));
    var by = new IrConvert(IrType.I32, new IrCall("whole", IrType.F64, isAlone ? [rest] : [rest, F64(5)]), IrConversion.Trap);
    var f = Function("f", IrType.BigInt, [n],
      new IrDeclare(x, Masked(Bin(IrBinaryOp.Multiply, Big(R(n)), new IrBigConst(0x9E3779B97F4A7C15)))),
      new IrDeclare(k, Bin(IrBinaryOp.And, R(n), I(63))),
      new IrReturn(Masked(Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftRight, R(x), R(k)), Bin(IrBinaryOp.ShiftLeft, R(x), by)))));
    var words = Same(new IrModule("Words", [f, whole]));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.RotateRight }), Is.EqualTo(isRotation));
  }

  /// <summary>Programs drawn at random give what they gave before.</summary>
  [TestCase(0, 10)]
  [TestCase(10, 80, Category = "Slow")]
  [TestCase(80, 150, Category = "Slow")]
  [TestCase(150, 220, Category = "Slow")]
  [TestCase(220, 300, Category = "Slow")]
  public void DrawnPrograms_KeepTheirValues(int first, int end) {
    var (words, imported) = (0, 0);
    // A round of its own seed: one that fails is found again by its number. The frontend cannot type each program.
    for (var round = first; round < end; ++round)
      if (JavaScriptFrontend.Import("Words.mjs", new Drawn(new Random(round)).Module()).Module is { } module) {
        ++imported;
        words += Of(Same(module), IrType.U64).Length;
        _ = Same(PyIntSpecialization.Run(module).Module);
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(words, Is.GreaterThan(end - first), "the programs have too few words");
  }

  /// <summary>A function of three numbers, an array and two helpers in random loops and choices.</summary>
  private sealed class Drawn(Random random) {

    private int _loops;

    public string Module() => Helpers + $$"""
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function pick(a, b) { if (a > b) return {{this.Value(1, "a", "b")}}; return {{this.Value(1, "a", "b")}}; }
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function low(a, b) { let c = a, d = b; c = c * d - {{this.Value(2, "c", "d")}}; d = {{this.Value(2, "c", "d")}}; return (c + d) & M; }
      export function f(n) {
        let x = BigInt(n), y = {{this.Constant()}}, z = {{this.Constant()}};
        const w = new Array(4);
        w[0] = 1n; w[1] = 2n; w[2] = {{this.Constant()}}; w[3] = 4n;
        {{this.Block(3)}}
        return x.toString() + ' ' + y.toString() + ' ' + (z & M).toString() + ' ' + w[0].toString() + ' ' + w[1].toString() + ' ' + w[2].toString() + ' ' + w[3].toString();
      }
      """;

    private string Constant() => random.Next(12) switch { 0 => "-1n", 1 => "0x8000000000000000n", 2 => "0x1FFFFFFFFFFFFFFFFn", 3 => "0n", 4 => "0xFFFFFFFFFFFFFFFFn", _ => random.Next(1, 1 << 30) + "n" };

    private string Value(int depth, params string[] names) {
      string Any() => names[random.Next(names.Length)];
      string Inner() => this.Value(depth + 1, names);
      return random.Next(depth > 3 ? 2 : 17) switch {
        0 => Any(),
        1 => this.Constant(),
        2 or 3 or 4 => $"(({Inner()} {"+-*"[random.Next(3)]} {Inner()}) & M)",
        5 => $"({Inner()} & {Inner()})",
        6 => $"({Inner()} | {Inner()})",
        7 => $"xor({Inner()}, {Inner()})",
        8 => $"{(random.Next(2) == 0 ? "rotr" : "rotl")}({Inner()} & M, {random.Next(70)})",
        9 => $"({Inner()} >> {random.Next(70)}n)",
        10 => $"(({Inner()} << {random.Next(70)}n) & M)",
        11 => $"((~{Inner()}) & 0xFFFFn)",
        12 => $"({Inner()} {(random.Next(2) == 0 ? "/" : "%")} {random.Next(1, 99)}n)",
        13 => $"({Inner()} {(random.Next(2) == 0 ? "<" : "===")} {Inner()} ? {Any()} : {this.Constant()})",
        14 or 15 => $"(({Inner()} >> {random.Next(70)}n) & {(random.Next(2) == 0 ? "0xFFn" : "0xFFFFFFFFn")})",
        _ => $"(- {Inner()})"
      };
    }

    private string Block(int depth) => string.Join('\n', Enumerable.Range(0, random.Next(1, 4)).Select(_ => this.Statement(depth)));

    private string Statement(int depth) {
      var target = "xyz"[random.Next(3)];
      string[] all = ["x", "y", "z", $"w[{random.Next(4)}]", "pick(x & M, z & M)", "low(x * z, y - z)"];
      var loop = $"i{this._loops++}";
      return random.Next(depth == 0 ? 4 : 8) switch {
        0 or 1 => $"{target} = {this.Value(0, all)} & M;",
        2 => $"{target} = {this.Value(1, all)} & 0xFFFFFFFFFFFFFFFFFFFFn;",
        3 => $"w[{random.Next(4)}] = {this.Value(1, all)} & {(random.Next(8) == 0 ? "0xFFFFFFFFFFFFFFFFFn" : "M")};",
        4 => $"for (let {loop} = 0; {loop} < {random.Next(1, 6)}; {loop}++) {{ {this.Block(depth - 1)} }}",
        5 => $"{target} = 0n; for (let {loop} = 0; {loop} < {random.Next(5, 10)}; {loop}++) {{ {target} = ({target} << 8n) | BigInt((n + {loop}) & 255); {(random.Next(3) == 0 ? this.Block(depth - 1) : "")} }}",
        6 => $"if ({target} {(random.Next(2) == 0 ? ">" : "!==")} {this.Constant()}) {{ {this.Block(depth - 1)} }} else {{ {this.Block(depth - 1)} }}",
        _ => $"switch (n) {{ case 1: {this.Block(depth - 1)} break; case 2: {this.Block(depth - 1)} break; default: {this.Block(depth - 1)} }}"
      };
    }

  }

}
