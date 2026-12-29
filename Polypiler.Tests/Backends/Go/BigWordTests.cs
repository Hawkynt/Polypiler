using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The words of 64 bits among the integers of any size (#3924). Every module is run by the interpreter before and after.
/// The Go is built and run in <c>tests/features/lang/go/be-go-big-words.feature</c>, against the values of node.
/// </summary>
[TestFixture]
public sealed partial class BigWordTests {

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
    var words = GoBigWords.Run(GoOperatorCalls.RunOfAnySize(module));
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    foreach (var number in _numbers) {
      object[] arguments = [.. module.Functions.Single(function => function.Name == "f").Parameters.Select(parameter => parameter.Type == IrType.F64 ? (object)(double)number : parameter.Type == IrType.U32 ? (uint)number : number)];
      Assert.That(Called(words, arguments), Is.EqualTo(Called(module, arguments)), $"f({number})");
    }

    return words;
  }

  /// <summary>The variables, parameters and results of a type or of arrays of it, as <c>function.name</c>, a result without a name.</summary>
  private static string[] Of(IrModule module, IrType type) => [.. module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Distinct()
    .Where(local => local.Type == type || local.Type == IrType.Array(type)).Select(local => $"{function.Name}.{local.Name}").Concat(function.ReturnType == type ? [function.Name] : []))];

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    // As the command line does: O0062 has seen each function by itself.
    => GoEmitter.Emit(GoEmitter.Legalize(PyIntSpecialization.Run(module).Module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, passes: passes), GoProfile.Default).Single(file => file.Path == "words.go").Content;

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
    Assert.That(Text(F(Hash)), Does.Contain("bits.RotateLeft64(v, -int(").And.Contain("bits.RotateLeft64(v, int(").And.Contain("w := make([]uint64, 4)").And.Not.Contain("SetUint64(plyBigLow("));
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

  /// <summary>What a pass adds may have a name, and come from a function of one operator (#4330).</summary>
  [TestCase("const b = (n + i) & 255; z = (z << 8n) | BigInt(b);", 8, true)]
  [TestCase("const b = (n + i) & 255; z = (z << 8n) | BigInt(b);", 9, false)]
  [TestCase("const b = (n + i) & 511; z = (z << 8n) | BigInt(b);", 8, false)]
  [TestCase("const b = (n + i) & 511; z = (z << 9n) | BigInt(b);", 7, true)]
  [TestCase("const b = (n + i) & 255, c = b; z = BigInt(c) + (z << 8n);", 8, true)]
  [TestCase("const b = and(n + i, 255); z = (z << 8n) | BigInt(b);", 8, true)]
  [TestCase("z = (z << 8n) | BigInt(and(n + i, 255));", 8, true)]
  [TestCase("z = (z << 8n) | BigInt(and(n + i, 256));", 8, false)]
  [TestCase("z = (z << 8n) | BigInt(twice(n + i, 255));", 8, false)]
  [TestCase("let b = (n + i) & 255; if (n > 7) b = n | 0; z = (z << 8n) | BigInt(b >>> 0);", 8, false)]
  [TestCase("const b = (n + i) | 0; z = (z << 8n) | BigInt(b >>> 0);", 8, false)]
  public void ACountedLoop_GathersWhatHasAName(string body, int passes, bool isWord) {
    const string Functions = """
      /** @param {int32} a @param {int32} b @returns {int32} */
      function and(a, b) { return a & b; }
      /** @param {int32} a @param {int32} b @returns {int32} */
      function twice(a, b) { return and(a, b) + and(a, b); }

      """;
    var words = Same(Script(Helpers + Functions + $"/** @param {{int32}} n */ export function f(n) {{ let z = 0n; for (let i = 0; i < {passes}; i++) {{ {body} }} return (z >> 3n).toString(); }}"));
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord));
  }

  [TestCase("for (let i = 0; i < n; i++) z = (z << 8n) | 1n;")]
  [TestCase("for (let i = 0; i < 8; i++) { z = (z << 8n) | 1n; if (z < 0x10000000000n) i--; }")]
  [TestCase("for (let i = 0; i < 8; i++) { z = (z << 8n) | 1n; z = (z << 8n) | 1n; }")]
  [TestCase("for (let i = 0; i < 8; i++) z = (z << 8n) | z;")]
  [TestCase("for (let i = 0; i < 8; i++) z = (z << 8n) | BigInt(n);")]
  [TestCase("for (let i = 0; i < 8; i += 2) z = (z << 8n) | 1n;")]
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

  /// <summary>A parameter that is assigned is a variable of its own from there on, but for one a lambda reads; where both are words it is one again.</summary>
  [TestCase("v = v & M; v = v + 1n; return v & M;", true)]
  [TestCase("const b = v; v = v & M; return (b + v) & M;", true)]
  [TestCase("const s = () => v; v = v & M; return s() >> 3n;", false)]
  [TestCase("v = v & M; for (let i = 0; i < 3; i++) { v = xor(v, v >> 7n); } return v;", true)]
  public void AParameterThatIsMasked_IsAVariableOfItsOwn(string body, bool isSplit) {
    var words = Same(Script(Helpers + $"/** @param {{bigint}} v @param {{int32}} n @returns {{bigint}} */ function g(v, n) {{ {body} }} export function f(n) {{ return g(BigInt(n) * 0x9E3779B97F4A7C15F39Cn, n).toString(); }}"));
    Assert.That(Of(words, IrType.U64).Contains("g.v"), Is.EqualTo(isSplit));
    // One variable again where both are words.
    Assert.That(words.Functions.SelectMany(function => function.Locals).Any(local => local.Name.Contains('$')), Is.False);
  }

  [Test]
  public void AModuleWithoutArithmeticOfAnySize_IsItself() {
    var module = Script("export function f(n) { return n + 1; }");
    Assert.That(GoBigWords.Run(module), Is.SameAs(module));
  }

  [Test]
  public void ItIsPartOfO0062_AndDoneOnce() {
    var module = F(Hash);
    Assert.That(GoEmitter.BigWords.Id, Is.EqualTo(PyIntSpecialization.Id));
    Assert.That(Text(module), Does.Contain("w := make([]uint64, 4)"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Contain("w := plyNewBigs(int(4))"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Contain("w := plyNewBigs(int(4))"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0006" } }), Does.Contain("xor(a, e)"));
    var once = GoBigWords.Run(GoOperatorCalls.RunOfAnySize(module));
    Assert.That(IrPrinter.Print(GoBigWords.Run(once)), Is.EqualTo(IrPrinter.Print(once)));
  }

  private static IrFunction Own(string name, IrType type, IrLocal[] parameters, params IrStmt[] body) => Function(name, type, parameters, body) with { IsPublic = false };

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
    var (n, v, taken, k) = (L("n", IrType.I32), L("v", IrType.BigInt), L("v$2", IrType.I32), L("k", IrType.I32));
    var type = IrType.Function(IrType.I32, IrType.I32);
    var g = Own("g", IrType.BigInt, [v, taken],
      new IrAssign(v, Masked(R(v))) { Origins = [new Synthetic("O1")] },
      new IrExprStmt(new IrBind(v, Masked(Bin(IrBinaryOp.Multiply, R(v), new IrBigConst(3))))),
      new IrExprStmt(new IrInvoke(IrType.I32, new IrLambda(type, [], [k], [], Block(new IrReturn(R(k)))), [R(taken)])),
      new IrReturn(new IrBlockValue(Block(new IrAssign(v, Masked(Bin(IrBinaryOp.Add, R(v), Big(R(taken)))))), Bin(IrBinaryOp.ShiftRight, R(v), I(3)))));
    var f = Function("f", IrType.BigInt, [n], new IrReturn(new IrCall("g", IrType.BigInt, [Bin(IrBinaryOp.Multiply, Big(R(n)), new IrBigConst(-5)), R(n)])));
    var words = Same(new IrModule("Words", [f, g]));
    Assert.That(Of(words, IrType.U64), Does.Contain("g.v"));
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
    var whole = Own("whole", IrType.F64, [number, other], change == "longer" ? [new IrExprStmt(R(number)), test, given] : [test, given]);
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

  /// <summary>Arrays and lists that may be one object hold one type, wherever they go.</summary>
  [TestCase("const w = [BigInt(n) * 3n, 7n]; const u = w; u[1] = u[0] - 1n; return (w[1] & M).toString();", "f.w f.u", true)]
  [TestCase("const w = [BigInt(n) * 3n, 7n]; const u = n > 1 ? w : [1n, 2n]; return (u[1] & M).toString() + (w[0] & 7n).toString();", "f.w f.u", true)]
  [TestCase("const w = [BigInt(n) * 3n, 7n]; const u = n > 1 ? w : [1n, 2n]; return (u[1] >> 1n).toString() + (w[0] & 7n).toString();", "f.w f.u", false)]
  [TestCase("const w = [[BigInt(n) * 3n], [7n]]; w[1][0] = w[0][0] + 1n; return (w[1][0] & M).toString();", "f.w", true)]
  [TestCase("const w = [[BigInt(n) * 3n], [7n]]; w[1] = [-5n]; return (w[1][0] >> 1n).toString() + w.length;", "f.w", false)]
  [TestCase("const w = []; for (let i = 0; i < 4; i++) w.push(BigInt((n + i) & 255) << 56n); return (w[3] >> 57n).toString() + w.length;", "f.w", true)]
  [TestCase("const w = []; w.push(1n); w.push(BigInt(n) - 9n); return (w[1] >> 1n).toString();", "f.w", false)]
  [TestCase("const w = [1n, 2n].slice(); w[0] = BigInt(n); let s = 0n; for (const v of w) s = (s + v) & M; return s.toString();", "f.s", true)]
  [TestCase("const w = [5n, BigInt(n) & M]; let s = 0n; for (const v of w) s = xor(s, v >> 1n); return s.toString();", "f.w f.v f.s", true)]
  public void Arrays_ThatMayBeOne_HoldOneType(string body, string names, bool isWord) {
    var words = Same(F(body));
    Assert.That(Of(words, isWord ? IrType.U64 : IrType.BigInt), Is.SupersetOf(names.Split(' ').Where(name => HasList(words, name, isWord))));

    // A name the frontend gave a nested array or a list is looked for by its type.
    static bool HasList(IrModule module, string name, bool isWord) => module.Functions[0].Locals.Any(local => $"f.{local.Name}" == name && Innermost(local.Type) == (isWord ? IrType.U64 : IrType.BigInt) && (local.Type.Element is null || local.Type.IsArray && local.Type.Element == Innermost(local.Type))) || module.Functions.Single(function => function.Name == "f").Locals.Where(local => $"f.{local.Name}" == name).All(local => Innermost(local.Type) != (isWord ? IrType.U64 : IrType.BigInt));
    static IrType Innermost(IrType type) => type.Element is { } element ? Innermost(element) : type;
  }

  /// <summary>A public function keeps its signature; the module calls a copy that takes words.</summary>
  [Test]
  public void APublicFunction_HasACopyForTheModule() {
    var words = Same(Script(Helpers + """
      /** @param {bigint} v @returns {bigint} */
      export function step(v) { v = v & M; return xor(v, v >> 7n); }
      /** @param {bigint[]} w */
      export function mix(w) { w[0] = step(w[0] + w[1]); }
      /** @param {bigint[]} w @returns {bigint} */
      export function twice(w) { mix(w); mix(w); return w[0]; }
      export function f(n) { const w = [BigInt(n) * 0x9E3779B97F4A7C15n, 3n]; mix(w); return (twice(w) & M).toString() + (w[0] & M).toString(); }
      """));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.w", "mix$words.w", "twice$words.w", "twice$words", "step$words.v", "step$words" }));
    Assert.That(Of(words, IrType.BigInt), Is.SupersetOf(new[] { "mix.w", "twice.w", "twice", "step.v", "step" }));
    Assert.That(words.Functions.Where(function => function.Name.Contains('$')).Any(function => function.IsPublic), Is.False);
    Assert.That(Text(words), Does.Contain("func Mix(w []*big.Int)").And.Contain("func mixWords(w []uint64)"));
  }

  /// <summary>A copy that would hold no word is not made.</summary>
  [Test]
  public void APublicFunction_OfWholeNumbers_HasNoCopy() {
    var words = Same(Script(Helpers + "/** @param {bigint} v @returns {bigint} */ export function half(v) { return v / 2n; } export function f(n) { return half(BigInt(n) - 5n).toString(); }"));
    Assert.That(words.Functions.Select(function => function.Name), Has.None.EndsWith("$words"));
  }

  /// <summary>A private method takes words, a public one keeps its signature and has a copy that does (#3979).</summary>
  [Test]
  public void AMethod_TakesWordsWhereNobodyElseCallsIt() {
    var words = Same(Script(Helpers + """
      class Box {
        /** @param {bigint} v @returns {bigint} */
        #turn(v) { return rotl(v + 5n, 9); }
        /** @param {bigint} v @returns {bigint} */
        turn(v) { return this.#turn(v); }
      }
      export function f(n) { return new Box().turn(BigInt(n)).toString(); }
      """));
    Assert.That(Of(words, IrType.U64).Count(name => name.EndsWith(".v", StringComparison.Ordinal) && name.Contains("urn", StringComparison.Ordinal)), Is.EqualTo(2), "the private one and the copy of the public one");
    Assert.That(Of(words, IrType.BigInt).Count(name => name.EndsWith(".v", StringComparison.Ordinal) && name.Contains("urn", StringComparison.Ordinal)), Is.EqualTo(1));
  }

  private static IrModule Kept(params IrStmt[] body) {
    var n = L("n", IrType.I32);
    return Same(new IrModule("Words", [Function("f", IrType.BigInt, [n], body)]));
  }

  private static readonly IrLocal _words = L("w", IrType.Array(IrType.BigInt));
  private static readonly IrLocal _count = L("n", IrType.I32);

  private static IrDeclare Three() => new(_words, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _words.Type, [Masked(Big(R(_count))), new IrBigConst(5), new IrBigConst(9)]));

  /// <summary>What makes, tests and copies an array of words does so with words.</summary>
  [Test]
  public void AnArray_IsMadeAndCopiedWithWords() {
    var (other, list, back) = (L("u", _words.Type), L("list", IrType.List(IrType.BigInt)), L("b", _words.Type));
    var words = Kept(Three(), new IrDeclare(other, new IrNewArray(other.Type, I(3))),
      new IrStore(R(other), I(1), Masked(Bin(IrBinaryOp.Multiply, Big(R(_count)), new IrBigConst(-7)))),
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListFromArray, list.Type, [R(other)])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), new IrArrayLoad(R(_words), I(0))])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(list), I(0), new IrBigConst(4)])),
      new IrDeclare(back, new IrCollection(IrCollectionOp.ListCopyToArray, back.Type, [R(list)])),
      new IrIf(new IrIsNull(R(back)), Block(new IrAssign(back, new IrNull(back.Type))), null),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, Bin(IrBinaryOp.Xor, new IrArrayLoad(R(back), I(1)), new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), I(3)])), I(2))));
    Assert.That(words.Functions[0].Locals.Any(local => local.Type.IsBigInt || local.Type.Element?.IsBigInt == true), Is.False);
  }

  /// <summary>What the pass does not follow keeps its numbers: a list searched for one, an element stepped, an array compared as an object.</summary>
  [Test]
  public void AnArrayUsedOtherwise_KeepsItsNumbers() {
    var list = L("list", IrType.List(IrType.BigInt));
    var words = Kept(Three(), new IrDeclare(list, new IrCollection(IrCollectionOp.ListFromArray, list.Type, [R(_words)])),
      new IrIf(new IrCollection(IrCollectionOp.ListContains, IrType.Bool, [R(list), new IrBigConst(5)]), Block(new IrStore(R(_words), I(0), new IrBigConst(1))), null),
      new IrReturn(new IrArrayLoad(R(_words), I(0))));
    Assert.That(Of(words, IrType.U64), Is.Empty);
  }

  /// <summary>A block that is a value, and a variable an expression assigns, compute on words.</summary>
  [Test]
  public void ABlockValue_IsAWord() {
    var (x, t) = (L("x", IrType.BigInt), L("t", IrType.BigInt));
    var words = Kept(new IrDeclare(t, new IrBigConst(0)), new IrDeclare(x, new IrBlockValue(Block(new IrAssign(t, Masked(Bin(IrBinaryOp.Multiply, Big(R(_count)), new IrBigConst(77))))), Bin(IrBinaryOp.Xor, R(t), new IrBigConst(3)))),
      new IrExprStmt(new IrBind(t, Masked(Bin(IrBinaryOp.Add, R(x), R(t))))),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrBlockValue(Block(new IrAssign(x, R(t))), R(x)), I(1))));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.x", "f.t" }));
  }

  /// <summary>The range analysis knows a count the types do not.</summary>
  [TestCase("i * 8", 8, true)]
  [TestCase("i * 9", 8, true)]
  [TestCase("i * 8", 9, false)]
  [TestCase("56 - i * 8", 8, true)]
  [TestCase("55 - i * 8", 8, false)]
  public void ACountInALoop_IsKnownByItsRange(string count, int passes, bool isKnown) {
    var words = Same(F($"let z = BigInt(n) * 0x9E3779B97F4A7C15n & M, s = 0; for (let i = 0; i < {passes}; i++) s = s + Number((z >> BigInt({count})) & 255n); return s;"));
    Assert.That(words.Functions.Single(function => function.Name == "f") is var f && IrTree.Nodes(f.Body).Any(node => node is IrBinary { Op: IrBinaryOp.ShiftRight, Type.IsBigInt: true }), Is.EqualTo(!isKnown));
  }

  /// <summary><c>v &lt;&lt; n | v &gt;&gt; 64 - n</c> of a word <c>v</c>, or the other way round, with the counts given (#4307).</summary>
  private static IrModule Rotated(IrBinaryOp half, IrExpr first, IrExpr rest, int most = 63) {
    var (v, n) = (L("v", IrType.U64), L("n", IrType.I32));
    IrExpr Now(IrExpr count) => count is IrLocalRef { Local.Name: "n" } ? R(n) : IrTree.Operands(count) is { Count: > 0 } operands ? IrTree.With(count, [.. operands.Select(Now)]) : count;
    var opposite = half == IrBinaryOp.ShiftLeft ? IrBinaryOp.ShiftRight : IrBinaryOp.ShiftLeft;
    return new IrModule("Words", [Function("f", IrType.U64, [n],
      new IrDeclare(v, Bin(IrBinaryOp.Multiply, new IrConvert(IrType.U64, R(n)), C(IrType.U64, unchecked((long)0x9E3779B97F4A7C15)))),
      new IrAssign(n, Bin(IrBinaryOp.And, R(n), I(most))),
      new IrReturn(new IrConvert(IrType.U64, Bin(IrBinaryOp.Or, Bin(half, new IrConvert(IrType.BigInt, R(v)), Now(first)), Bin(opposite, new IrConvert(IrType.BigInt, R(v)), Now(rest)))))), Whole()]);
  }

  private static readonly IrLocal _turned = L("n", IrType.I32);

  /// <summary>The test for an integer where every caller hands it one.</summary>
  private static IrFunction Whole() {
    var number = L("v", IrType.I64);
    return Function("whole", IrType.I64, [number], new IrReturn(R(number))) with { IsPublic = false };
  }

  /// <summary><c>BigInt(from - n)</c> as a count.</summary>
  private static IrConvert Rest(int from, bool isFloat = true, bool isTested = false) {
    IrExpr difference = Bin(IrBinaryOp.Subtract, C(IrType.I64, from), new IrConvert(IrType.I64, R(_turned)));
    if (isTested)
      difference = new IrCall("whole", IrType.I64, [difference]);
    return new(IrType.I32, new IrConvert(IrType.BigInt, isFloat ? new IrConvert(IrType.F64, difference) : difference, IrConversion.Trap), IrConversion.Trap);
  }

  [TestCase(IrBinaryOp.ShiftLeft, IrIntrinsicOp.RotateLeft)]
  [TestCase(IrBinaryOp.ShiftRight, IrIntrinsicOp.RotateRight)]
  public void ARotationWhoseRestWasANumber_IsOne(IrBinaryOp half, IrIntrinsicOp rotation) {
    foreach (var rest in new[] { Rest(64), Rest(64, false), Rest(64, true, true) }) {
      var words = Same(Rotated(half, R(_turned), rest));
      Assert.That(IrTree.Nodes(words.Functions[0].Body).OfType<IrIntrinsic>().Select(node => node.Op), Is.EqualTo(new[] { rotation }));
      Assert.That(IrTree.Nodes(words.Functions[0].Body).Where(node => node.Type.IsBigInt), Is.Empty);
    }
  }

  [Test]
  public void TwoShiftsThatDoNotCompleteAWord_AreNoRotation() {
    foreach (var module in new[] { Rotated(IrBinaryOp.ShiftLeft, R(_turned), Rest(63)), Rotated(IrBinaryOp.ShiftLeft, R(_turned), Rest(64), 127), Rotated(IrBinaryOp.ShiftLeft, I(3), Rest(64)) })
      Assert.That(IrTree.Nodes(Same(module).Functions[0].Body).OfType<IrIntrinsic>(), Is.Empty);
  }

  /// <summary>The count that went through a <c>number</c> and an integer of any size is the integer it was, with the check against <c>i32</c> it had (#4307).</summary>
  [Test]
  public void ACountThatWasANumber_IsTheIntegerItWas() {
    var words = Same(Rotated(IrBinaryOp.ShiftLeft, R(_turned), Rest(63)));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Where(node => node.Type == IrType.F64), Is.Empty);
    var (x, n) = (L("x", IrType.U64), L("n", IrType.I32));
    var wide = new IrConvert(IrType.I32, new IrConvert(IrType.BigInt, Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I64, R(n)), C(IrType.I64, 1L << 30))), IrConversion.Trap);
    var checkedCount = Same(new IrModule("Words", [Function("f", IrType.U64, [n], new IrDeclare(x, new IrConvert(IrType.U64, R(n))), new IrReturn(new IrConvert(IrType.U64, Bin(IrBinaryOp.ShiftRight, new IrConvert(IrType.BigInt, R(x)), wide))))]));
    Assert.That(IrTree.Nodes(checkedCount.Functions[0].Body).OfType<IrConvert>().Count(node => node is { Contract: IrConversion.Trap, Type.Kind: IrTypeKind.I32, Operand.Type.Kind: IrTypeKind.I64 }), Is.EqualTo(1));
  }

  /// <summary>A shift of a word by a count that may be 64 or more reads its low bits off a word.</summary>
  [TestCase("(BigInt(n >>> 0) * 0x9E3779B9n << BigInt(n & 127)) & M", "plyShl64", TestName = "Low bits: a shift to the left")]
  [TestCase("((BigInt(n >>> 0) * 0x9E3779B9n) >> BigInt(n & 127)) & M", "plyShr64", TestName = "Low bits: a shift to the right")]
  [TestCase("((BigInt(n >>> 0) * 0x9E3779B9n) >> BigInt(n & 64)) & M", "plyShr64", TestName = "Low bits: a count of 64 at most")]
  public void AShiftBeyondAWord_ReadsLowBits(string value, string helper) {
    var module = F($"return ({value}).toString();");
    Same(module);
    Assert.That(Text(module), Does.Contain(helper + "(").And.Not.Contain("plyBigLsh").And.Not.Contain("plyBigRsh"));
  }

  /// <summary>A test of the whole module leaves out what nothing calls any more, and nothing else.</summary>
  [Test]
  public void AnOperatorNothingCallsAnyMore_IsLeftOut() {
    Assert.That(Text(F("return (xor(BigInt(n) & M, 5n) & M).toString();")), Does.Not.Contain("func xor(").And.Contain("func shr("), "nothing called shr before");
    var module = F("return n;");
    Assert.That(GoBigWords.WithoutEmptied(module, module), Is.SameAs(module));
  }

  private static IrExpr Drawn64() => Bin(IrBinaryOp.Multiply, Big(R(_count)), new IrBigConst(0x9E3779B97F4A7C15));

  /// <summary>A loop gathers a word by every step and every test that count its passes, and by no other.</summary>
  [TestCase("up", IrBinaryOp.Less, 0, 8, true)]
  [TestCase("up", IrBinaryOp.LessOrEqual, 0, 7, true)]
  [TestCase("up", IrBinaryOp.LessOrEqual, 0, 8, false)]
  [TestCase("down", IrBinaryOp.Greater, 8, 0, true)]
  [TestCase("down", IrBinaryOp.GreaterOrEqual, 7, 0, true)]
  [TestCase("down", IrBinaryOp.GreaterOrEqual, 8, 0, false)]
  [TestCase("up", IrBinaryOp.NotEqual, 0, 8, false)]
  [TestCase("add", IrBinaryOp.Less, 0, 8, true)]
  [TestCase("add checked", IrBinaryOp.Less, 0, 8, true)]
  [TestCase("add minus", IrBinaryOp.Greater, 8, 0, true)]
  [TestCase("subtract", IrBinaryOp.Greater, 8, 0, true)]
  [TestCase("subtract checked", IrBinaryOp.Greater, 8, 0, true)]
  [TestCase("or", IrBinaryOp.Less, 0, 1, false)]
  [TestCase("two", IrBinaryOp.Less, 0, 8, false)]
  [TestCase("other read", IrBinaryOp.Less, 0, 1, false)]
  [TestCase("other stepped", IrBinaryOp.Less, 0, 0, false)]
  [TestCase("other written", IrBinaryOp.Less, 0, 0, false)]
  [TestCase("declared", IrBinaryOp.Less, 0, 0, false)]
  public void TheStepOfALoop_CountsItsPasses(string step, IrBinaryOp test, int first, int limit, bool isWord) {
    var (z, i, j) = (L("z", IrType.BigInt), L("i", IrType.I32), L("j", IrType.I32));
    IrStmt Steps(IrLocal target, bool isUp) => new IrExprStmt(new IrStep(R(target), isUp, true, false));
    IrStmt Sets(IrLocal target, IrBinaryOp op, IrLocal read, long by) => new IrAssign(target, Bin(op, R(read), I(by)));
    var stepped = step switch {
      "up" => Steps(i, true),
      "down" => Steps(i, false),
      "add" => Sets(i, IrBinaryOp.Add, i, 1),
      "add checked" => Sets(i, IrBinaryOp.AddChecked, i, 1),
      "add minus" => Sets(i, IrBinaryOp.Add, i, -1),
      "subtract" => Sets(i, IrBinaryOp.Subtract, i, 1),
      "subtract checked" => Sets(i, IrBinaryOp.SubtractChecked, i, 1),
      "or" => Sets(i, IrBinaryOp.Or, i, 1),
      "two" => Sets(i, IrBinaryOp.Add, i, 2),
      "other read" => Sets(i, IrBinaryOp.Add, j, 1),
      "other stepped" => Steps(j, true),
      "other written" => Sets(j, IrBinaryOp.Add, i, 1),
      _ => new IrExprStmt(R(i))
    };
    var gathered = new IrAssign(z, Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, R(z), I(8)), Big(Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add, R(_count), I(77)), I(255)))));
    foreach (var isFor in new[] { true, false }) {
      IrStmt loop = isFor ? new IrFor(Bin(test, R(i), I(limit)), Block(gathered), Block(stepped)) : new IrWhile(Bin(test, R(i), I(limit)), Block(gathered, stepped));
      var words = Kept(new IrDeclare(z, null), new IrDeclare(i, I(first)), new IrDeclare(j, I(0)), loop, new IrReturn(Bin(IrBinaryOp.ShiftRight, R(z), I(3))));
      Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord), isFor ? "for" : "while");
    }
  }

  /// <summary>A <c>continue</c> of the loop itself leaves out the step behind the body; one of a loop inside does not.</summary>
  [TestCase("own", false)]
  [TestCase("block", false)]
  [TestCase("inner", true)]
  public void AContinue_LeavesOutTheStep(string where, bool isWord) {
    var (z, i) = (L("z", IrType.BigInt), L("i", IrType.I32));
    var never = Bin(IrBinaryOp.Greater, R(i), I(100));
    IrStmt part = where switch {
      "own" => new IrIf(never, Block(new IrContinue()), null),
      "block" => Block(new IrIf(never, Block(new IrContinue()), null)),
      _ => new IrWhile(never, Block(new IrContinue()))
    };
    var words = Kept(new IrDeclare(z, new IrBigConst(0)), new IrDeclare(i, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(i), I(8)), Block(part, new IrAssign(z, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.ShiftLeft, R(z), I(8)), Big(Bin(IrBinaryOp.And, R(_count), I(255))))), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1))))),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, R(z), I(3))));
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord));
  }

  /// <summary>The interval of a count: masks of either sign, conversions, and whole numbers held in floats.</summary>
  [TestCase("mask right", true)]
  [TestCase("mask left", true)]
  [TestCase("masks", true)]
  [TestCase("signed", false)]
  [TestCase("wide", true)]
  [TestCase("narrow", false)]
  [TestCase("sum", true)]
  [TestCase("product", true)]
  [TestCase("large", false)]
  [TestCase("inexact", false)]
  [TestCase("fraction", false)]
  [TestCase("length", false)]
  [TestCase("constant", true)]
  public void ACount_IsKnownByWhatMakesIt(string kind, bool isKnown) {
    var x = L("x", IrType.BigInt);
    IrExpr Float(IrExpr value) => new IrConvert(IrType.F64, value);
    IrExpr Whole(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Trap);
    var small = Bin(IrBinaryOp.And, R(_count), I(15));
    var huge = new IrConvert(IrType.F64, new IrConvert(IrType.I64, R(_count)));
    IrExpr count = kind switch {
      "mask right" => Bin(IrBinaryOp.And, Bin(IrBinaryOp.Multiply, R(_count), I(-3)), I(31)),
      "mask left" => Bin(IrBinaryOp.And, I(31), Bin(IrBinaryOp.Multiply, R(_count), I(-3))),
      "masks" => Bin(IrBinaryOp.And, Bin(IrBinaryOp.And, R(_count), I(31)), I(7)),
      "signed" => Bin(IrBinaryOp.And, R(_count), I(-2)),
      "wide" => new IrConvert(IrType.I32, new IrConvert(IrType.I64, small)),
      "narrow" => new IrConvert(IrType.I32, new IrConvert(IrType.I8, R(_count))),
      "sum" => Whole(Bin(IrBinaryOp.Add, Float(small), F64(3))),
      "product" => Whole(Bin(IrBinaryOp.Multiply, Float(small), F64(4))),
      "large" => Whole(Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.Multiply, huge, F64(1)), F64(0))),
      "inexact" => Whole(Bin(IrBinaryOp.Multiply, new IrConvert(IrType.F64, new IrConvert(IrType.U64, R(_count))), F64(1))),
      "fraction" => Whole(Bin(IrBinaryOp.Multiply, Float(small), F64(0.5))),
      "length" => new IrArrayLength(R(_words)),
      _ => new IrConvert(IrType.I32, new IrConvert(IrType.I64, I(9)))
    };
    var words = Kept(Three(), new IrDeclare(x, Masked(Drawn64())), new IrReturn(Bin(IrBinaryOp.Xor, Bin(IrBinaryOp.ShiftRight, R(x), count), Bin(IrBinaryOp.ShiftRight, new IrArrayLoad(R(_words), I(0)), I(1)))));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => node is IrBinary { Op: IrBinaryOp.ShiftRight, Type.IsBigInt: true }), Is.EqualTo(!isKnown));
  }

  /// <summary>An element a reference is bound to keeps the numbers.</summary>
  [Test]
  public void AnElementBoundToAReference_KeepsItsNumbers() {
    var by = L("by", IrType.BigInt) with { Mode = IrLocalMode.Ref };
    var set = Own("set", IrType.Void, [by], new IrRefStore(by, new IrBigConst(-3)));
    var element = new IrArrayLoad(R(_words), I(0));
    var f = Function("f", IrType.BigInt, [_count], Three(), new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(element)])), new IrReturn(Bin(IrBinaryOp.ShiftRight, element, I(1))));
    Assert.That(Of(Same(new IrModule("Words", [f, set])), IrType.U64), Is.Empty);
  }

  /// <summary>The masks that cut nothing off a word: on either side, in a variable, converted.</summary>
  [TestCase("left"), TestCase("right"), TestCase("converted"), TestCase("variable")]
  public void AFullMask_IsNotWritten(string kind) {
    var (x, m) = (L("x", IrType.BigInt), L("m", IrType.U64));
    IrExpr mask = kind switch { "converted" => Big(C(IrType.U64, -1)), "variable" => Big(R(m)), _ => _mask };
    var cut = kind == "left" ? Bin(IrBinaryOp.And, mask, Drawn64()) : Bin(IrBinaryOp.And, Drawn64(), mask);
    var words = Kept(new IrDeclare(m, C(IrType.U64, -1)), new IrDeclare(x, cut), new IrReturn(Bin(IrBinaryOp.ShiftRight, R(x), I(1))));
    Assert.That(Of(words, IrType.U64), Does.Contain("f.x"));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).Any(node => node is IrBinary { Op: IrBinaryOp.And }), Is.False);
  }

  /// <summary>Arrays through a choice, a block that is a value and an assignment inside an expression are followed.</summary>
  [Test]
  public void AnArrayThroughAnExpression_IsFollowed() {
    var (other, third) = (L("u", _words.Type), L("t", _words.Type));
    var words = Kept(Three(), new IrDeclare(other, new IrBlockValue(Block(new IrExprStmt(R(_count))), R(_words))), new IrDeclare(third, new IrNull(third.Type)),
      new IrStore(new IrBind(third, R(other)), I(1), Masked(Drawn64())),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrArrayLoad(new IrConditional(Bin(IrBinaryOp.Less, R(_count), I(5)), R(third), R(_words)), I(1)), I(1))));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.w", "f.u", "f.t" }));
  }

  /// <summary>A name the module has already is not given to a copy.</summary>
  [Test]
  public void ACopy_GetsANameOfItsOwn() {
    var v = L("v", IrType.BigInt);
    var step = Function("step", IrType.BigInt, [v], new IrReturn(Masked(Bin(IrBinaryOp.Multiply, R(v), new IrBigConst(3)))));
    var taken = Own("step$words", IrType.BigInt, [v], new IrReturn(R(v)));
    var second = Own("step$words2", IrType.BigInt, [v], new IrReturn(R(v)));
    var f = Function("f", IrType.BigInt, [_count], new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrCall("step", IrType.BigInt, [Big(R(_count))]), I(1))));
    var words = GoBigWords.Run(new IrModule("Words", [f, step, taken, second]));
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    Assert.That(words.Functions.Select(function => function.Name), Is.EqualTo(new[] { "f", "step", "step$words3", "step$words", "step$words2" }));
  }

  /// <summary>A public function that gives an array, and one with a value a caller may leave out, keep their signature.</summary>
  [Test]
  public void AFunctionWithDefaultsOrALambda_KeepsItsSignature() {
    var (v, k) = (L("v", IrType.BigInt), L("k", IrType.I32));
    var type = IrType.Function(IrType.BigInt, IrType.I32);
    var g = Own("g", IrType.BigInt, [v], new IrReturn(Masked(Bin(IrBinaryOp.Multiply, R(v), new IrBigConst(3)))));
    var lambda = new IrLambda(type, [], [k], [], Block(new IrReturn(new IrCall("g", IrType.BigInt, [Big(R(k))]))));
    var f = Function("f", IrType.BigInt, [_count], new IrReturn(Bin(IrBinaryOp.Add, new IrInvoke(IrType.BigInt, lambda, [R(_count)]), new IrCall("g", IrType.BigInt, [new IrBigConst(5)]))));
    var words = Same(new IrModule("Words", [f, g]));
    Assert.That(words.Functions.Single(function => function.Name == "g").Parameters[0].Type, Is.EqualTo(IrType.BigInt));
  }

  /// <summary>A shift of a number of any size by a count known by now names the count.</summary>
  [Test]
  public void AKnownCountOfANumber_IsAConstant() {
    var (x, y) = (L("x", IrType.BigInt), L("y", IrType.BigInt));
    var words = Kept(new IrDeclare(x, Bin(IrBinaryOp.Multiply, Drawn64(), Drawn64())), new IrDeclare(y, Masked(Drawn64())),
      new IrReturn(Bin(IrBinaryOp.Xor, R(y), Bin(IrBinaryOp.ShiftRight, R(x), new IrConvert(IrType.I32, new IrConvert(IrType.I64, I(70)))))));
    Assert.That(IrTree.Nodes(words.Functions[0].Body).OfType<IrBinary>().Single(node => node.Op == IrBinaryOp.ShiftRight).Right, Is.EqualTo(I(70)));
  }

  /// <summary>The count of a shift in a function that is one operator goes without the conversions that keep it; one of them that may not stays.</summary>
  [TestCase("float", true)]
  [TestCase("test", true)]
  [TestCase("wider", true)]
  [TestCase("any size", true)]
  [TestCase("byte", false)]
  [TestCase("single", false)]
  [TestCase("unsigned", true)]
  [TestCase("long", false)]
  [TestCase("other", false)]
  public void TheCountInAnOperator_GoesWithoutItsConversions(string kind, bool isInlined) {
    var (v, k, l, number) = (L("v", IrType.BigInt), L("k", IrType.I32), L("l", IrType.I64), L("number", IrType.F64));
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("fraction")]));
    var whole = Own("whole", IrType.F64, [number], new IrIf(Bin(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [R(number)]), R(number)), Block(thrown), null), new IrReturn(R(number)));
    var other = Own("other", IrType.F64, [number], new IrReturn(Bin(IrBinaryOp.Add, R(number), F64(1))));
    IrExpr Through(IrType type) => new IrConvert(type, R(k));
    IrExpr held = kind switch {
      "float" => Through(IrType.F64),
      "test" or "other" => new IrCall(kind == "test" ? "whole" : "other", IrType.F64, [Through(IrType.F64)]),
      "wider" => Through(IrType.I64),
      "any size" => Through(IrType.BigInt),
      "byte" => Through(IrType.I8),
      "single" => Through(IrType.F32),
      "unsigned" => Through(IrType.U32),
      _ => new IrConvert(IrType.F64, R(l))
    };
    var shift = Own("shift", IrType.BigInt, [v, kind == "long" ? l : k], new IrReturn(Bin(IrBinaryOp.ShiftRight, R(v), new IrConvert(IrType.I32, held, held.Type.IsFloat ? IrConversion.Trap : IrConversion.Wrap))));
    var by = Bin(IrBinaryOp.And, R(_count), I(63));
    var f = Function("f", IrType.BigInt, [_count], new IrReturn(new IrCall("shift", IrType.BigInt, [Masked(Drawn64()), kind == "long" ? new IrConvert(IrType.I64, by) : by])));
    var module = new IrModule("Words", [f, shift, whole, other]);
    _ = Same(module);
    var shifts = IrTree.Nodes(GoOperatorCalls.RunOfAnySize(module).Functions[0].Body).OfType<IrBinary>().Where(node => node.Op == IrBinaryOp.ShiftRight).ToList();
    Assert.That(shifts.Any(node => !IrTree.Nodes(node.Right).Any(part => part is IrConvert or IrCall)), Is.EqualTo(isInlined));
  }

  /// <summary>The values of a map are not followed: a loop over them gives numbers of any size.</summary>
  [TestCase(true), TestCase(false)]
  public void AValueOfAMap_KeepsItsNumber(bool isKeyRead) {
    var type = IrType.Map(IrType.I32, IrType.BigInt, MapOrder.Insertion);
    var (map, key, value, sum) = (L("map", type), L("key", IrType.I32), L("value", IrType.BigInt), L("sum", IrType.BigInt));
    var f = Function("f", IrType.BigInt, [_count],
      new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, type, [])), new IrDeclare(sum, new IrBigConst(0)),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), I(3), Bin(IrBinaryOp.Subtract, Big(R(_count)), new IrBigConst(9))])),
      new IrForEachCollection(R(map), EnumerationMode.Live, isKeyRead ? key : null, value, Block(new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(value))))),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, R(sum), I(1))));
    f = f with { Locals = [.. f.Locals.Append(value).Distinct()] };
    Assert.That(Of(Same(new IrModule("Words", [f])), IrType.U64), Is.Empty);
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
  private sealed partial class Drawn(Random random) {

    private int _loops;

    private string Functions() => $$"""
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function pick(a, b) { if (a > b) return {{this.Value(1, "a", "b")}}; return {{this.Value(1, "a", "b")}}; }
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function low(a, b) { let c = a, d = b; c = c * d - {{this.Value(2, "c", "d")}}; d = {{this.Value(2, "c", "d")}}; return (c + d) & M; }

      """;

    public string Module() => Helpers + this.Functions() + $$"""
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
        13 or 14 => $"(({Inner()} >> {random.Next(70)}n) & {(System.Numerics.BigInteger.One << random.Next(66)) - 1}n)",
        15 => $"({Inner()} {(random.Next(2) == 0 ? "<" : "===")} {Inner()} ? {Any()} : {this.Constant()})",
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
        2 when random.Next(3) == 0 => $"{target} = {this.Value(1, all)}; {target} = {target} & M; {target} = {this.Value(1, all)} & M;",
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
