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
/// <c>a.fill(v)</c> as a statement on an Array that grows (#2423): every element it has takes the value,
/// as ECMA-262 §23.1.3.7 stores it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListFillTests {

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static void Check(ImportResult imported, int argument, double expected) {
    var given = new object[] { imported.Module!.Functions.Single(candidate => candidate.Name == "f").Parameters[0].Type == IrType.I32 ? argument : (double)argument };
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Happy path and boundaries: an empty list, one of one element and one of several, filled and grown again.</summary>
  [TestCase(0, 200000.0)]
  [TestCase(1, 201007.0)]
  [TestCase(3, 203021.0)]
  public void FillOfAListOfIntegers_StoresEveryElement(int n, double expected)
    => Check(Imported("export function f(n) { const a = []; for (let i = 0; i < n; i++) a.push(i + 1); a.fill(7); let s = a.length * 1000; for (let i = 0; i < a.length; i++) s += a[i]; a.push(2); return s + a[a.length - 1] * 100000; }"), n, expected);

  /// <summary>Equivalence classes: a list of doubles, and a value with an effect, which happens once whatever the length.</summary>
  [TestCase(0, 1000.0)]
  [TestCase(2, 1002.5)]
  [TestCase(4, 1005.0)]
  public void FillWithAValueOfAnEffect_EvaluatesItOnce(int n, double expected)
    => Check(Imported("export function f(n) { const a = []; let calls = 0; for (let i = 0; i < n; i++) a.push(i * 0.5); a.fill((calls++, 1.25)); let s = calls * 1000; for (const v of a) s += v; return s; }"), n, expected);

  /// <summary>Error path: fill from a start on a list stays refused by name.</summary>
  [Test]
  public void FillFromAStart_IsRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs", "export function f(n) { const a = []; a.push(n); a.fill(0, 1); return a[0]; }");
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'a.fill(0, 1) on a list' is not supported yet"));
  }

  /// <summary>
  /// Equivalence class and boundaries (#2429): <c>new Array(n).fill(v)</c> of a BigInt without a bound fills element by element,
  /// as a span views numbers only; an empty array and arrays of one and of several elements.
  /// </summary>
  [TestCase(0, 0.0)]
  [TestCase(1, 427.0)]
  [TestCase(4, 1708.0)]
  public void FillOfAnArrayOfBigInts_StoresEveryElement(int n, double expected)
    => Check(Imported("export function f(n) { const a = new Array(n).fill(3n); for (let i = 0; i < a.length; i++) { for (let k = 0; k < 5; k++) a[i] = a[i] * a[i] * 1000003n; } let s = 0n; for (let i = 0; i < a.length; i++) s += a[i] % 1000n; return Number(s); }"), n, expected);


}
