using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A table that a constructor fills by stores past the end of an empty Array held in a field, and that another object then shares, as
/// classical/cadaenus.js builds its reverse S-box (#2883). The store grows the Array and leaves holes (#2732). An inverse permutation
/// fills every index, and a table of a mapping that repeats a value keeps holes, which read undefined. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSparseStoreTests {

  private const string Source = """
    class Alg {
      /** @param {number} k */
      constructor(k) {
        this.FORWARD = k > 0 ? [2, 0, 3, 1] : [3, 1, 3, 0];
        this.REVERSE = [];
        for (let i = 0; i < this.FORWARD.length; i++) this.REVERSE[this.FORWARD[i]] = i;
      }
    }
    class Inst { constructor(a) { this.REVERSE = a.REVERSE; } at(i) { return this.REVERSE[i]; } }
    /** @param {number} k @param {number} i */
    export function shown(k, i) { const x = new Inst(new Alg(k)); return String(x.at(i)) + ":" + x.REVERSE.length; }
    /** @param {number} k @param {number} i */
    export function doubled(k, i) { const x = new Inst(new Alg(k)); return x.at(i) * 2; }
    /** @param {number} n */
    export function sparse(n) { const a = []; a[n] = 1; return a.length; }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("sparse.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static readonly System.Lazy<GeneratedCSharp> _compiled
    = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Imported(), CSharpProfile.Default)[0].Content, false));

  /// <summary>
  /// Happy path: an inverse permutation fills every index, read through the object that shares the table; and the equivalence class of
  /// a mapping that repeats a value, whose table keeps a hole that reads undefined. The length is one past the highest store.
  /// </summary>
  [TestCase(1.0, 0.0, "1:4")]
  [TestCase(1.0, 1.0, "3:4")]
  [TestCase(1.0, 2.0, "0:4")]
  [TestCase(1.0, 3.0, "2:4")]
  [TestCase(0.0, 0.0, "3:4")]
  [TestCase(0.0, 2.0, "undefined:4")]
  [TestCase(0.0, 3.0, "2:4")]
  public void AStorePastTheEnd_GrowsTheTable(double k, double i, string expected) {
    Assert.That(IrInterpreter.Call(Imported(), "shown", [k, i]), Is.EqualTo(expected));
    Assert.That(_compiled.Value.Method("shown").Invoke(null, [k, i]), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an element the permutation filled computes as a number; the hole computes as undefined does, a NaN.</summary>
  [Test]
  public void AHoleRead_IsUndefinedInArithmetic() {
    var module = Imported();
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "doubled", [1.0, 2.0])), Is.EqualTo(0.0));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "doubled", [0.0, 2.0])), Is.NaN);
    Assert.That(System.Convert.ToDouble(_compiled.Value.Method("doubled").Invoke(null, [0.0, 2.0])), Is.NaN);
  }

  /// <summary>Boundaries: a store at index 0 of an empty Array is a length of 1, one at 5 a length of 6.</summary>
  [TestCase(0.0, 1.0)]
  [TestCase(5.0, 6.0)]
  public void TheLengthAfterASparseStore_IsOnePastIt(double n, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(Imported(), "sparse", [n])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Value.Method("sparse").Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }
}
