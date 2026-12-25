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
/// A view a variable holds and passes to a constructor or a method that keeps it in a field (#2851), as asymmetric/cross.js's
/// <c>ExpandSk</c> passes <c>seedPk = seeds.subarray(…)</c> to <c>new CrossSecretKey</c>: the variable is the memory the field keeps,
/// made where the view is, so a write through the field reaches the array. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptKeptViewTests {

  private const string Source = """
    class Key {
      /** @param {uint8[]} seed @param {int32} m */
      constructor(seed, m) {
        /** @type {uint8[]} */
        this.seed = seed;
        this.m = m;
      }
    }
    class Holder {
      constructor() { /** @type {uint8[]|null} */ this.kept = null; }
      /** @param {uint8[]} view */
      keep(view) { this.kept = view; }
    }
    /** @param {uint8[]} x @returns {int32} */
    function len(x) { return x.length; }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const d = new Uint8Array(n + 2); for (let i = 0; i < d.length; ++i) d[i] = i + 1; return d; }
    /** @param {uint8[]} s @param {int32} m @returns {Key} */
    function wrap(s, m) { return new Key(s, m); }
    /** @param {int32} n @param {int32} way @returns {int32} */
    export function kept(n, way) {
      const d = made(n);
      const s = d.subarray(1, n + 1);
      const k = way === 0 ? new Key(s, 1) : way === 1 ? new Key(s, len(s)) : wrap(s, 3);
      if (k.seed.length > 0) k.seed[0] = 9;
      return k.seed.length * 1000 + d[1] * 100 + (k.seed.length > 0 ? k.seed[k.seed.length - 1] : 0) * 10 + k.m;
    }
    /** @param {int32} n @returns {int32} */
    export function fresh(n) {
      const d = new Uint8Array(n + 2);
      const s = d.subarray(0, n);
      const k = new Key(s, 2);
      if (n > 0) k.seed[n - 1] = 7;
      return k.seed.length * 100 + (n > 0 ? d[n - 1] : 0) * 10 + k.m;
    }
    /** @param {int32} n @returns {int32} */
    export function held(n) {
      const d = made(n);
      const s = d.subarray(1);
      const h = new Holder();
      h.keep(s);
      const kept = h.kept;
      if (kept !== null && kept.length > 0) kept[0] = 5;
      return kept === null ? -1 : kept.length * 100 + d[1] * 10 + len(s);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("views.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence: the view of a typed array a function returns, kept by a constructor called directly, beside
  /// a call that reads it, and through a function that passes it on; empty, of one element and of three. The write through the
  /// field is seen by the array.
  /// </summary>
  [TestCase(0, 0, 201)]
  [TestCase(0, 1, 200)]
  [TestCase(0, 2, 203)]
  [TestCase(1, 0, 1991)]
  [TestCase(1, 1, 1991)]
  [TestCase(1, 2, 1993)]
  [TestCase(3, 0, 3941)]
  [TestCase(3, 1, 3943)]
  [TestCase(3, 2, 3943)]
  public void AViewAVariableHolds_KeptByAConstructor(int n, int way, int node) => Assert.That(Call("kept", n, way), Is.EqualTo(node));

  /// <summary>Equivalence: the view of a typed array the function makes, from its start.</summary>
  [TestCase(0, 2)]
  [TestCase(1, 172)]
  [TestCase(3, 372)]
  public void AViewOfANewTypedArray_KeptByAConstructor(int n, int node) => Assert.That(Call("fresh", n), Is.EqualTo(node));

  /// <summary>Equivalence: a method keeps the view in a field that may be null, and the variable is read again after.</summary>
  [TestCase(0, 151)]
  [TestCase(1, 252)]
  [TestCase(3, 454)]
  public void AViewAVariableHolds_KeptByAMethod(int n, int node) => Assert.That(Call("held", n), Is.EqualTo(node));

  /// <summary>
  /// Equivalence: a class the module exports has no copy of its constructor for views (#2839), so the parameter it keeps in a
  /// field is the memory of what it is given - a view of the file, a typed array from outside - as asymmetric/cross.js's
  /// CrossRoot and CrossSecretKey of a script are.
  /// </summary>
  [TestCase("kept", 3, 0, 3941)]
  [TestCase("kept", 1, 2, 1993)]
  [TestCase("fresh", 3, -1, 372)]
  public void AnExportedClass_KeepsTheMemory(string function, int n, int way, int node) {
    var imported = JavaScriptFrontend.Import("exported.mjs", Source.Replace("class Key {", "export class Key {", StringComparison.Ordinal));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    object[] arguments = way < 0 ? [n] : [n, way];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, arguments)), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(node), "C#");
  }

}
