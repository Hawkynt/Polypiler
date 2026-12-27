using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A base constructor that stores a property both of two sibling classes have a setter of - <c>this.aad = []</c> of
/// <c>IAeadInstance</c> under <c>aead/saturnin.js</c> - where each sibling's constructor stores the field its setter writes again
/// (#2635): the fields of the siblings are equal records once they have one name and one type, and each is looked up in its own
/// class. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSiblingSetterTests {

  private const string Siblings = """
    class Base { constructor() { this.aad = []; this.n = 0; } }
    class A extends Base {
      constructor() { super(); /** @type {uint8[]|null} */ this._aad = null; }
      /** @param {uint8[]|null} v */
      set aad(v) { let c = []; if (v) c = [...v]; this._aad = c; }
      /** @returns {uint8[]} */
      get aad() { let c = []; if (this._aad) c = [...this._aad]; return c; }
    }
    class B extends Base {
      constructor() { super(); /** @type {uint8[]|null} */ this._aad = null; }
      /** @param {uint8[]|null} v */
      set aad(v) { if (v && v.length > 2) throw new Error("long aad"); this._aad = v ? [...v] : null; }
      /** @returns {uint8[]} */
      get aad() { const none = []; return none; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const a = new A(); const b = new B(); const x = []; for (let i = 0; i < n; i++) x.push(i + 1); a.aad = x; b.aad = []; return a.aad.length * 10 + b.aad.length + (a._aad === null ? 100 : 0); }
    """;

  private const string Read = """
    class Base { constructor() { this.aad = []; this.n = 0; } }
    class A extends Base {
      constructor() { super(); this.m = this._aad ? 1 : 0; /** @type {uint8[]|null} */ this._aad = null; }
      /** @param {uint8[]|null} v */
      set aad(v) { let c = []; if (v) c = [...v]; this._aad = c; }
      /** @returns {uint8[]} */
      get aad() { let c = []; if (this._aad) c = [...this._aad]; return c; }
    }
    class B extends Base {
      constructor() { super(); /** @type {uint8[]|null} */ this._aad = null; }
      /** @param {uint8[]|null} v */
      set aad(v) { if (v && v.length > 2) throw new Error("long aad"); this._aad = v ? [...v] : null; }
      /** @returns {uint8[]} */
      get aad() { const none = []; return none; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const a = new A(); const b = new B(); const x = []; for (let i = 0; i < n; i++) x.push(i + 1); a.aad = x; b.aad = []; return a.aad.length * 10 + b.aad.length + (a._aad === null ? 100 : 0); }
    """;

  /// <summary>Happy path and boundaries (an aad of no byte, one, three): both siblings' fields have one type, and the module translates.</summary>
  [TestCase(0.0, 0.0)]
  [TestCase(1.0, 10.0)]
  [TestCase(3.0, 30.0)]
  public void SiblingsRenewingEqualFields_Translate(double n, double node) {
    var imported = JavaScriptFrontend.Import("siblings.mjs", Siblings, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var fields = imported.Module!.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Where(field => field.Name == "_aad").ToList();
    Assert.That(fields, Has.Count.EqualTo(2));
    Assert.That(fields[0], Is.EqualTo(fields[1]));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Error path: a sibling whose constructor reads what the setter wrote before it stores the field again stays refused.</summary>
  [Test]
  public void ASiblingReadingTheFieldFirst_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("siblings.mjs", Read, null).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("a call of an overridden method on 'this' during construction"));
}
