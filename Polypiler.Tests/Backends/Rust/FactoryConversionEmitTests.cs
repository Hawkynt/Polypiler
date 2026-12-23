using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A class whose objects a function gives out as its base class (#2487), the shape of a Cipher algorithm's
/// <c>CreateInstance</c>: where it has public members of its own, <c>PlyObject</c> converts to it, so that whoever holds
/// the trait object reaches them; where all of its members are the base's, it gets no conversion.
/// </summary>
[TestFixture]
public sealed class FactoryConversionEmitTests {

  private static string Emitted(string own) {
    var module = JavaScriptFrontend.Import("factory.mjs", $$"""
      class Base {
        constructor() { /** @type {number} */ this.n = 0; }
        /** @returns {number} */
        value() { return this.n; }
      }
      class Made extends Base {
        constructor() { super(); /** @type {number} */ this.k = 1; }
        /** @returns {number} */
        value() { return this.n + this.k; }
        {{own}}
      }
      class Maker {
        /** @returns {Base} */
        make() { return new Base(); }
      }
      class MadeMaker extends Maker {
        /** @returns {Base} */
        make() { return new Made(); }
      }
      /** @param {Maker} m @param {number} x @returns {number} */
      function use(m, x) { const o = m.make(); o.n = x; return o.value(); }
      /** @param {number} x @returns {number} */
      export function f(x) { return use(new MadeMaker(), x) + use(new Maker(), x); }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AClassGivenOutAsItsBase_WithASetterOfItsOwn_IsConvertedTo() {
    var text = Emitted("/** @param {number} v */ set key(v) { this.k = v; }");
    Assert.That(text, Does.Contain("fn into_made(self: Rc<Self>) -> Option<Rc<Made>>;"));
  }

  [Test]
  public void AClassGivenOutAsItsBase_WithNothingOfItsOwn_IsNotConvertedTo()
    => Assert.That(Emitted(""), Does.Not.Contain("into_made"));

}
