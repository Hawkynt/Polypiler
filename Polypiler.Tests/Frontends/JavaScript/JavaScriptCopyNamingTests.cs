using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The naming of the copies of a function on a module put together by hand (#2849): the functions <c>f1</c>, <c>f2</c> and
/// <c>f3</c> of one source stand in for copies of <c>f</c>, which keeps an object of a class of the file, so that the comparison of
/// two copies needs the module's types. The expected values are node's for the functions as written.
/// </summary>
[TestFixture]
public sealed class JavaScriptCopyNamingTests {

  private const string Source = """
    class Box { constructor() { /** @type {number} */ this.v = 2; } }
    /** @param {number[]} d @returns {number} */
    export function f(d) { const b = new Box(); return d.length + b.v; }
    /** @param {number[]} d @returns {number} */
    export function f1(d) { const b = new Box(); return d.length + b.v; }
    /** @param {number[]} d @returns {number} */
    export function f2(d) { const b = new Box(); return d.length * b.v; }
    /** @param {number[]} d @returns {number} */
    export function f3(d) { const b = new Box(); return d.length * b.v; }
    /** @param {number[]} d @returns {number} */
    export function run(d) { return f(d) + f1(d) * 10 + f2(d) * 100 + f3(d) * 1000; }
    """;

  /// <summary>
  /// Happy path: a copy of the signature and the body of the function is that function and goes, its calls calling the function; a
  /// copy of the signature and another body stays and is named after its types; a copy of the body of that copy is that copy.
  /// </summary>
  [Test]
  public void ACopyOfOneSignatureAndOneBody_IsTheOther() {
    var named = JavaScriptFrontend.Named(Copies(), ["f<1>", "f<2>", "f<3>"], new Dictionary<string, (string Copy, string Guard)>());
    Assert.That(named.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "Box.ctor", "f", "f<f64[]>", "run" }));
    Assert.That(IrVerifier.Verify(named), Is.Empty);
    // node: [1, 2, 3] gives 5 + 5 * 10 + 6 * 100 + 6 * 1000.
    Assert.That(Convert.ToDouble(IrInterpreter.Call(named, "run", [new double[] { 1, 2, 3 }])), Is.EqualTo(6655.0));
  }

  /// <summary>Boundary: no copy leaves the module as it is.</summary>
  [Test]
  public void NoCopy_LeavesTheModule() {
    var module = Copies();
    Assert.That(JavaScriptFrontend.Named(module, [], new Dictionary<string, (string Copy, string Guard)>()), Is.SameAs(module));
  }

  /// <summary>
  /// The comparison writes a function with the types of its module and one visibility: a body that keeps an object of a class of
  /// the file is written, and two functions that differ in their name and visibility alone are written alike; another body differs.
  /// </summary>
  [Test]
  public void TheComparison_HasTheModulesTypes() {
    var module = JavaScriptFrontend.Import("m.mjs", Source).Module!;
    var f = module.Functions.Single(function => function.Name == "f");
    var f1 = module.Functions.Single(function => function.Name == "f1") with { IsPublic = false };
    var f2 = module.Functions.Single(function => function.Name == "f2");
    Assert.That(JavaScriptFrontend.Lowered(module, f1), Is.EqualTo(JavaScriptFrontend.Lowered(module, f)));
    Assert.That(JavaScriptFrontend.Lowered(module, f2), Is.Not.EqualTo(JavaScriptFrontend.Lowered(module, f)));
  }

  /// <summary>The module of <see cref="Source"/> with <c>f1</c>, <c>f2</c> and <c>f3</c> renamed as copies of <c>f</c>, and none of them public.</summary>
  private static IrModule Copies() {
    var imported = JavaScriptFrontend.Import("m.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    module = module with { Functions = [.. module.Functions.Select(function => function.Name is "f1" or "f2" or "f3" ? function with { IsPublic = false } : function)] };
    return IrGenerics.Rename(module, new Dictionary<string, string> { ["f1"] = "f<1>", ["f2"] = "f<2>", ["f3"] = "f<3>" });
  }

}
