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
/// A top-level <c>new Array(n)</c> the top level fills (#2500): it is a variable of the module, as an array literal is, and the
/// statements that fill it run in the module's initializer; <c>a.fill(v)</c> as a statement stores <c>v</c> into the elements of the
/// Array a variable holds, so they take its type. Deflate's fixed distance-code lengths are built this way. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptModuleArrayFillTests {

  private const string Source = """
    const FILLED = new Array(30);
    FILLED.fill(5);
    const RAMP = new Array(4);
    for (let i = 0; i < 4; ++i) RAMP[i] = i * 3;
    const NONE = new Array(0);
    NONE.fill(9);
    const ONE = new Array(1);
    ONE.fill(7);
    export function filled(i) { return FILLED[i] + 1; }
    export function ramp(i) { return RAMP[i]; }
    export function sizes() { return NONE.length * 100 + ONE.length * 10 + ONE[0]; }
    export function local(n) { const t = new Array(n); t.fill(2); let s = 0; for (let i = 0; i < n; i++) s += t[i] + 1; return s; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("tables.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a module array filled by <c>fill</c> and one by a loop of stores, read at the
  /// first and the last element; arrays of length 0 and 1; <c>fill</c> of a local of none, one and five elements.
  /// </summary>
  [TestCase("filled", 0.0, 6.0)]
  [TestCase("filled", 29.0, 6.0)]
  [TestCase("ramp", 0.0, 0.0)]
  [TestCase("ramp", 3.0, 9.0)]
  [TestCase("local", 0.0, 0.0)]
  [TestCase("local", 1.0, 3.0)]
  [TestCase("local", 5.0, 15.0)]
  public void FilledArray_HoldsTheValue(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries: an empty module array filled, and one of a single element.</summary>
  [Test]
  public void FilledArray_OfNoneAndOneElement() {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "sizes", [])), Is.EqualTo(17.0));
    Assert.That(Convert.ToDouble(_compiled.Method("sizes").Invoke(null, [])), Is.EqualTo(17.0));
  }

  /// <summary>Equivalence class: the module array is a global of the module, which its initializer fills.</summary>
  [Test]
  public void FilledArray_IsAGlobalOfTheModule()
    => Assert.That(_imported.Module!.Globals.Select(global => global.Name), Is.SupersetOf(new[] { "FILLED", "RAMP", "NONE", "ONE" }));

  /// <summary>Error path: a read past the length is the documented out-of-bounds read, a NaN, not a refusal.</summary>
  [Test]
  public void FilledArray_ReadPastItsLength_IsNaN() {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "filled", [30.0])), Is.NaN);
    Assert.That(Convert.ToDouble(_compiled.Method("filled").Invoke(null, [30.0])), Is.NaN);
  }

}
