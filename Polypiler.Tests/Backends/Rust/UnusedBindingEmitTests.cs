using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The bindings of the emitted Rust nothing reads (#2880): a parameter takes a leading <c>_</c>, a local goes with its
/// stores, a stored value that may do something stays as <c>let _ = v;</c>, and whatever names a binding otherwise
/// keeps it as it is.
/// </summary>
[TestFixture]
public sealed class UnusedBindingEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("unused.mjs", source).Module!));

  [Test]
  public void ATemporaryOnlyTheMessageOfAThrowReads_IsGone() {
    var text = Emitted("class A { constructor() { this.name = null; } }\n/** @param {int32} k @returns {int32} */\nexport function f(k) { const a = new A(); a.name = 'x'; if (k > 3) throw new Error(`duplicate '${a.name}'`); return k + 1; }");
    Assert.That(text, Does.Contain("if k > 3 {\n        panic!(\"Exception\");"), text);
    Assert.That(text, Does.Not.Match(@"let t\d"), text);
    Assert.That(text, Does.Not.Contain("let _ ="), text);
  }

  [Test]
  public void AParameterTheBodyDoesNotRead_IsNamedWithAnUnderscore() {
    var text = Emitted("/** @param {int32} k @param {string} label @returns {int32} */\nfunction check(k, label) { if (k > 5) throw new Error(`bad ${k} in '${label}'`); return k * 2; }\n/** @param {int32} x @returns {int32} */\nexport function f(x) { return check(x, 'y'); }");
    Assert.That(text, Does.Contain("fn check(k: i32, _label: "), text);
    Assert.That(text, Does.Contain("check(x, "), text);
  }

  [Test]
  public void AParameterReadOnlyInAClosure_IsKept() {
    var text = Emitted("/** @param {int32} a @param {int32} b @returns {int32} */\nexport function f(a, b) { const g = (v) => v + b; return g(a); }");
    Assert.That(text, Does.Not.Contain("_b"), text);
  }

  [Test]
  public void ALocalReadOnOneBranch_IsKept() {
    var text = Emitted("/** @param {int32} k @returns {int32} */\nexport function f(k) { let t = 0; t = k * 3; if (k > 2) return t; return 1; }");
    Assert.That(text, Does.Contain("t = "), text);
    Assert.That(text, Does.Contain("return t;"), text);
  }

  [Test]
  public void AnOverrideThatDoesNotReadAParameter_HasTheUnderscoreInItsBodyOnly() {
    var text = Emitted("class B { /** @param {int32} v @returns {int32} */ m(v) { return v + 1; } }\nclass C extends B { /** @param {int32} v @returns {int32} */ m(v) { return 5; } }\n/** @param {B} o @param {int32} k @returns {int32} */\nfunction call(o, k) { return o.m(k); }\n/** @param {int32} k @returns {int32} */\nexport function f(k) { return call(new C(), k) + call(new B(), k); }");
    Assert.That(text, Does.Contain("fn c_m(_this: &C, _v: i32)"), text);
    Assert.That(text, Does.Contain("fn m(&self, v: i32) -> f64 {\n        c_m(self, v)"), text);
    Assert.That(text, Does.Contain("fn m(&self, v: i32) -> f64 {\n        b_m(self, v)"), text);
  }

  [Test]
  public void AStoreOfACall_KeepsTheCall() {
    var body = new RsBlock([
      new RsLet("t", true, "i32", null),
      new RsExpressionStatement(new RsAssign(new RsPath("t"), "=", new RsCall(new RsPath("side"), []))),
      new RsLet("u", false, "i32", new RsLiteral("1")),
      new RsLet("w", false, "i32", new RsMethodCall(new RsPath("x"), "clone", [])),
      new RsLet("r", false, null, new RsReference(false, new RsParenthesized(new RsString("s")))),
      new RsLet("c", false, null, new RsMethodCall(new RsPath("x"), "len", [])),
      new RsExpressionStatement(new RsMacro("panic", [new RsString("Exception")])),
    ], null);
    var function = RustUnusedBindings.Function(new RsFunction("f", "", [new RsParameter("x", "Vec<u8>"), new RsParameter("_y", "i32")], null, body));
    var text = Polypiler.Core.Backends.Rust.Printing.RustPrinter.Print(function);
    Assert.That(text, Does.Contain("let _ = side();"), text);
    Assert.That(text, Does.Not.Contain("let u"), text);
    Assert.That(text, Does.Not.Contain("let w"), text);
    Assert.That(text, Does.Not.Contain("let r"), text);
    Assert.That(text, Does.Contain("let _ = x.len();"), text);
    Assert.That(text, Does.Not.Contain("t ="), text);
    Assert.That(text, Does.Contain("x: Vec<u8>"), text);
    Assert.That(text, Does.Contain("_y: i32"), text);
    Assert.That(text, Does.Not.Contain("__y"), text);
  }

  [Test]
  public void AStoreThatIsNoStatement_KeepsItsLocal() {
    var body = new RsBlock([new RsLet("t", true, "i32", new RsLiteral("0"))], new RsAssign(new RsPath("t"), "=", new RsLiteral("2")));
    var function = new RsFunction("f", "", [], null, body);
    Assert.That(RustUnusedBindings.Function(function), Is.SameAs(function));
  }

  [Test]
  public void ALocalWithAnUnderscore_IsLeftAsItIs() {
    var body = new RsBlock([new RsLet("_t", false, "i32", new RsCall(new RsPath("side"), []))], null);
    var function = new RsFunction("f", "", [], null, body);
    Assert.That(RustUnusedBindings.Function(function), Is.SameAs(function));
  }

  [Test]
  public void AFunctionWithoutABody_IsLeftAsItIs() {
    var declared = new RsFunction("f", "", [new RsParameter("x", "i32")], null, new RsBlock([], null) { IsDeclaration = true });
    var file = new RsFile([], [], [new RsTrait("T", "pub", [], [declared])]);
    Assert.That(((RsFunction)((RsTrait)RustUnusedBindings.Run(file).Items[0]).Items[0]).Parameters[0].Name, Is.EqualTo("x"));
  }

  [TestCase("self")]
  [TestCase("mut x")]
  public void AParameterThatIsNoPlainName_IsKept(string name) {
    var function = new RsFunction("f", "", [new RsParameter(name, "i32")], null, RsBlock.Empty);
    Assert.That(RustUnusedBindings.Function(function).Parameters[0].Name, Is.EqualTo(name));
  }

}
