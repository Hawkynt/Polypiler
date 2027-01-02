using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// Members of a class of JavaScript that share a name with another one and are members of their own: a private name a base
/// class has as well (#4762), and a method with the name of an accessor's function, <c>set_p</c> beside <c>p</c> (#4778).
/// The expected values are node's (22.23.3) for the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptPrivateNameTests {

  private const string I = "/** @returns {int32} */ ";

  // The base class reads its own field of an object of the derived class, whatever class it is stated as.
  private const string Fields = "class P { /** @type {int32} */ #z = 2; " + I + "own() { return this.#z; } /** @param {P} q @returns {int32} */ static peek(q) { return q.#z; } "
    + "/** @param {Q} q @returns {int32} */ static below(q) { return q.#z; } }\n"
    + "class Q extends P { /** @type {int32} */ #z; constructor() { super(); this.#z = 5; } " + I + "mine() { this.#z += 1; return this.#z; } }\n"
    + "export function f() { const q = new Q(); return q.own() * 1000 + q.mine() * 100 + P.peek(q) * 10 + P.below(q); }";

  private const string Methods = "class P { constructor() { /** @type {int32} */ this.n = 3; } /** @param {int32} k @returns {int32} */ #s(k) { return this.n + k; } " + I + "own() { return this.#s(1); } }\n"
    + "class M extends P { constructor() { super(); /** @type {int32} */ this.m = 1; } " + I + "mid() { return this.m; } }\n"
    + "class Q extends M { constructor() { super(); /** @type {int32} */ this.q = 2; } /** @param {int32} k @returns {int32} */ #s(k) { return this.n * k + this.q; } " + I + "mine() { return this.#s(2); } }\n"
    + "export function f() { const q = new Q(); return q.own() * 1000 + q.mine() * 10 + q.mid(); }";

  private const string Accessors = "class P { constructor() { /** @type {int32} */ this.n = 3; } " + I + "get #v() { return this.n + 1; } " + I + "own() { return this.#v; } }\n"
    + "class Q extends P { constructor() { super(); /** @type {int32} */ this.q = 2; } " + I + "get #v() { return this.q * 10; } /** @param {int32} x */ set #v(x) { this.q = x; } "
    + I + "mine() { this.#v = 7; return this.#v; } }\n"
    + "export function f() { const q = new Q(); return q.own() * 1000 + q.mine(); }";

  private const string TwoKinds = "class P { /** @type {int32} */ #v = 6; " + I + "own() { return this.#v; } }\n"
    + "class Q extends P { constructor() { super(); /** @type {int32} */ this.q = 2; } " + I + "#v() { return this.q * 10; } " + I + "mine() { return this.#v(); } }\n"
    + "export function f() { const q = new Q(); return q.own() * 1000 + q.mine(); }";

  private const string ThreeLevels = "class P { /** @type {int32} */ #z = 1; " + I + "p() { return this.#z; } }\n"
    + "class M extends P { /** @type {int32} */ #z; constructor() { super(); this.#z = 20; } " + I + "m() { return this.#z; } }\n"
    + "class Q extends M { /** @type {int32} */ #z; constructor() { super(); this.#z = 300; } " + I + "q() { const get = () => this.#z; return get(); } }\n"
    + "export function f() { const q = new Q(); return q.p() + q.m() + q.q(); }";

  private const string Specialised = "class P { /** @param {string|uint8[]} v @returns {int32} */ #hid(v) { return typeof v === 'string' ? v.length : v.length * 3; } " + I + "own() { return this.#hid('abc') + this.#hid([1]); } }\n"
    + "class Q extends P { /** @param {string|uint8[]} v @returns {int32} */ #hid(v) { return typeof v === 'string' ? v.length * 10 : v.length * 50; } " + I + "mine() { return this.#hid('abc') + this.#hid([1]); } }\n"
    + "export function f() { const q = new Q(); return q.own() * 1000 + q.mine(); }";

  private const string Statics = "class P { /** @type {int32} */ static #s = 4; " + I + "static #h() { return 5; } " + I + "static all() { return P.#s * 10 + P.#h(); } }\n"
    + "class Q extends P { /** @type {int32} */ static #s = 6; " + I + "static #h() { return 7; } " + I + "static own() { return Q.#s * 10 + Q.#h(); } }\n"
    + "export function f() { return P.all() * 100 + Q.own(); }";

  private const string SetBesideAccessor = "export class G { constructor() { /** @type {int32} */ this._p = 1; } /** @param {int32} v */ set p(v) { this._p = v; } " + I + "get p() { return this._p; } "
    + "/** @param {int32} v */ set_p(v) { this._p = v + 1000; } " + I + "get_p() { return this._p * 2; } }\n"
    + "export function f() { const g = new G(); g.p = 59; const a = g.p; g.set_p(3); return a * 10000 + g.get_p(); }";

  private const string MethodsFirst = "export class G { " + I + "get_p() { return 7; } " + I + "get p() { return 4; } " + I + "get_p_() { return 2; } /** @param {int32} k @returns {int32} */ get_q(k) { return k; } " + I + "get q() { return 3; } }\n"
    + "export function f() { const g = new G(); return g.get_p() * 10000 + g.p * 1000 + g.get_p_() * 100 + g.get_q(5) * 10 + g.q; }";

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrClassType ClassOf(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(type => type.Name == name);

  private static string[] Messages(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Module, Is.Null);
    return [.. result.Diagnostics.Select(diagnostic => diagnostic.Message)];
  }

  [TestCase(Fields, 2622)]
  [TestCase(Methods, 4081)]
  [TestCase(Accessors, 4070)]
  [TestCase(TwoKinds, 6020)]
  [TestCase(ThreeLevels, 321)]
  [TestCase(Specialised, 6080)]
  [TestCase(Statics, 4567)]
  [TestCase(SetBesideAccessor, 592006)]
  [TestCase(MethodsFirst, 74253)]
  public void EachClassHasItsOwn_AsInNode(string source, double expected) {
    var module = Import(source);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(expected), "interpreter");
    var text = LegalizedCSharp.Emit(module)[0].Content;
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.CompileSource(text).Method("f").Invoke(null, [])), Is.EqualTo(expected), text);
  }

  [Test]
  public void AFieldOfBothClasses_KeepsItsNameInBoth() {
    var module = Import(Fields);
    Assert.That(new[] { "P", "Q" }.Select(name => ClassOf(module, name).Fields.Single()).Select(field => (field.Name, field.Visibility)),
      Is.All.EqualTo(("_z", IrVisibility.Private)));
  }

  /// <summary>A private static field is its class's alone, as a private field of an object is: two of one name hide nothing (CS0108).</summary>
  [Test]
  public void AStaticFieldOfBothClasses_IsPrivateInBoth()
    => Assert.That(new[] { "P", "Q" }.Select(name => ClassOf(Import(Statics), name).StaticFields.Single().Visibility), Is.All.EqualTo(IrVisibility.Private));

  /// <summary>A target that looks a method up by name in the class of the object, as the JVM, would run the derived class's for the base class's.</summary>
  [Test]
  public void AMethodOrAnAccessorOfBothClasses_IsNamedApart() {
    var methods = Import(Methods);
    Assert.That((ClassOf(methods, "P").Methods[0].Name, ClassOf(methods, "Q").Methods[0].Name), Is.EqualTo(("_s", "_s$Q")));
    var accessors = Import(Accessors);
    Assert.That((ClassOf(accessors, "P").Properties.Single().Name, ClassOf(accessors, "Q").Properties.Single().Name), Is.EqualTo(("_v", "_v$Q")));
  }

  [Test]
  public void ANameOfUnrelatedClasses_IsNotTouched() {
    var module = Import("class P { " + I + "#s() { return 1; } " + I + "p() { return this.#s(); } }\nclass Q { " + I + "#s() { return 2; } " + I + "q() { return this.#s(); } }\n"
      + "export function f() { return new P().p() * 10 + new Q().q(); }");
    Assert.That(ClassOf(module, "Q").Methods.Select(method => method.Name), Is.EqualTo(new[] { "_s", "q" }));
  }

  [Test]
  public void ARefusal_SpellsTheNameAsTheSourceDoes()
    => Assert.That(Messages("class P { #z = 1; p() { return this.#z; } }\nclass Q extends P { #z; constructor() { super(); this.#z = 5; } q() { return this.#z++; } }\n"
      + "export function f() { const q = new Q(); return q.p() + q.q(); }"), Has.Some.Contains("#z").And.All.Not.Contains("\u001F"));

  /// <summary>What stays refused: a public member declared again in another kind, a hierarchy that loops, and a class inside a method, which has the name for itself.</summary>
  [TestCase("export class A { m() { return 1; } } export class B extends A { get m() { return 2; } } export function f() { return 1; }", "the member m of a base class declared again")]
  [TestCase("export class P extends Q { #z = 1; } export class Q extends P { #z = 2; } export function f() { return 1; }", "a class that extends itself")]
  [TestCase("class P { #z = 1; p() { return this.#z; } } class Q extends P { #z; constructor() { super(); this.#z = 2; } q() { class N { #z = 3; n() { return this.#z; } } return new N().n() + this.#z; } } "
    + "export function f() { return new Q().q(); }", "")]
  public void WhatHasNoForm_StaysRefused(string source, string what) => Assert.That(Messages(source), Has.Some.Contains(what));

  /// <summary>The compiler gives a property the methods get_p() and set_p(v) (CS0082), so the C# method of that name and those parameters moves, past a name that is taken.</summary>
  [Test]
  public void InCSharp_OnlyAMethodInTheWayOfAnAccessor_Moves() {
    var text = LegalizedCSharp.Emit(Import(MethodsFirst))[0].Content;
    Assert.That(text, Does.Contain(" get_p__()").And.Contain(" get_p_()").And.Contain(" get_q(int k)").And.Not.Contain(" get_p()"));
  }

  /// <summary>An arrow function that writes what it captures is a nested function of JavaScript, whose own <c>this</c> is not the method's (#4953).</summary>
  [TestCase("es5")]
  [TestCase("es2015")]
  [TestCase("es2022")]
  public void ANestedFunction_ReadsTheObjectOfTheMethod(string level) {
    var module = Import("export class Q { constructor() { /** @type {int32} */ this.z = 5; } " + I + "mine() { let sum = 0; const add = () => { const one = () => this.z; sum = sum + one(); }; add(); add(); return sum + this.z; } }\n"
      + "export function f() { return new Q().mine(); }");
    // The optimizer tells which closures are functions of their scope, which are written as nested functions.
    var text = LegalizedJavaScript.Emit(IrPassPipeline.Default.Run(module, new OptimizerOptions()).Module, JavaScriptProfile.Parse(level)).Single().Content;
    Assert.That(text, Does.Contain("$self = this;").And.Contain("$self.z").And.Contain("sum + this.z"));
    Assert.That(GeneratedJavaScript.Problems(text, JavaScriptProfile.Parse(level)), Is.Empty);
  }

  [Test]
  public void AnArrowFunction_KeepsThis() {
    var module = Import("export class Q { constructor() { /** @type {int32} */ this.z = 5; } " + I + "mine() { const one = () => this.z; return one() + one(); } }\nexport function f() { return new Q().mine(); }");
    Assert.That(LegalizedJavaScript.Emit(module, JavaScriptProfile.Parse("es2022")).Single().Content, Does.Contain("=> this.z").And.Not.Contain("$self"));
  }

}
