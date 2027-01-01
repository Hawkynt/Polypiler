using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The int32 copy of a function whose JSDoc int32 parameters the calls widen to doubles (#3410): the function begins with a guard that
/// runs the copy where every widened argument is an integer the int32 holds and not -0, and its own body otherwise. Every value as node
/// gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptGuardedCopyTests {

  private const string Source = """
    /** @param {int32[]} t @param {int32} at @param {int32} bits @returns {number} */
    function pick(t, at, bits) { return t[at & 3] + t[bits & 3] * ((at * bits) % 8) + 1 / at; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    function down(t, x) { return x <= 0 ? t[x & 3] + 1 / x : down(t, x - 1); }
    /** @param {int32} x @returns {number} */
    function twice(x) { return x * 2; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    function bump(t, x) { x = x + 1; return t[x & 3]; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    export function shown(t, x) { return t[x & 3]; }
    export function run(a, b) { return pick([5, 7, 11, 13], a, b); }
    export function fall(x) { return down([5, 7, 11, 13], x); }
    export function rest(x) { return twice(x) + bump([5, 7, 11, 13], x) + shown([5, 7, 11, 13], x / 2); }
    """;

  // A script: its functions are public, called from outside as well as by the file.
  private const string Script = """
    /** @param {int32[]} t @param {int32} at @param {int32} bits @returns {number} */
    function pick(t, at, bits) { return t[at & 3] + t[bits & 3] * ((at * bits) % 8) + 1 / at; }
    function run(a, b) { return pick([5, 7, 11, 13], a, b); }
    """;

  private static readonly System.Lazy<IrModule> _script = new(() => {
    var imported = JavaScriptFrontend.Import("guarded.js", Script);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("guarded.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static readonly System.Lazy<GeneratedCSharp> _compiled = new(() => Compiled(_module.Value));

  private static GeneratedCSharp Compiled(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
  }

  private static IrFunction? Copy(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name + "<int32>");

  private static IrFunction? Guard(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name + "Guarded");

  private static IrFunction Function(string name) => _module.Value.Functions.Single(function => function.Name == name);

  private static string[] Called(IrFunction function) => [.. IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function)];

  [TestCase("pick")]
  [TestCase("down")]
  public void AFunctionWhoseStatedIntegersTheCallsWiden_GetsAGuardedInt32Copy(string name) {
    Assert.That(Copy(name), Is.Not.Null, name);
    Assert.That(Copy(name)!.Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.I32));
    Assert.That(Copy(name)!.SpecialisedFrom, Is.EqualTo(name));
    Assert.That(Function(name).Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.F64));
    Assert.That(Guard(name)!.Body.Statements, Has.Count.EqualTo(2));
    Assert.That(Guard(name)!.Body.Statements[0], Is.InstanceOf<IrIf>());
    Assert.That(Called(Guard(name)!), Is.EquivalentTo(new[] { name + "<int32>", name }));
    Assert.That(Called(Function(name)), Does.Not.Contain(name + "<int32>"));
  }

  [Test]
  public void TheCallsOfTheFile_CallTheGuard() {
    Assert.That(Called(Function("run")), Does.Contain("pickGuarded").And.No.EqualTo("pick"));
    Assert.That(Called(Function("rest")), Does.Contain("twice").And.Contain("bump").And.Contain("shown"));
  }

  // One that lowers to nothing less, one that writes its parameter, and one the file exports, whose stated int32 a caller from outside
  // passes: no copy, no guard.
  [TestCase("twice")]
  [TestCase("bump")]
  [TestCase("shown")]
  public void AnyOtherFunction_GetsNoCopy(string name) {
    Assert.That(Copy(name), Is.Null, name);
    Assert.That(Guard(name), Is.Null, name);
  }

  [Test]
  public void TheCopysOwnCall_GoesThroughTheGuard() {
    Assert.That(Called(Copy("down")!), Does.Contain("downGuarded").And.No.EqualTo("down<int32>"));
    Assert.That(Called(Function("down")), Does.Contain("downGuarded"));
  }

  /// <summary>A public function keeps its body and its signature for a caller from outside; the calls of the file call the guard.</summary>
  [Test]
  public void APublicFunction_KeepsItsBody() {
    var pick = _script.Value.Functions.Single(function => function.Name == "pick");
    Assert.That(pick.IsPublic, Is.True);
    Assert.That(pick.Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.F64));
    Assert.That(IrTree.Nodes(pick.Body).OfType<IrCall>(), Is.Empty);
    Assert.That(_script.Value.Functions.Select(function => function.Name), Does.Contain("pick<int32>").And.Contain("pickGuarded"));
    Assert.That(IrTree.Nodes(_script.Value.Functions.Single(function => function.Name == "run").Body).OfType<IrCall>().Select(call => call.Function), Is.EquivalentTo(new[] { "pickGuarded" }));
    Assert.That(IrInterpreter.Call(_script.Value, "run", [2147483647.0, 2147483647.0]), Is.EqualTo(13.000000000465661));
    Assert.That(IrInterpreter.Call(_script.Value, "pick", [new[] { 5, 7, 11, 13 }, -0.0, 3.0]), Is.EqualTo(double.NegativeInfinity));
  }

  /// <summary>JavaScript has no types to tell the copy from the function: each is declared once, under a name of its own, and the guard calls both.</summary>
  [TestCase("es5", "cjs")]
  [TestCase("es2022", "esm")]
  public void InJavaScript_TheCopyHasANameOfItsOwn(string level, string modules) {
    var profile = JavaScriptProfile.Parse(level, modules);
    var text = LegalizedJavaScript.Emit(_module.Value, profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
    foreach (var name in new[] { "pick", "pick$int32", "pickGuarded", "down", "down$int32", "downGuarded" })
      Assert.That(text.Split($"function {name}(").Length, Is.EqualTo(2), $"{name}\n{text}");

    Assert.That(text, Does.Contain("return pick$int32(t, ").And.Contain("return pick(t, at, bits)"));
  }

  /// <summary>
  /// A copy of a function by what its calls pass, <c>f&lt;1&gt;</c>, has a guard of its own, <c>fGuarded&lt;1&gt;</c>: a name of an instance
  /// every target writes, where <c>f&lt;1&gt;Guarded</c> was no identifier of JavaScript (cross.js's Unpack). The copies of a Uint8Array and
  /// of an Array have one signature and one body: they are one function, with one int32 copy and one guard. Values as node gives them.
  /// </summary>
  [Test]
  public void TheGuardOfACopyByKind_HasANameEveryTargetWrites() {
    var module = Ran("""
      /** @param {uint8[]} t @param {int32} at @param {int32} bits @returns {number} */
      function f(t, at, bits) { return t[at & 1] + t[bits & 1] * ((at * bits) % 8) + 1 / at; }
      export function run(x) { const u = new Uint8Array([5, 7, 9]); return f(u.subarray(1), x, x / 2) + f(u, x, x / 2) + f([9, 11], x, x / 2); }
      """, (6.0, 75.5), (2.5, 106.57499999999999), (-0.0, double.NegativeInfinity));
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] {
      "f<span<u8>,f64,f64>", "f<1><int32>", "fGuarded<1>", "f<u8[],f64,f64>", "f<3><int32>", "fGuarded<3>", "run"
    }));
    foreach (var level in new[] { "es5", "es2022" }) {
      var profile = JavaScriptProfile.Parse(level, "cjs");
      var text = LegalizedJavaScript.Emit(module, profile).Single().Content;
      Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
      foreach (var number in new[] { 1, 3 })
        Assert.That(text.Split($"function fGuarded${number}("), Has.Length.EqualTo(2), text);
    }
  }

  /// <summary>An int32 copy whose calls pass arrays of two kinds is not lowered: the function stays alone, and no type of the copy is told.</summary>
  [Test]
  public void ACopyNothingLowers_IsNotExplained() {
    const string source = """
      /** @param {uint8[]} t @param {int32} at @param {int32} bits @returns {number} */
      export function f(t, at, bits) { let s = 0; for (let i = 0; i < 2; ++i) s += t[i] * ((at * bits) % 8); return s + 1 / at; }
      export function run(x) { const u = new Uint8Array([5, 7, 9]); return f(u, x, x / 2) + f(u.subarray(1), x, x / 2) + f([9, 11], x, 3); }
      """;
    var module = Ran(source, (6.0, 96.5), (2.5, 238.7), (-0.0, double.NegativeInfinity));
    Assert.That(module.Functions.Select(function => function.Name), Does.Not.Contain("f<int32>").And.Not.Contain("fGuarded"));
    Assert.That(JavaScriptFrontend.Import("kinds.mjs", source).Explanations.Select(explanation => explanation.Function).Distinct(), Is.EquivalentTo(new[] { "f", "run" }));
  }

  /// <summary>The module of a source whose <c>run</c> gives the values stated, interpreted and compiled.</summary>
  private static IrModule Ran(string source, params (double Argument, double Expected)[] runs) {
    var imported = JavaScriptFrontend.Import("kinds.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var compiled = Compiled(imported.Module!);
    foreach (var (argument, expected) in runs) {
      Assert.That(IrInterpreter.Call(imported.Module!, "run", [argument]), Is.EqualTo(expected));
      Assert.That(compiled.Method("run").Invoke(null, [argument]), Is.EqualTo(expected));
    }

    return imported.Module!;
  }

  // The copy (int32 and its edges, a product past 2^53 whose remainder is that of the rounded double) and the original (past the int32
  // on either side, NaN, a fraction, -0).
  [TestCase(3.0, 5.0, 62.333333333333336)]
  [TestCase(2147483647.0, 2147483647.0, 13.000000000465661)]
  [TestCase(-2147483648.0, 2147483647.0, 4.999999999534339)]
  [TestCase(2147483648.0, 1.0, 5.000000000465661)]
  [TestCase(-2147483649.0, 1.0, 5.999999999534339)]
  [TestCase(double.NaN, 1.0, double.NaN)]
  [TestCase(1.5, 2.0, 40.666666666666664)]
  [TestCase(-0.0, 3.0, double.NegativeInfinity)]
  [TestCase(3.0, -0.0, 13.333333333333334)]
  [TestCase(3.0, double.NaN, double.NaN)]
  public void TheGuardedFunction_IsNodes(double at, double bits, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, "run", [at, bits]), Is.EqualTo(expected));
    Assert.That(_compiled.Value.Method("run").Invoke(null, [at, bits]), Is.EqualTo(expected));
  }

  [TestCase(3.0, double.PositiveInfinity)]
  [TestCase(0.0, double.PositiveInfinity)]
  [TestCase(-0.0, double.NegativeInfinity)]
  [TestCase(2.5, 3.0)]
  [TestCase(-3.0, 6.666666666666667)]
  public void TheRecursiveFunction_IsNodes(double x, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, "fall", [x]), Is.EqualTo(expected));
    Assert.That(_compiled.Value.Method("fall").Invoke(null, [x]), Is.EqualTo(expected));
  }

  // Through the guard and from outside alike: twice 2x, bump the element after x, shown the element x / 2 & 3 picks.
  [TestCase(3.0, 6.0 + 5.0 + 7.0)]
  [TestCase(2.0, 4.0 + 13.0 + 7.0)]
  [TestCase(-0.0, 0.0 + 7.0 + 5.0)]
  [TestCase(5.5, 11.0 + 11.0 + 11.0)]
  public void TheRest_IsNodes(double x, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, "rest", [x]), Is.EqualTo(expected));
    Assert.That(_compiled.Value.Method("rest").Invoke(null, [x]), Is.EqualTo(expected));
  }

  // The copy takes the arrays the calls pass, not the ones JSDoc alone would give it: an Array stated uint8[] keeps 300, a typed array
  // stated so holds 44 and is no Array.
  [TestCase("[1, 2, 3, 4, 5, 6, 7, 8]", "const s = d.slice(at & 3, 7); s[0] = 300 + (at & 1); return s[0] + at % 8;", 0.0, 600.0)]
  [TestCase("[1, 2, 3, 4, 5, 6, 7, 8]", "const s = d.slice(at & 3, 7); s[0] = 300 + (at & 1); return s[0] + at % 8;", 1.0, 602.5)]
  [TestCase("new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8])", "const s = d.slice(at & 3, 7); s[0] = 300 + (at & 1); return s[0] + at % 8;", 0.0, 88.0)]
  [TestCase("new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8])", "const s = d.slice(at & 3, 7); s[0] = 300 + (at & 1); return s[0] + at % 8;", 1.0, 90.5)]
  [TestCase("[1, 2, 3, 4, 5, 6, 7, 8]", "return (Array.isArray(d) ? 10 : 20) + d[at & 3] + at % 8;", 0.0, 22.0)]
  [TestCase("[1, 2, 3, 4, 5, 6, 7, 8]", "return (Array.isArray(d) ? 10 : 20) + d[at & 3] + at % 8;", 1.0, 24.5)]
  [TestCase("new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8])", "return (Array.isArray(d) ? 10 : 20) + d[at & 3] + at % 8;", 0.0, 42.0)]
  [TestCase("new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8])", "return (Array.isArray(d) ? 10 : 20) + d[at & 3] + at % 8;", 1.0, 44.5)]
  public void TheCopysArray_IsTheOneTheCallsPass(string array, string body, double x, double expected) {
    var imported = JavaScriptFrontend.Import("arrays.mjs", $$"""
      /** @param {uint8[]} d @param {int32} at @returns {number} */
      function f(d, at) { {{body}} }
      export function run(j) { const l = {{array}}; return f(l, j / 2) + f(l, j); }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Select(function => function.Name), Does.Contain("f<int32>").And.Contain("fGuarded"));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", [x]), Is.EqualTo(expected));
    Assert.That(Compiled(imported.Module!).Method("run").Invoke(null, [x]), Is.EqualTo(expected));
  }

  /// <summary>A stated int64 the calls pass Numbers is a Number in the copy too, not the BigInt JSDoc alone would give it, which refused the file.</summary>
  [TestCase(1.0, 66.5)]
  [TestCase(5.0, 106.5)]
  [TestCase(-3.0, 31.5)]
  public void TheCopysStatedLong_IsTheNumberTheCallsPass(double x, double expected) {
    var imported = JavaScriptFrontend.Import("longs.mjs", """
      /** @param {int64} n @param {int32} at @returns {number} */
      function f(n, at) { return n * 8 + (at & 3) + at % 8; }
      export function run(k) { return f(k, k / 2) + f(7, k); }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Select(function => function.Name), Does.Contain("f<int32>"));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", [x]), Is.EqualTo(expected));
    Assert.That(Compiled(imported.Module!).Method("run").Invoke(null, [x]), Is.EqualTo(expected));
  }

  /// <summary>The guard has a name nothing in the file has in any case: a target with overloads has two functions of one signature otherwise.</summary>
  [Test]
  public void TheGuardsName_IsFree() {
    var imported = JavaScriptFrontend.Import("names.mjs", """
      /** @param {int32} at @returns {number} */
      function pick(at) { return (at & 3) + at % 8; }
      function PickGuarded(x) { return x + 1; }
      export function run(k) { const pickGuarded2 = k + 2; return pick(k / 2) + pick(k) + PickGuarded(k) + pickGuarded2; }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "pick", "pick<int32>", "pickGuarded3", "PickGuarded", "run" }));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", [5.0]), Is.EqualTo(23.5));
    Assert.That(Compiled(imported.Module!).Method("run").Invoke(null, [5.0]), Is.EqualTo(23.5));
  }

  // #3881: the copy takes int32 for the widened parameters only; any other takes what the calls pass, as the original does. A stated
  // uint64 the calls pass doubles stays a double, so total * 8 is no BigInt times a Number; a stated int32[] the calls pass doubles in
  // stays a float64[].
  private const string Others = """
    /** @param {int} pending @param {uint64} total @returns {number} */
    function blocks(pending, total) { return (pending & 63) * 3 + (pending < 56 ? total * 8 : total) + 1 / pending; }
    /** @param {int32[]} probs @param {int32} at @param {int32} bits @returns {number} */
    function tree(probs, at, bits) { return probs[(at + bits) & 3] + ((at * bits) % 8) + 1 / at; }
    export function hash(p, n) { return blocks(p, n); }
    export function code(at, bits) { const probs = [0.5, 1024, 2048, 1.25]; return tree(probs, at, bits); }
    """;

  private static readonly System.Lazy<IrModule> _others = new(() => {
    var imported = JavaScriptFrontend.Import("others.mjs", Others);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  [TestCase("blocks", 1)]
  [TestCase("tree", 0)]
  public void TheCopysOtherParameters_TakeWhatTheCallsPass(string name, int index) {
    var copy = _others.Value.Functions.SingleOrDefault(function => function.Name == name + "<int32>");
    Assert.That(copy, Is.Not.Null, name);
    var original = _others.Value.Functions.Single(function => function.Name == name);
    Assert.That(copy!.Parameters[index].Type, Is.EqualTo(original.Parameters[index].Type));
    Assert.That(copy.Parameters.Where((_, at) => at != index).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.I32));
  }

  // Through the copy (integers) and the original (a fraction, -0, past the int32).
  [TestCase(3.0, 10.0, 9.0 + 80.0 + 1.0 / 3.0)]
  [TestCase(60.0, 10.0, 180.0 + 10.0 + 1.0 / 60.0)]
  [TestCase(2.5, 10.0, 6.0 + 80.0 + 0.4)]
  [TestCase(-0.0, 1.0, double.NegativeInfinity)]
  [TestCase(4294967296.0, 1.5, 0.0 + 1.5 + 1.0 / 4294967296.0)]
  public void TheCopyOverABigIntStatedDouble_IsNodes(double pending, double total, double expected)
    => Assert.That(IrInterpreter.Call(_others.Value, "hash", [pending, total]), Is.EqualTo(expected));

  [TestCase(1.0, 2.0, 1.25 + 2.0 + 1.0)]
  [TestCase(2.0, 2.0, 0.5 + 4.0 + 0.5)]
  [TestCase(1.5, 1.5, 1.25 + 2.25 + 1.0 / 1.5)]
  public void TheCopyOverADoubleArray_IsNodes(double at, double bits, double expected)
    => Assert.That(IrInterpreter.Call(_others.Value, "code", [at, bits]), Is.EqualTo(expected));

  /// <summary>A copy by the constant key its calls pass (#2955) reads that key's field in its int32 copy too.</summary>
  [TestCase(0.0, 7.0)]
  [TestCase(1.0, 11.5)]
  [TestCase(5.0, 23.5)]
  [TestCase(-3.0, 4.5)]
  public void TheInt32CopyOfAKeyCopy_ReadsTheKeysField(double j, double expected) {
    var imported = JavaScriptFrontend.Import("keys.mjs", """
      class S { constructor() { this.a = [1, 2, 3, 4]; this.b = [5, 6, 7, 8]; } }
      /** @param {S} s @param {string} key @param {int32} at @returns {number} */
      function f(s, key, at) { return s[key][at & 3] + at % 8; }
      export function run(j) { const s = new S(); return f(s, "a", j / 2) + f(s, "b", j) + f(s, "a", j); }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Select(function => function.Name), Does.Contain("f_a<int32>").And.Contain("f_aGuarded").And.Contain("f_b<int32>").And.Contain("f_bGuarded"));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", [j]), Is.EqualTo(expected));
    Assert.That(Compiled(imported.Module!).Method("run").Invoke(null, [j]), Is.EqualTo(expected));
  }

  /// <summary>The checks that name a call by its place in the file find it in a module with a guard: a method overridden and called in construction is refused there.</summary>
  [Test]
  public void TheChecksOfCalls_FindThemBesideAGuard() {
    var imported = JavaScriptFrontend.Import("construction.mjs", """
      /** @param {int32} at @returns {number} */
      function pick(at) { return (at & 3) + at % 8; }
      class A { constructor(x) { this.v = this.weigh(x); } weigh(x) { return pick(x) + pick(x / 2); } }
      class B extends A { constructor(x) { super(x); this.w = 2; } weigh(x) { return pick(x) + (this.w === undefined ? 1 : 0); } }
      export function run(k) { return new A(k).v + new B(k).v + pick(k / 2); }
      """);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Line), Is.EqualTo(new[] { 3 }));
    Assert.That(imported.Diagnostics[0].Message, Does.Contain("a call of an overridden method on 'this' during construction"));
  }

  /// <summary>What a function is refused for is said once, not again for its int32 copy.</summary>
  [Test]
  public void ARefusedFunction_IsReportedOnce() {
    var imported = JavaScriptFrontend.Import("refused.mjs", """
      /** @param {uint8[]} d @param {int32} at @returns {number} */
      function f(d, at) { const s = d.slice(at & 3, 7); s[0] = 300 + (at & 1); return s[0] + at % 8; }
      export function run(j) { const l = [1, 2, 3, 4, 5, 6, 7, 8], u = new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]); return f(l, j / 2) + f(u, j) * 1000 + f(l, j); }
      """);
    Assert.That(imported.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Line)), Is.EqualTo(new[] { ("PLY1102", 2) }));
  }

}
