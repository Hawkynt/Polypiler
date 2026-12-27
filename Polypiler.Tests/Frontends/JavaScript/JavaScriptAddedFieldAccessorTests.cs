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
/// A store through a base class that declares no such key runs the setter a derived class declares
/// (#2412), as <c>crypto/aeswrap.js</c> keys the cipher it creates through <c>IAlgorithmInstance</c>: the
/// field the store adds (#2378) is a virtual property the derived getter and setter override (#1402).
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptAddedFieldAccessorTests {

  private const string Source = """
    class Base { constructor() { this.n = 0; } }
    class K extends Base {
      constructor() { super(); this._k = null; }
      /** @param {uint8[]} v */
      set key(v) { this._k = v; this.n = v ? v.length * 10 : -1; }
      get key() { return this._k ? this._k.slice(1) : null; }
    }
    class L extends Base {
      constructor() { super(); this._k = null; }
      /** @param {uint8[]} v */
      set key(v) { this._k = v; this.n = 7; }
      get key() { return this._k; }
    }
    function make(m) { if (m > 1) return new L(); if (m > 0) return new K(); return new Base(); }
    export function f(m) { const a = make(m); /** @type {uint8[]} */ const k = [1, 2, m & 255]; a.key = k; return a.n * 100 + a.key.length; }
    """;

  /// <summary>
  /// Happy path and equivalence classes: the setter and getter of either derived class run; boundary: an
  /// object of the base class itself takes the plain property.
  /// </summary>
  [TestCase(2, 703.0)]
  [TestCase(1, 3002.0)]
  [TestCase(0, 3.0)]
  [TestCase(-2, 3.0)]
  public void StoreThroughTheBase_RunsTheSetterOfTheObjectsClass(int argument, double expected) {
    var imported = JavaScriptFrontend.Import("added.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    object[] given = [imported.Module!.Functions.Single(candidate => candidate.Name == "f").Parameters[0].Type == IrType.I32 ? argument : (double)argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, given)), Is.EqualTo(expected));
  }

  private const string AnyValue = """
    class Base { constructor() { this.n = 0; } }
    class H extends Base {
      constructor() { super(); this._h = ''; }
      /** @param {string} v */
      set hash(v) { this._h = v; this.n = 1; }
      get hash() { return this._h; }
    }
    function make(m) { if (m > 0) return new H(); return new Base(); }
    export function f(m) { const a = make(m); if (m > 1) a.hash = 'x'; else a.hash = 3; return a.n; }
    """;

  /// <summary>
  /// Equivalence class of #2570: values of two kinds stored through the base class make the field one of any value, which the
  /// setter's stated string, a hint, takes as well - node's 1 for the string and the number, 0 for the base object.
  /// </summary>
  [TestCase(2, 1.0)]
  [TestCase(1, 1.0)]
  [TestCase(0, 0.0)]
  public void AccessorOverAFieldOfAnyValue_TakesAnyValue(int argument, double expected) {
    var imported = JavaScriptFrontend.Import("any.mjs", AnyValue);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    object[] given = [imported.Module!.Functions.Single(candidate => candidate.Name == "f").Parameters[0].Type == IrType.I32 ? argument : (double)argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Error path: under <c>--jsdoc-contracts</c> the string accessor over the field of any value is refused by name.</summary>
  [Test]
  public void AccessorOverAFieldOfAnyValue_IsRefusedUnderAContract() {
    var imported = JavaScriptFrontend.Import("any.mjs", AnyValue, contracts: true);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'the accessor hash of the type string over a field of the type any value' is not supported yet"));
  }

  /// <summary>Error path: a derived class with a setter alone over the field the store adds is refused by name.</summary>
  [Test]
  public void SetterAlone_IsNoProperty() {
    var imported = JavaScriptFrontend.Import("alone.mjs", Source.Replace("  get key() { return this._k; }", "", StringComparison.Ordinal));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains("a setter of key without a getter over a field of its base class"));
  }

}
