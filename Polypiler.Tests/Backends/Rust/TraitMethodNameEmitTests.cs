using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A method of the source named as a method the standard prelude gives every <c>Rc</c>, <c>Clone()</c> of
/// asymmetric/hawk.js's SHAKE256 sponge (#3223): Rust resolves <c>sponge.clone()</c> on the <c>Rc</c> before it looks
/// through it, which shares the object where the source copies it. Such a method keeps its name and is called by its
/// path, <c>Counter::clone(&amp;*a)</c>, which reaches the class's own.
/// </summary>
[TestFixture]
public sealed class TraitMethodNameEmitTests {

  private static string Source(string method) => $$"""
    class Counter {
      constructor() {
        /** @type {int32} */
        this.count = 0;
      }
      /** @returns {Counter} */
      {{method}}() {
        const copy = new Counter();
        copy.count = this.count;
        return copy;
      }
      /** @returns {Counter} */
      bump() { this.count = this.count + 1; return this; }
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const a = new Counter(); a.count = n; const b = a.{{method}}(); const c = b.bump(); c.bump(); return a.count * 10 + b.count; }
    /** @param {int32} n @returns {int32} */
    export function g(n) {
      /** @type {Counter} */
      let a = null;
      if (n > 0) a = new Counter();
      const b = a.{{method}}();
      b.bump();
      return a.count * 10 + b.count;
    }
    """;

  private static string Emitted(string method) {
    var module = JavaScriptFrontend.Import("counter.mjs", Source(method)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [TestCase("clone", "clone")]
  [TestCase("Clone", "clone")]
  [TestCase("toOwned", "to_owned")]
  [TestCase("asRef", "as_ref")]
  [TestCase("into", "into")]
  [TestCase("typeId", "type_id")]
  [TestCase("eq", "eq")]
  [TestCase("drop", "drop")]
  public void AMethodNamedAsAMethodOfRc_IsCalledByItsPath(string method, string rust) {
    var text = Emitted(method);
    Assert.That(text, Does.Contain($"pub fn {rust}("));
    Assert.That(text, Does.Match($@"Counter::{rust}\(&a\b"));
    Assert.That(text, Does.Not.Contain($"a.{rust}()"));
  }

  [Test]
  public void AMethodNamedAsAMethodOfRc_OfAnObjectThatMayBeNull_IsCalledByItsPathOnTheClass()
    => Assert.That(Emitted("clone"), Does.Contain("Counter::clone(Rc::as_ref(ply_non_null(&a)))"));

  [TestCase("copy", "copy")]
  [TestCase("dropAll", "drop_all")]
  public void AMethodOfAnyOtherName_IsCalledOnItsObject(string method, string rust)
    => Assert.That(Emitted(method), Does.Contain($"a.{rust}()").And.Not.Contain($"Counter::{rust}("));

  /// <summary>A method named <c>drop</c> of an object that is no <c>Rc</c> (#4175): the struct has no destructor, so the call stays a method call.</summary>
  [Test]
  public void AMethodNamedDrop_OfAPlainStruct_IsCalledOnItsObject() {
    const string source = """
      class H {
        constructor() { /** @type {int32} */ this.n = 1; }
        drop() { this.n = 0; }
      }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const h = new H(); if (n > 1) h.drop(); return h.n; }
      """;
    var module = JavaScriptFrontend.Import("h.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("pub struct H {").And.Contain("h.drop();").And.Not.Contain("H::drop("));
  }

  /// <summary>A free function named <c>drop</c> beside a method of that name (#4175): the function keeps its own name.</summary>
  [Test]
  public void AFreeFunctionNamedDrop_KeepsItsName() {
    const string source = """
      class H {
        constructor() { /** @type {int32} */ this.n = 1; }
        drop() { this.n = 0; }
      }
      /** @param {H} h @returns {int32} */
      function drop(h) { h.drop(); return h.n; }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const h = new H(); const k = h; return n > 1 ? drop(k) : h.n; }
      """;
    var module = JavaScriptFrontend.Import("h.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("fn drop(h: &Rc<H>) -> i32").And.Contain("drop(&k)").And.Contain("H::drop(").And.Not.Contain(".drop()"));
  }

}
