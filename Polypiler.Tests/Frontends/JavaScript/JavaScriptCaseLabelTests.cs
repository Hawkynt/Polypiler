using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A case label that is no literal (#4129). A member of a frozen object that always holds one integer, the shape of an enum written as
/// a class with the JSDoc types the Cipher files state (combined-lcg.js), is that integer, so the switch keeps its labels; any other
/// label is compared by <c>===</c> in source order, and none behind the one that matches is evaluated (ECMA-262 §14.12.4,
/// CaseBlockEvaluation). The functions share the state of the module, so the cases run one after another. The expected values are
/// node's.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class JavaScriptCaseLabelTests {

  private const string Source = """
    class Modes {
      constructor() {
        /** @type {int32} */
        this.ADD = 0;
        /** @type {int32} */
        this.SUB = 1;
        /** @type {int32} */
        this.MUL = 2;
        /** @type {int32} */
        this.LOW = -3;
        Object.freeze(this);
      }
    }
    const M = new Modes();
    const K = 4;
    let calls = 0;
    function g() { calls++; return 7; }
    /** @param {int32} m @param {number} a @param {number} b @returns {number} */
    function pick(m, a, b) { switch (m) { case M.ADD: return a + b; case M.SUB: return a - b; case K: return a * b; case M.LOW: return 0; default: return -1; } }
    export function f(m, a, b) { return pick(m | 0, a, b); }
    export function lazy(m) { calls = 0; let r = 0; switch (m | 0) { case 0: r = 1; break; case g(): r = 2; break; } return r * 10 + calls; }
    export function half(v) { switch (v / 2) { case M.SUB: return 1; case M.SUB / 2: return 2; } return 3; }
    export function mixed(m) { let s = 0; switch (m | 0) { case 0: case M.SUB: s += 1; case M.MUL: s += 2; break; default: s = 9; } return s; }
    class Loose { constructor() { this.A = 5; this.B = 6; } }
    const loose = new Loose();
    function moved(m) { switch (m | 0) { case loose.A: return 10; case loose.B: return 20; default: return 30; } }
    export function moving(m) { loose.A = 5; loose.B = 6; const before = moved(m); loose.A = 6; loose.B = 5; return before * 100 + moved(m); }
    let reads = 0;
    class Counted { get v() { reads++; return 2; } }
    const counted = new Counted();
    export function got(m) { reads = 0; let r = 0; switch (m | 0) { case 1: r = 1; break; case counted.v: r = 2; break; case 3: r = 3; break; } return r * 10 + reads; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;
  private static string _text = "";

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("labels.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _text = LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content;
    _compiled = GeneratedCSharp.Compile(_text, false);
  }

  /// <summary>Calls a function on the interpreter and on the compiled C#; an argument is passed as the integer the parameter is where it is one.</summary>
  private static double Run(string function, params double[] values) {
    var parameters = _imported.Module!.Functions.Single(each => each.Name == function).Parameters;
    var arguments = values.Select((value, index) => parameters[index].Type == IrType.I32 ? (object)(int)value : value).ToArray();
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), _text);
    return interpreted;
  }

  private static IrSwitch SwitchOf(string function)
    => IrBodies.Statements(_imported.Module!.Functions.Single(each => each.Name == function).Body).OfType<IrSwitch>().Single();

  /// <summary>Happy path and boundaries: members of a frozen object, a negative one among them, and a constant as labels; the default.</summary>
  [TestCase(0.0, 8.0)]
  [TestCase(1.0, 2.0)]
  [TestCase(4.0, 15.0)]
  [TestCase(-3.0, 0.0)]
  [TestCase(7.0, -1.0)]
  public void MembersOfAFrozenObject_AreLabels(double mode, double expected)
    => Assert.That(Run("f", mode, 5.0, 3.0), Is.EqualTo(expected));

  /// <summary>The folded form: the switch keeps its labels, the members' integers, which a target writes as a switch of its own.</summary>
  [Test]
  public void MembersOfAFrozenObject_AreFoldedToTheirIntegers()
    => Assert.That(SwitchOf("pick").Sections.SelectMany(section => section.Labels), Is.EqualTo(new long[] { 0, 1, 4, -3 }));

  /// <summary>Equivalence class: folded labels grouped, falling through and a default.</summary>
  [TestCase(0.0, 3.0)]
  [TestCase(1.0, 3.0)]
  [TestCase(2.0, 2.0)]
  [TestCase(5.0, 9.0)]
  public void FoldedLabels_FallThroughAsInJavaScript(double mode, double expected) {
    Assert.That(Run("mixed", mode), Is.EqualTo(expected));
    Assert.That(SwitchOf("mixed").Sections.SelectMany(section => section.Labels), Is.EqualTo(new long[] { 0, 1, 2 }));
  }

  /// <summary>
  /// Boundary of the evaluation order: a call as a label runs only where no label before it matched, once, and the label behind the
  /// one that matched is never evaluated (lazy 0 calls nothing; 7 calls g once and matches; 3 calls g once and matches nothing).
  /// </summary>
  [TestCase(0.0, 10.0)]
  [TestCase(7.0, 21.0)]
  [TestCase(3.0, 1.0)]
  public void ACallAsALabel_RunsOnlyUntilALabelMatches(double mode, double expected)
    => Assert.That(Run("lazy", mode), Is.EqualTo(expected));

  /// <summary>The same order through a getter that counts its calls: before the label that matches, once; not at all behind it.</summary>
  [TestCase(1.0, 10.0)]
  [TestCase(2.0, 21.0)]
  [TestCase(3.0, 31.0)]
  [TestCase(4.0, 1.0)]
  public void AGetterAsALabel_IsReadInSourceOrder(double mode, double expected)
    => Assert.That(Run("got", mode), Is.EqualTo(expected));

  /// <summary>Equivalence class: members of an object that is not frozen are read where the switch runs, so a later store is seen.</summary>
  [TestCase(5.0, 1020.0)]
  [TestCase(6.0, 2010.0)]
  [TestCase(2.0, 3030.0)]
  public void MembersOfAnObjectNotFrozen_AreReadWhenTheSwitchRuns(double mode, double expected) {
    Assert.That(Run("moving", mode), Is.EqualTo(expected));
    Assert.That(SwitchOf("moved").Sections.SelectMany(section => section.Labels), Is.EqualTo(new long[] { 0, 1 }), "chosen by the position of the label");
  }

  /// <summary>Boundaries of === on a number: a folded label, a label that is no integer, a NaN and -0 that match nothing here.</summary>
  [TestCase(2.0, 1.0)]
  [TestCase(1.0, 2.0)]
  [TestCase(double.NaN, 3.0)]
  [TestCase(0.0, 3.0)]
  [TestCase(-0.0, 3.0)]
  public void LabelsOfASwitchOnANumber_AreComparedByStrictEquality(double value, double expected)
    => Assert.That(Run("half", value), Is.EqualTo(expected));

  /// <summary>
  /// Equivalence classes of a member of an object of a class, whose fields a JSDoc type makes integers of 32 bits: folded where the
  /// object is frozen as an enum written as a class is, so the switch keeps its labels; chosen by position where the class derives
  /// from another, the member is stored twice, the constructor may return before the freeze, the variable is a <c>let</c>, or the object is never frozen. Without the JSDoc type a
  /// member the module stores only once is the literal the inference knows and keeps its label too; one that is a fraction or -0
  /// (which === 0) is no integer label. The values are node's for 5, 6, 0 and 7.
  /// </summary>
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 5; /** @type {int32} */ this.B = 6; Object.freeze(this); } } const M = new E();", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 5, 6 })]
  [TestCase("class Base { constructor() { this.Z = 0; } } class E extends Base { constructor() { super(); /** @type {int32} */ this.A = 5; /** @type {int32} */ this.B = 6; Object.freeze(this); } } const M = new E();", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor(f) { if (f) /** @type {int32} */ this.A = 5; else this.A = 7; /** @type {int32} */ this.B = 6; Object.freeze(this); } } const M = new E(true);", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 5; /** @type {int32} */ this.B = 6; Object.freeze(this); } } let M = new E();", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 5; /** @type {int32} */ this.B = 6; } } const M = new E();", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor() { this.A = 5.5; this.B = 6; Object.freeze(this); } } const M = new E();", new[] { 3.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor() { this.A = -0; this.B = 6; Object.freeze(this); } } const M = new E();", new[] { 3.0, 2.0, 1.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor(z) { /** @type {int32} */ this.A = 5; /** @type {int32} */ this.B = 6; if (z) return; Object.freeze(this); } } const M = new E(false);", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 0, 1 })]
  [TestCase("class E { constructor() { this.A = 5; this.B = 6; } } const M = new E();", new[] { 1.0, 2.0, 3.0, 3.0 }, new long[] { 5, 6 })]
  public void AMemberThatIsNotFolded_IsComparedWhereTheSwitchRuns(string declarations, double[] expected, long[] labels) {
    var result = JavaScriptFrontend.Import("m.mjs", declarations + "\nexport function s(m) { switch (m | 0) { case M.A: return 1; case M.B: return 2; default: return 3; } }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var module = result.Module!;
    var chosen = IrBodies.Statements(module.Functions.Single(each => each.Name == "s").Body).OfType<IrSwitch>().Single();
    Assert.That(chosen.Sections.SelectMany(section => section.Labels).ToArray(), Is.EqualTo(labels), "the labels, or the positions of them");
    Assert.That(new[] { 5, 6, 0, 7 }.Select(value => Convert.ToDouble(IrInterpreter.Call(module, "s", [value]))), Is.EqualTo(expected));
  }

  /// <summary>Error path: a label that is no number, on a switch on a number, is refused by name.</summary>
  [TestCase("export function f(v) { switch (v | 0) { case 'a': return 1; default: return 2; } }")]
  [TestCase("export function f(v) { switch (v / 2) { case 'a': return 1; default: return 2; } }")]
  public void ALabelThatIsNoNumber_IsRefused(string source)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "'the case label 'a'' is not supported yet" }));

  /// <summary>
  /// Boundary of the fold: a label whose value is a literal but that does more than give it runs where the switch evaluates it, only
  /// until a label matches, and what it writes leaves the value chosen by as it was. The values are node's for 0 to 5.
  /// </summary>
  [TestCase("let c = 0; export function s(n) { c = 0; let r = 0; switch (n | 0) { case 0: r = 1; break; case (c++, 3): r = 2; break; case 4: r = 3; break; } return r * 10 + c; }", new[] { 10.0, 1.0, 1.0, 21.0, 31.0, 1.0 })]
  [TestCase("let c = 0; export function s(n) { c = 0; let r = 0; switch (n / 2) { case 0: r = 1; break; case (c++, 3): r = 2; break; case 1: r = 3; break; } return r * 10 + c; }", new[] { 10.0, 1.0, 31.0, 1.0, 1.0, 1.0 })]
  [TestCase("export function s(n) { let v = n | 0; switch (v) { case (v = 5, 1): return 10 + v; case 5: return 20 + v; case 2: return 30 + v; } return v; }", new[] { 5.0, 15.0, 35.0, 5.0, 5.0, 25.0 })]
  public void ALabelWithAnEffect_RunsWhereTheSwitchEvaluatesIt(string source, double[] expected) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var type = result.Module!.Functions.Single(each => each.Name == "s").Parameters[0].Type;
    Assert.That(Enumerable.Range(0, 6).Select(value => Convert.ToDouble(IrInterpreter.Call(result.Module!, "s", [type == IrType.I32 ? value : (object)(double)value]))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: a folded label reads its variable or constant all the same, so a switch the module runs before it computes that one,
  /// where node throws a ReferenceError, is refused as any other read of it is - through a function and at the top level.
  /// </summary>
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 1; Object.freeze(this); } } function g(n) { switch (n | 0) { case M.A: return 1; } return 3; } let early = 0; early = g(1); const M = new E(); export function s(n) { return g(n) + early; }", "M")]
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 1; Object.freeze(this); } } function g(n) { switch (n / 2) { case M.A: return 1; } return 3; } let early = 0; early = g(1); const M = new E(); export function s(n) { return g(n) + early; }", "M")]
  [TestCase("class E { constructor() { /** @type {int32} */ this.A = 1; Object.freeze(this); } } let early = 1; switch (early) { case M.A: early = 2; } const M = new E(); export function s(n) { switch (n | 0) { case M.A: return early; } return 3; }", "M")]
  [TestCase("function g(n) { switch (n | 0) { case K: return 1; } return 3; } const early = g(1); const K = 1; export function s(n) { return g(n) + early; }", "K")]
  [TestCase("function g(n) { switch (n | 0) { case K: return 1; } return 3; } let early = 0; early = g(1); const K = 1; export function s(n) { return g(n) + early; }", "K")]
  [TestCase("let early = 1; switch (early) { case K: early = 2; } const K = 1; export function s(n) { return n + early + K; }", "K")]
  public void ALabelReadBeforeTheModuleComputesIt_IsRefused(string source, string name)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"'{name}, read before the module computes it' is not supported yet" }));

  /// <summary>
  /// The same of the initializer of a variable that calls the function, kept or folded to the constant it computes: refused where the
  /// frozen object is declared after it, node's value where it is declared before.
  /// </summary>
  [Test]
  public void AnInitializerThatReachesALabel_IsTakenOnlyBehindItsObject() {
    const string Object = "class E { constructor() { /** @type {int32} */ this.A = 1; Object.freeze(this); } } function g(n) { switch (n | 0) { case M.A: return 1; } return 3; } ";
    var refused = JavaScriptFrontend.Import("m.mjs", Object + "const early = g(1); const M = new E(); export function s(n) { return g(n) * 10 + early; }");
    Assert.That(refused.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "'an initializer that calls g, which reads or writes a variable of the module' is not supported yet" }));
    var sized = JavaScriptFrontend.Import("m.mjs", Object + "function make(n) { return new Uint8Array(g(n)); } const early = make(1); const M = new E(); export function s(n) { return g(n) * 10 + early.length; }");
    Assert.That(sized.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
    var taken = JavaScriptFrontend.Import("m.mjs", Object + "const M = new E(); const early = g(1); export function s(n) { return g(n) * 10 + early; }").Module!;
    Assert.That(new[] { 1.0, 2.0 }.Select(value => Convert.ToDouble(IrInterpreter.Call(taken, "s", [value]))), Is.EqualTo(new[] { 11.0, 31.0 }));
  }

}
