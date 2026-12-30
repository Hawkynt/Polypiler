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
/// A chained assignment as a statement, <c>x[i] = y[i] = v</c> (#2424): the right-hand side once, and every
/// place takes its value, as ECMA-262 §13.15.2 gives an assignment the value of its right-hand side. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptChainedAssignmentTests {

  private static void Check(string source, int argument, double expected) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var given = new object[] { imported.Module!.Functions.Single(candidate => candidate.Name == "f").Parameters[0].Type == IrType.I32 ? argument : (double)argument };
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Happy path and boundary: two elements of Arrays take an element of a third, in a loop.</summary>
  [TestCase(1, 3241.0)]
  [TestCase(5, 7685.0)]
  public void ChainOfTwoElements_StoresBoth(int n, double expected)
    => Check("export function f(n) { const w = [n, n + 1, n + 2, n + 3]; const x = [0, 0, 0, 0]; const y = [0, 0, 0, 0]; for (let i = 0; i < 4; i++) { x[i] = y[i] = w[i]; } return x[0] + x[3] * 10 + y[1] * 100 + y[2] * 1000; }", n, expected);

  /// <summary>Boundary: a chain of four places.</summary>
  [TestCase(3, 12.0)]
  public void ChainOfFourElements_StoresEvery(int n, double expected)
    => Check("export function f(n) { const k = [n, n, n, n, n, n, n, n]; k[4] = k[5] = k[6] = k[7] = 0; let s = 0; for (let i = 0; i < 8; i++) s += k[i]; return s; }", n, expected);

  /// <summary>Equivalence class: typed arrays of two widths, each storing the right-hand side converted, never the other's stored value.</summary>
  [TestCase(0, 300044300044.0)]
  [TestCase(7, 307051307051.0)]
  public void TypedArraysInAChain_TakeTheRightHandSide(int n, double expected)
    => Check("export function f(n) { const u8 = new Uint8Array(2); const u32 = new Uint32Array(2); u8[0] = u32[0] = 300 + n; u32[1] = u8[1] = 300 + n; return u8[0] + u32[0] * 1000 + u8[1] * 1000000 + u32[1] * 1000000000; }", n, expected);

  /// <summary>Equivalence classes: a variable and an element, indices of unary and binary arithmetic, and two fields of an object.</summary>
  [TestCase("export function f(n) { const b = [0]; let a = 0; a = b[0] = n * 2; return a + b[0] * 10; }", 4, 88.0)]
  [TestCase("export function f(n) { const a = [0, 0]; const b = [0, 0]; let i = 1; a[-(-i)] = b[i - 1] = n; return a[1] * 10 + b[0]; }", 3, 33.0)]
  [TestCase("class P { constructor() { this.p = 0; this.q = 0; } set(n) { this.p = this.q = n + 1; return this.p * 10 + this.q; } }\nexport function f(n) { return new P().set(n); }", 2, 33.0)]
  public void ChainOfVariablesAndFields_StoresEvery(string source, int n, double expected)
    => Check(source, n, expected);

  /// <summary>
  /// Equivalence classes of the order: a key that steps, a value that steps, a value whose closure writes the
  /// key, a value whose method replaces the object of the outer place, and a key that is a call - each place
  /// evaluated before the value, as node does.
  /// </summary>
  [TestCase("export function f(n) { const a = [0, 0]; const b = [0]; let i = 0; a[i++] = b[0] = n; return a[0] * 10 + i + a[1] * 100; }", 4, 41.0)]
  [TestCase("export function f(n) { const a = [0]; const b = [0]; a[0] = b[0] = n++; return a[0] * 10 + n; }", 4, 45.0)]
  [TestCase("export function f(n) { const a = [0, 0]; const b = [0]; let i = 0; const bump = () => { i = 1; return n; }; a[i] = b[0] = bump(); return a[0] + a[1] * 10 + i * 100; }", 5, 105.0)]
  [TestCase("class Q { constructor() { this.arr = [0]; this.other = [0]; } swap() { this.arr = this.other; return 1; } put(n) { const b = [0]; this.arr[0] = b[0] = n + this.swap(); return this.arr[0] * 10 + this.other[0] + b[0] * 100; } }\nexport function f(n) { return new Q().put(n); }", 2, 300.0)]
  [TestCase("export function f(n) { const a = [0, 0]; const b = [0]; a[Math.floor(n / 2)] = b[0] = n; return a[0] + a[1] * 10; }", 2, 20.0)]
  public void PlacesBeforeTheValue_AreEvaluatedFirst(string source, int n, double expected)
    => Check(source, n, expected);

  /// <summary>A chain with a compound operator and a chain as a value: a store inside an expression yields its right-hand side (#2681).</summary>
  [TestCase("export function f(n) { const a = [1]; const b = [0]; a[0] += b[0] = n; return a[0] * 10 + b[0]; }", 4, 54.0)]
  [TestCase("export function f(n) { const a = [0]; const b = [0]; return (a[0] = b[0] = n) * 100 + a[0] * 10 + b[0]; }", 4, 444.0)]
  public void ChainOutsideAStatementOfPlainAssignments_YieldsItsValue(string source, int n, double expected)
    => Check(source, n, expected);

  /// <summary>Error path: a compound assignment into an element as a value stays refused by name.</summary>
  [TestCase("export function f(n) { const a = [1]; return a[0] += n; }")]
  public void ChainOutsideAStatementOfPlainAssignments_IsRefused(string source) {
    var imported = JavaScriptFrontend.Import("refused.mjs", source);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'an assignment inside an expression' is not supported yet"));
  }

}
