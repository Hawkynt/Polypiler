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
  public void AMethodNamedAsAMethodOfRc_IsCalledByItsPath(string method, string rust) {
    var text = Emitted(method);
    Assert.That(text, Does.Contain($"pub fn {rust}("));
    Assert.That(text, Does.Match($@"Counter::{rust}\(&a\b"));
    Assert.That(text, Does.Not.Contain($"a.{rust}()"));
  }

  [Test]
  public void AMethodNamedAsAMethodOfRc_OfAnObjectThatMayBeNull_IsCalledByItsPathOnTheClass()
    => Assert.That(Emitted("clone"), Does.Contain("Counter::clone(Rc::as_ref(ply_non_null(&a)))"));

  [Test]
  public void AMethodOfAnyOtherName_IsCalledOnItsObject()
    => Assert.That(Emitted("copy"), Does.Contain("a.copy()").And.Not.Contain("Counter::copy("));

}
