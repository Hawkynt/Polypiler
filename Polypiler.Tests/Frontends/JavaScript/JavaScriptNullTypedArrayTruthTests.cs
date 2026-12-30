using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A null a call of the file passes for a parameter JSDoc states as a typed array is one more value of the parameter (#4004), as
/// it is for a stated <c>T[]</c> (#2396): the truth of the parameter (#2912) then keeps the branch for null, as faest's
/// <c>KeyExpForward(null, wKey)</c> needs. Where no call passes null, the truth stays decided. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullTypedArrayTruthTests {

  private const string Loop = """
    /** @param {TYPE} bits @param {int32} n @returns {number} */
    function g(bits, n) {
      let s = 0;
      for (let i = 0; i < n; ++i) {
        if (TEST) s += bits[i];
        s += 1;
      }
      return s;
    }
    /** @param {int32} n @returns {number} */
    export function f(n) { return CALLS; }
    """;

  private const string Both = "g(new TYPE([1, 2, 3]), 3) * 100 + g(null, n)";

  private static string Source(string type = "Uint8Array", string test = "bits", string calls = Both)
    => Loop.Replace("CALLS", calls, StringComparison.Ordinal).Replace("TEST", test, StringComparison.Ordinal).Replace("TYPE", type, StringComparison.Ordinal);

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("truth.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string CSharp(IrModule module) => LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;

  private static void AssertRuns(IrModule module, string function, object[] arguments, double node) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(node));
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(CSharp(module), false).Method(function).Invoke(null, arguments)), Is.EqualTo(node));
  }

  [Test]
  public void TheTruthOfATypedArrayACallPassesNullFor_KeepsTheBranch() {
    var module = Imported(Source());
    AssertRuns(module, "f", [4], 904);
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  [TestCase("Uint32Array")]
  [TestCase("Float64Array")]
  [TestCase("Int16Array")]
  public void EveryTypedArray_KeepsTheBranch(string type) => AssertRuns(Imported(Source(type)), "f", [4], 904);

  [TestCase("!!bits", "s += bits[i]", 904)]
  [TestCase("bits && n > 1", "s += bits[i]", 904)]
  [TestCase("!bits", "s += 100", 704)]
  [TestCase("n > 9 || !bits", "s += 100", 704)]
  public void EveryFormOfTheTest_KeepsTheBranch(string test, string taken, double node)
    => AssertRuns(Imported(Source(test: test).Replace("s += bits[i]", taken, StringComparison.Ordinal)), "f", [4], node);

  [Test]
  public void AConditionalOfTheTruth_KeepsBothArms() {
    const string source = """
      /** @param {Uint8Array} bits @returns {number} */
      function g(bits) { return bits ? bits.length : -1; }
      /** @param {int32} n @returns {number} */
      export function f(n) { return g(new Uint8Array(n)) * 10 + g(null); }
      """;
    AssertRuns(Imported(source), "f", [3], 29);
  }

  [Test]
  public void TheOnlyCallPassingNull_TakesTheOtherBranch() => AssertRuns(Imported(Source(calls: "g(null, n)")), "f", [4], 4);

  [Test]
  public void NoCallPassingNull_LeavesTheTestDecided() {
    var module = Imported(Source(calls: "g(new Uint8Array([1, 2, 3]), 3) * 100 + g(new Uint8Array(n), n)"));
    AssertRuns(module, "f", [4], 904);
    var g = module.Functions.Single(function => function.Name == "g");
    Assert.That(g.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIsNull>(), Is.Empty);
  }

  [Test]
  public void AMethod_KeepsTheBranch() {
    const string source = """
      export class K {
        /** @param {Uint8Array} bits @param {int32} n @returns {number} */
        F(bits, n) {
          const y = bits ? new Uint8Array(n) : null;
          let s = 0;
          for (let i = 0; i < n; ++i) {
            if (bits) {
              /** @type {uint8} */
              const bit = bits[i];
              y[i] = bit;
              s += bit;
            }
            s += 1;
          }
          return s;
        }
      }
      /** @param {int32} n @returns {number} */
      export function f(n) { const k = new K(); return k.F(new Uint8Array([1, 2, 3]), 3) * 100 + k.F(null, n); }
      """;
    AssertRuns(Imported(source), "f", [4], 904);
  }

  [Test]
  public void AMethodPassedAnArrayThatMayBeNull_KeepsTheBranch() {
    const string source = """
      class K {
        /** @param {Uint8Array} bits @param {Uint8Array} into */
        Copy(bits, into) { for (let i = 0; i < into.length; ++i) { if (bits) into[i] = bits[i] + 1; else into[i] = 9; } }
        /** @param {Uint8Array} x @returns {number} */
        Run(x) {
          const tb = x ? new Uint8Array(2) : null;
          if (x) { tb[0] = x[0]; tb[1] = x[1]; }
          const out = new Uint8Array(2);
          this.Copy(tb, out);
          return out[0] * 10 + out[1];
        }
      }
      /** @param {int32} n @returns {number} */
      export function f(n) { const k = new K(); return k.Run(new Uint8Array([n, 2])) * 100 + k.Run(null); }
      """;
    AssertRuns(Imported(source), "f", [4], 5399);
  }

  [Test]
  public void ASetter_KeepsTheBranch() {
    const string source = """
      class K {
        constructor() { this.s = 0; }
        /** @param {Uint8Array} bits */
        set data(bits) { if (bits) this.s += bits[0]; else this.s += 100; }
      }
      /** @param {int32} n @returns {number} */
      export function f(n) { const k = new K(); k.data = new Uint8Array([n]); k.data = null; return k.s; }
      """;
    AssertRuns(Imported(source), "f", [4], 104);
  }

  [Test]
  public void AnElementReadOfTheNullOutsideTheTest_Traps() {
    const string source = """
      /** @param {Uint8Array} bits @returns {number} */
      function g(bits) { return bits ? bits[0] : bits[1]; }
      /** @param {boolean} absent @returns {number} */
      export function f(absent) { return g(absent ? null : new Uint8Array([7, 8])); }
      """;
    var module = Imported(source);
    AssertRuns(module, "f", [false], 7);
    var method = GeneratedCSharp.Compile(CSharp(module), false).Method("f");
    var thrown = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [true]));
    Assert.That(thrown!.InnerException, Is.InstanceOf<NullReferenceException>());
  }

  /// <summary>
  /// A null adds nothing to the type of a parameter whose calls already pass a list and a view: the import ends. The time limit
  /// is there because the inference once never did.
  /// </summary>
  private static Task<ImportResult> ImportedOfTwoKinds(string body, string calls) {
    var source = $$"""
      /** @param {uint8[]} b @returns {number} */
      function g(b) { {{body}} b[0] = 4; return b.length; }
      /** @param {int32} n @returns {number} */
      export function f(n) { const l = []; l.push(n); const m = new Uint8Array(3); return {{calls}}; }
      """;
    return Task.Run(() => JavaScriptFrontend.Import("truth.mjs", source)).WaitAsync(TimeSpan.FromSeconds(30));
  }

  [Test]
  public async Task NullBesideAListAndAView_GivesNodesValueAndTraps() {
    var imported = await ImportedOfTwoKinds("", "g(l) + g(m.subarray(1)) + g(m) + (n > 9 ? g(null) : 0)");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    AssertRuns(imported.Module!, "f", [4], 6);
    var method = GeneratedCSharp.Compile(CSharp(imported.Module!), false).Method("f");
    Assert.That(Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [10]))!.InnerException, Is.InstanceOf<NullReferenceException>());
  }

  [Test]
  public async Task NullBesideAListAndAView_ATestOfTheParameterIsRefused() {
    var imported = await ImportedOfTwoKinds("if (!b) return 1;", "g(null) + g(l) + g(m.subarray(1)) + g(m)");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1102" }));
  }

}
