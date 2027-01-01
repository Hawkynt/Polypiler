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
/// A field a setter of the class assigns that the constructor runs through <c>this.k = v</c>, directly or from a method it calls,
/// is a field of the class as one a called method assigns is (#2644, #2345): the getters of <c>ecc/raptor-enhanced.js</c> yield
/// the stated <c>int32</c> and <c>float64</c>, not an optional double. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConstructorSetterFieldTests {

  private const string Started = """
    class R {
      constructor() { this.k = 0; this.over = 0.05; this._init(); this.k = 2; }
      _init() { this.size = 3; }
      /** @param {int32} value */
      set k(value) { /** @type {int32} */ this._k = value; }
      /** @returns {int32} */
      get k() { return this._k; }
      /** @param {float64} value */
      set over(value) { /** @type {float64} */ this._over = value; }
      /** @returns {float64} */
      get over() { return this._over; }
      /** @param {int32} value */
      set size(value) { /** @type {int32} */ this._size = value; }
      /** @returns {int32} */
      get size() { return this._size; }
      /** @returns {number} */
      run() { const n = Math.ceil(this.k * this.over); const t = this.k + n; let s = 0; for (let i = this.k; i < t; i++) s += i; return s * 10 + this.size; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const r = new R(); r.k = k | 0; return r.run(); }
    """;

  private const string Unstarted = """
    class R {
      constructor() { this.a = 1; }
      /** @param {int32} value */
      set m(value) { /** @type {int32} */ this._m = value; }
      /** @returns {int32} */
      get m() { return this._m; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const r = new R(); r.m = k | 0; return r.m + r.a; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("setters.mjs", source, null);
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

  private static IrType Result(IrModule module, string getter) => module.Functions.Single(function => function.Name.EndsWith(getter, System.StringComparison.Ordinal)).ReturnType;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an int32 and a float64 field started through setters, one from a method the
  /// constructor calls, one setter run twice; k of 0, 10 and 100.
  /// </summary>
  [TestCase(0.0, 3.0)]
  [TestCase(10.0, 103.0)]
  [TestCase(100.0, 5103.0)]
  public void FieldsOfSettersTheConstructorRuns_HaveTheSettersTypes(double k, double node) {
    var module = Imported(Started);
    Assert.That(new[] { "get_k", "get_over", "get_size" }.Select(getter => Result(module, getter)), Is.EqualTo(new[] { IrType.I32, IrType.F64, IrType.I32 }));
    Assert.That(Run(module, "f", k), Is.EqualTo(node));
  }

  /// <summary>Error path: a setter nothing in the constructor runs leaves its field as before, one that may be undefined.</summary>
  [Test]
  public void AFieldOfASetterTheConstructorDoesNotRun_MayBeUndefined()
    => Assert.That(Result(Imported(Unstarted), "get_m").IsOptional, Is.True);
}
