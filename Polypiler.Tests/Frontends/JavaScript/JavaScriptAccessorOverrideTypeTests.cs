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
/// A getter of a derived class that gives another type than the getter it replaces (#4158, block/darkcrypt-cartman2x.js's
/// <c>get key() { return this._hasKey ? true : null; }</c> over the key bytes of <c>IBlockCipherInstance</c>): JavaScript finds the
/// getter of the object's class first (ECMA-262 §10.1.8), so a read through the derived class gives the derived type. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptAccessorOverrideTypeTests {

  private const string Classes = """
    class Instance {
      constructor() { /** @type {uint8[]} */ this._key = null; }
      /** @param {uint8[]} k */
      set key(k) { this._key = k; }
      /** @returns {uint8[]} */
      get key() { return this._key; }
      /** @returns {int32} */
      Result() { if (!this.key) throw new Error('Key not set'); return this._key.length; }
    }
    class Cartman extends Instance {
      constructor() { super(); /** @type {boolean} */ this._hasKey = false; /** @type {int32} */ this.n = 0; }
      /** @param {uint8[]|null} k */
      set key(k) { if (!k) { this._hasKey = false; return; } this.n = k.length; this._hasKey = k.length > 0; }
      /** @returns {uint8[]|null} */
      get key() { return this._hasKey ? true : null; }
      /** @returns {int32} */
      Result() { if (!this._hasKey) throw new Error('Key not set'); return this.n; }
    }
    /** @param {int32} n @returns {uint8[]} */
    function make(n) { /** @type {uint8[]} */ const k = []; for (let i = 0; i < n; ++i) k.push(i); return k; }
    """;

  private const string Source = Classes + """

    /** @param {int32} n @returns {int32} */
    export function run(n) { const c = new Cartman(); c.key = make(n); return c.key === true ? 1 : 0; }
    /** @param {int32} n @returns {int32} */
    export function isNull(n) { const c = new Cartman(); c.key = make(n); return c.key === null ? 1 : 0; }
    /** @param {int32} n @returns {int32} */
    export function base(n) { const i = new Instance(); i.key = make(n); return i.key.length; }
    /** @param {int32} n @returns {int32} */
    export function result(n) { const c = new Cartman(); c.key = make(n); try { return c.Result(); } catch (e) { return -1; } }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("cartman.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence: the derived getter gives its flag or null, the base getter still gives the bytes, and the
  /// base method that reads the getter is one the derived class replaces.
  /// </summary>
  [TestCase("run", 1, 1, TestName = "TheDerivedGetter_GivesTrueWhereAKeyIsSet")]
  [TestCase("run", 0, 0, TestName = "TheDerivedGetter_GivesNoTrueWhereTheKeyIsEmpty")]
  [TestCase("isNull", 0, 1, TestName = "TheDerivedGetter_GivesNullWhereTheKeyIsEmpty")]
  [TestCase("isNull", 3, 0, TestName = "TheDerivedGetter_GivesNoNullWhereAKeyIsSet")]
  [TestCase("base", 3, 3, TestName = "TheBaseGetter_StillGivesTheBytes")]
  [TestCase("result", 3, 3, TestName = "AMethodTheDerivedClassReplaces_ReadsNoBaseGetterOfIt")]
  [TestCase("result", 0, -1, TestName = "AMethodTheDerivedClassReplaces_ThrowsWithoutAKey")]
  public void AGetterOfAnotherType(string function, int n, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [n])), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Error path: a read through the base class of an object that may be of the derived class, where node finds the derived getter,
  /// stays refused; so does one in a method of the base class the derived class reaches through <c>super</c>.
  /// </summary>
  [TestCase("/** @param {int32} n @returns {int32} */ export function viaBase(n) { /** @type {Instance} */ const i = new Cartman(); i.key = make(n); return i.key === null ? 1 : 0; }",
    TestName = "AReadThroughTheBaseClass_IsRefused")]
  [TestCase("/** @param {int32} n @returns {int32} */ export function viaSuper(n) { const c = new Cartman(); c.key = make(n); return c.Base(); }",
    TestName = "AReadInABaseMethodTheDerivedClassCallsThroughSuper_IsRefused")]
  public void AReadThatMayReachTheDerivedGetter_IsRefused(string function) {
    var source = Classes.Replace("Result() { if (!this._hasKey)", "Base() { return super.Result(); }\n  /** @returns {int32} */\n  Result() { if (!this._hasKey)", StringComparison.Ordinal);
    var imported = JavaScriptFrontend.Import("refused.mjs", source.ReplaceLineEndings("\n") + "\n" + function);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contain("whose objects may be Cartman"));
  }

  /// <summary>Exception: a derived class with only a setter of a key whose getter it inherits is refused as before.</summary>
  [Test]
  public void ASetterAloneOverAnInheritedPair_IsRefusedAsBefore() {
    var imported = JavaScriptFrontend.Import("alone.mjs", """
      class Instance { constructor() { /** @type {uint8[]} */ this._key = null; } /** @param {uint8[]} k */ set key(k) { this._key = k; } /** @returns {uint8[]} */ get key() { return this._key; } }
      class Alone extends Instance { /** @param {uint8[]} k */ set key(k) { this._key = k; } }
      /** @returns {int32} */
      export function run() { const a = new Alone(); a.key = [1]; return 1; }
      """);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contain("hides the other accessor of its base class"));
  }

}
