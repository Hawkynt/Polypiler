using System;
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
/// A virtual call during construction runs only the branches its constant arguments choose (#2827), as the framework's
/// <c>this.tagSize = 0</c> runs <c>aead/aes-ccm.js</c>'s setter, which reads a field of the derived class only where the size is
/// not 0: the store of 0 cannot tell C#'s order of initialisation from JavaScript's, a store of 1 could. The expected values are
/// node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptConstructionBranchTests {

  private const string Guarded = """
    class Base {
      constructor() { this.tagSize = 0; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        if (size !== 0) {
          if (this.sizes.length === 0) throw new Error('none');
        }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private const string Equal = """
    class Base {
      constructor() { this.tagSize = 0; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        if (size === 0) { this._t = 3; } else { if (this.sizes.length === 0) throw new Error('none'); }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private const string Negated = """
    class Base {
      constructor() { this.tagSize = 0; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        if (!(size !== 0)) { } else { if (this.sizes.length === 0) throw new Error('none'); }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private const string MinusZero = """
    class Base {
      constructor() { this.tagSize = -0; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        if (size !== 0) { if (this.sizes.length === 0) throw new Error('none'); }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private const string One = """
    class Base {
      constructor() { this.tagSize = 1; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        if (size !== 0) { if (this.sizes.length === 0) throw new Error('none'); }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private const string Assigned = """
    class Base {
      constructor() { this.tagSize = 0; }
    }
    class D extends Base {
      constructor() { super(); this.sizes = [4, 8]; this._t = 16; }
      /** @param {number} size */
      set tagSize(size) {
        size = size + 0; if (size !== 0) { if (this.sizes.length === 0) throw new Error('none'); }
        this._t = size ? size : 16;
      }
      /** @returns {number} */
      get tagSize() { return this._t; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const d = new D(); const a = d.tagSize; d.tagSize = k; return a * 100 + d.tagSize; }
    """;

  private static string Outcome(string source, double k) {
    var imported = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var interpreted = PrototypeFixture.InterpretedOutcome(imported.Module!, new PrototypeCall("f", [k]));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(PrototypeFixture.InvokedOutcome(compiled.Method("f"), new PrototypeCall("f", [k])), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the branch that reads a derived field is dead for the 0 the base stores -
  /// behind !==, behind === with an else, behind a negated test, and for -0, which equals 0.
  /// </summary>
  [TestCase(nameof(Guarded), 8, "1608")]
  [TestCase(nameof(Guarded), 0, "1616")]
  [TestCase(nameof(Equal), 8, "1608")]
  [TestCase(nameof(Negated), 8, "1608")]
  [TestCase(nameof(MinusZero), 8, "1608")]
  public void ADeadBranch_LetsTheSetterRun(string name, double k, string expected) => Assert.That(Outcome(Source(name), k), Is.EqualTo(expected));

  /// <summary>Error paths: the base stores 1, so the branch runs and reads the derived field (node throws), and a setter that assigns its parameter: both stay refused.</summary>
  [TestCase(nameof(One))]
  [TestCase(nameof(Assigned))]
  public void ALiveBranch_IsRefused(string name)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", Source(name)).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("during construction"));

  private static string Source(string name) => name switch {
    nameof(Guarded) => Guarded,
    nameof(Equal) => Equal,
    nameof(Negated) => Negated,
    nameof(MinusZero) => MinusZero,
    nameof(One) => One,
    _ => Assigned
  };
}
