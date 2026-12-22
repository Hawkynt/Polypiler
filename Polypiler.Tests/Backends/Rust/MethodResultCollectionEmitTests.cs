using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A collection a method gives (#2491) is a new one, as the result of a function is: a variable or a
/// result takes it as it comes, and a callee borrows it for the statement. The shape is a Cipher generator's
/// <c>Result() { return this.NextBytes(size); }</c>, where <c>NextBytes</c> overrides the base class's.
/// A collection a second variable still holds stays refused.
/// </summary>
[TestFixture]
public sealed class MethodResultCollectionEmitTests {

  private static string Emitted(string body) {
    var module = JavaScriptFrontend.Import("generator.mjs", $$"""
      class B {
        /** @param {number} count @returns {uint8[]} */
        NextBytes(count) { throw new Error('NextBytes() not implemented'); }
      }
      class G extends B {
        constructor() { super(); /** @type {int32} */ this.size = 0; /** @type {int32} */ this.state = 1; }
        /** @param {number} length @returns {uint8[]} */
        NextBytes(length) {
          /** @type {uint8[]} */ const output = [];
          for (let i = 0; i < length; ++i) { this.state = (this.state * 7 + 3) & 255; output.push(this.state & 255); }
          return output;
        }
        {{body}}
      }
      /** @param {uint8[]} l @returns {number} */
      function count(l) { return l.length; }
      /** @param {number} n @returns {number} */
      export function f(n) { const g = new G(); g.size = n; return g.Total(); }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AResultOfAnOverriddenMethod_IsReturnedAsItComes() {
    var text = Emitted("/** @returns {uint8[]} */ Result() { const size = this.size ? this.size : 32; return this.NextBytes(size); } /** @returns {number} */ Total() { return this.Result().length; }");
    Assert.That(text, Does.Contain("B::next_bytes(this, size)\n}"));
  }

  [Test]
  public void AResultOfAnOverriddenMethod_IsHeldByAVariable() {
    var text = Emitted("/** @returns {number} */ Total() { /** @type {uint8[]} */ const bytes = this.NextBytes(this.size); bytes.push(1); return bytes.length; }");
    Assert.That(text, Does.Contain("let mut bytes: Vec<u8> = B::next_bytes(this, this.size.get());"));
  }

  [Test]
  public void AResultOfAnOverriddenMethod_IsLentToAFunction() {
    var text = Emitted("/** @returns {number} */ Total() { return count(this.NextBytes(this.size)); }");
    Assert.That(text, Does.Contain("count(&B::next_bytes(this, this.size.get()))"));
  }

  [Test]
  public void AChoiceOfTwoResultsOfMethods_IsHeldByAVariable() {
    var text = Emitted("/** @returns {number} */ Total() { /** @type {uint8[]} */ const bytes = this.size > 4 ? this.NextBytes(4) : this.NextBytes(this.size); return bytes.length; }");
    Assert.That(text, Does.Contain("let bytes: Vec<u8> = if this.size.get() > 4.0 {"));
  }

  [Test]
  public void ACollectionASecondVariableStillHolds_IsRefused() {
    var module = JavaScriptFrontend.Import("held.mjs", """
      /** @param {uint8[]} l @returns {number} */
      function count(l) { return l.length; }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[]} */ const a = [n]; /** @type {uint8[]} */ let b = [1]; b = a; b.push(2); return count(a) + b.length; }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(diagnostic => diagnostic.Message), Has.Some.Contain("'a collection held by two variables'"));
  }

}
