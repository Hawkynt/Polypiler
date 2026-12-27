using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// <c>++</c> and <c>--</c> of a variable undefined or null may reach (#2645) - a counter read from a field declared without a
/// value - step the number ToNumber makes of it, NaN of undefined and 0 of null, which the variable then holds, as a statement
/// and as a value, prefix and postfix (ECMA-262 §13.4.2.1, §13.4.4.1). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalStepTests {

  private const string Source = """
    class R {
      k;
      /** @param {number} v */
      setK(v) { this.k = v; }
      /** @returns {number} */
      run() { let s = 0; for (let i = this.k; i < 5; i++) s += i; return s; }
      /** @returns {number} */
      post() { let i = this.k; const a = i++; return a * 100 + i; }
      /** @returns {number} */
      pre() { let i = this.k; const a = --i; return a * 100 + i; }
      /** @returns {number} */
      nul() { let i = this.k === undefined ? null : this.k; i++; return i; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const r = new R(); if (k >= 0) r.setK(k); return r.run(); }
    /** @param {number} k @returns {number} */
    export function g(k) { const r = new R(); if (k >= 0) r.setK(k); return r.post(); }
    /** @param {number} k @returns {number} */
    export function h(k) { const r = new R(); if (k >= 0) r.setK(k); return r.pre(); }
    /** @param {number} k @returns {number} */
    export function n(k) { const r = new R(); if (k >= 0) r.setK(k); return r.nul(); }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("steps.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, double k) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [k]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [k])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path, error path and boundary: a loop from a field set to 0 or 3, and from one never set, where the loop does not run.</summary>
  [TestCase(-1.0, 0.0)]
  [TestCase(0.0, 10.0)]
  [TestCase(3.0, 7.0)]
  public void ALoopCounterFromAFieldThatMayBeUndefined_Steps(double k, double node)
    => Assert.That(Run(Imported(Source), "f", k), Is.EqualTo(node));

  /// <summary>Equivalence classes: postfix increment and prefix decrement as values; undefined steps to NaN.</summary>
  [TestCase("g", -1.0, double.NaN)]
  [TestCase("g", 0.0, 1.0)]
  [TestCase("g", 3.0, 304.0)]
  [TestCase("h", -1.0, double.NaN)]
  [TestCase("h", 0.0, -101.0)]
  [TestCase("h", 3.0, 202.0)]
  public void AStepAsAValue_YieldsTheNumberBeforeOrAfter(string function, double k, double node)
    => Assert.That(Run(Imported(Source), function, k), Is.EqualTo(node));

  /// <summary>Boundary: null steps from ToNumber's 0.</summary>
  [TestCase(-1.0, 1.0)]
  [TestCase(3.0, 4.0)]
  public void AStepOfNull_StartsFromZero(double k, double node)
    => Assert.That(Run(Imported(Source), "n", k), Is.EqualTo(node));
}
