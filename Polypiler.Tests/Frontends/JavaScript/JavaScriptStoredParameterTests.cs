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
/// An undeclared parameter of a method a call of the file passes, which the method only stores into fields or passes on to a
/// function of the file (<c>this.d = k</c>, <c>super(algorithm)</c>), takes what those calls pass rather than being a double
/// that then clashes with the object or array the calls pass (ADR 0300). Where the calls pass a number or nothing it stays the
/// double a caller from outside may pass. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStoredParameterTests {

  private const string Stored = """
    export class H {
      constructor() { this.d = null; }
      put(k) { this.d = k; }
      sum() { let s = 0; for (const v of this.d) s += v; return s; }
    }
    /** @returns {number} */ export function run() { const h = new H(); h.put([1, 2, 3]); return h.sum(); }
    """;

  private const string Forwarded = """
    export class Algorithm { constructor() { /** @type {number} */ this.n = 3; } }
    export class Base { constructor(algorithm) { this.algorithm = algorithm; } }
    export class Instance extends Base {
      constructor(algorithm, inverse = false) { super(algorithm); this.inverse = inverse; }
      size() { return this.algorithm.n; }
    }
    /** @returns {number} */ export function run() { return new Instance(new Algorithm()).size(); }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("stored.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string CSharp(IrModule module) => LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;

  /// <summary>Happy path and equivalence classes: an array stored by a method (node gives 6), an object stored by a base constructor that a derived one passes it on to (node gives 3).</summary>
  [TestCase(Stored, 6.0, "public void put(int[] k)")]
  [TestCase(Forwarded, 3.0, "public Instance(Algorithm algorithm")]
  public void AParameterOnlyStored_TakesWhatTheCallsPass(string source, double node, string signature) {
    var module = Imported(source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node));
    var text = CSharp(module);
    Assert.That(text, Does.Contain(signature), text);
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Boundary: calls that pass an integer, or only a value the field itself gives back, leave the double a caller from outside may pass.</summary>
  [TestCase("h.put(2)")]
  [TestCase("h.put(h.get())")]
  [TestCase("h.put(null)")]
  public void ANumberOrNothingPassed_StaysADouble(string call) {
    var module = Imported($$"""
      export class H { constructor() { this.d = 0; } put(k) { this.d = k; } get() { return this.d; } }
      /** @returns {number} */ export function run() { const h = new H(); {{call}}; return 1; }
      """);
    Assert.That(CSharp(module), Does.Contain("public void put(double").And.Match(@"public double\?? d;"));
  }

  /// <summary>Boundary: a method no call of the file passes anything keeps the double, and an array from outside stays refused at the field's other use.</summary>
  [Test]
  public void AMethodNoCallPasses_KeepsTheDouble() {
    var module = Imported("export class H { constructor() { this.d = 0; } put(k) { this.d = k; } get() { return this.d; } }\n");
    Assert.That(CSharp(module), Does.Contain("public void put(double k)"));
  }

  /// <summary>Equivalence class: a parameter the method also computes with is no stored one, so an array passed still clashes with its double.</summary>
  [Test]
  public void AParameterAlsoComputedWith_IsRefused() {
    var imported = JavaScriptFrontend.Import("stored.mjs", """
      export class H { constructor() { this.d = null; this.n = 0; } put(k) { this.d = k; this.n = k + 1; } }
      /** @returns {number} */ export function run() { const h = new H(); h.put([1, 2]); return 1; }
      """);
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.True, string.Join("; ", imported.Diagnostics));
  }

  /// <summary>Error path: calls of the file that pass both an array and an object leave the field both, which stays refused by name.</summary>
  [Test]
  public void AnArrayAndAnObjectPassed_AreRefused() {
    var imported = JavaScriptFrontend.Import("stored.mjs", """
      class A { constructor() { /** @type {number} */ this.n = 1; } }
      export class H { constructor() { this.d = null; } put(k) { this.d = k; } }
      /** @returns {number} */ export function run() { const h = new H(); h.put([1]); h.put(new A()); return 1; }
      """);
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Code == "PLY1105"), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
