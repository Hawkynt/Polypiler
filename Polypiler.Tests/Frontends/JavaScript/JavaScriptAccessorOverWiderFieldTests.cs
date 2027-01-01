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
/// A getter and a setter whose JSDoc states a narrower type than the field a store through the base class adds (#2570): the
/// field holds undefined on an object of the base class, as <c>crypto/kalynawrap.js</c> and <c>hash/shake.js</c> read
/// <c>blockSize</c> and <c>outputSize</c>, so the property is one of numbers or undefined. The stated type is a hint (#2569),
/// and the accessors take the property's type instead of being refused; under <c>--jsdoc-contracts</c> they still are. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptAccessorOverWiderFieldTests {

  private const string Source = """
    class Base {
      constructor() { /** @type {int32} */ this.n = 0; }
    }
    class Sized extends Base {
      constructor() { super(); /** @type {int32} */ this._size = 16; }
      /** @param {int32} bits */
      set size(bits) { if (bits !== 16 && bits !== 32) throw new Error("bad"); this._size = bits; }
      /** @returns {int32} */
      get size() { return this._size; }
    }
    class Named extends Base {
      constructor() { super(); /** @type {string} */ this._label = "none"; }
      /** @param {string} text */
      set label(text) { this._label = text + "!"; this.n = text.length; }
      /** @returns {string} */
      get label() { return this._label; }
    }
    /** @param {Base} b @param {number} v */
    function setSize(b, v) { b.size = v; }
    /** @param {Base} b @param {string} t */
    function setLabel(b, t) { b.label = t; }
    export function sized(v) { const s = new Sized(); setSize(s, v); return s.size + s.n; }
    export function unset() { const b = new Base(); return b.size === undefined ? -1 : b.size; }
    export function plain(v) { const b = new Base(); setSize(b, v); return b.size; }
    export function named(k) { const s = new Named(); setLabel(s, k > 0 ? "ab" : ""); return s.label.length * 10 + s.n; }
    export function untouched() { const s = new Named(); return s.label.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("wider.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: either value the setter admits, the base object never stored (undefined),
  /// the base object's plain property holding an integer and a fraction, a string property set to two characters and to none,
  /// and one the setter never ran for.
  /// </summary>
  [TestCase("sized", 32.0, 32.0)]
  [TestCase("sized", 16.0, 16.0)]
  [TestCase("unset", null, -1.0)]
  [TestCase("plain", 7.0, 7.0)]
  [TestCase("plain", 2.5, 2.5)]
  [TestCase("named", 1.0, 32.0)]
  [TestCase("named", 0.0, 10.0)]
  [TestCase("untouched", null, 4.0)]
  public void AccessorOverTheWiderField_IsNodes(string function, double? argument, double expected) {
    object[] given = argument is { } value ? [value] : [];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Error path: a value the setter rejects throws its error, as node does, the property taking the widened value first.</summary>
  [TestCase(17.0)]
  [TestCase(16.5)]
  public void RejectedValue_Throws(double argument) {
    Assert.That(() => IrInterpreter.Call(_imported.Module!, "sized", [argument]), Throws.Exception.With.Message.Contains("bad"));
    Assert.That(() => _compiled.Method("sized").Invoke(null, [argument]), Throws.InstanceOf<System.Reflection.TargetInvocationException>());
  }

  /// <summary>Error path: under <c>--jsdoc-contracts</c> the stated type is a contract, and the accessor over the wider field is refused by name.</summary>
  [Test]
  public void AccessorUnderAContract_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("wider.mjs", Source, contracts: true).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("'the accessor size of the type int32 over a field of the type float64|null' is not supported yet"));

}
