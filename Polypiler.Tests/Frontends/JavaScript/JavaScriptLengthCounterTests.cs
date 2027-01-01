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
/// A loop up to the length of an array counts with a 32-bit integer wherever the array lives (#3844): an array variable of the module
/// as much as a constant table or a parameter. A function's loop may be met before the module's initializer gives the array its type,
/// so the counter's step waits for the bound's type rather than become a double for good. The counter stays below a length every
/// target holds in an int, whatever the body does to the array - a pop only shortens it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLengthCounterTests {

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("length.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static IrType Counter(IrModule module, string function) => module.Functions.Single(candidate => candidate.Name == function).Locals.Single(local => local.Name == "i").Type;

  /// <summary>
  /// Happy path and equivalence classes: an array variable of the module a function writes by element, one nothing writes, one whose
  /// loop body pops it, a constant table and a parameter JSDoc states. Each counter is an int32, and interpreter and compiled C# compute
  /// what node does.
  /// </summary>
  [TestCase("let N = [1, 2]; export function set(k) { N[0] = k | 0; } export function f() { let s = 0; for (let i = 0; i < N.length; ++i) s += N[i]; return s; }", 3.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = 0; i < N.length; i++) s += N[i]; return s; }", 3.0)]
  [TestCase("let A = [1, 2, 3]; export function f() { let s = 0; for (let i = 0; i < A.length; ++i) { s += A[i]; A.pop(); } return s; }", 3.0)]
  [TestCase("const N = [1, 2]; export function f() { let s = 0; for (let i = 0; i < N.length; ++i) s += N[i]; return s; }", 3.0)]
  [TestCase("/** @param {number[]} a */ function g(a) { let s = 0; for (let i = 0; i < a.length; ++i) s += a[i]; return s; } export function f() { return g([1, 2]); }", 3.0, "g")]
  public void ALoopUpToTheLengthOfAnArray_CountsWithAnInt32(string source, double expected, string counted = "f") {
    var module = Imported(source).Module!;
    Assert.That(Counter(module, counted), Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("int i = 0").And.Not.Contain("checked((int)i)"), text);
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence: the loop of the module's initializer over an array variable of the module, as checksum/crc.js registers its variants.</summary>
  [Test]
  public void TheInitializersLoopOverAnArrayVariable_CountsWithAnInt32() {
    var module = Imported("let N = ['a', 'b']; const R = []; function reg(x) { R.push(x); } for (let i = 0; i < N.length; ++i) reg(N[i]); export function count() { return R.length; }").Module!;
    Assert.That(Counter(module, module.Initializer!), Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "count", [])), Is.EqualTo(2.0));
  }

  /// <summary>
  /// Boundaries and equivalence classes of the issue: a parameter the calls type, a typed array a field holds and a start of
  /// -1 or of 2^31 - 1 count with an int32, and so does a step written += 1 (#3196); a start of 2^31, an inclusive bound and a step
  /// of two, which could leave the 32 bits past the longest array, stay doubles (#3844).
  /// The interpreter computes what node does.
  /// </summary>
  [TestCase("function g(a) { let s = 0; for (let i = 0; i < a.length; ++i) s += a[i]; return s; } export function f() { return g([1, 2]); }", "g", true, 3.0)]
  [TestCase("class C { constructor(k) { this.t = new Uint8Array(k); } g() { let s = 0; for (let i = 0; i < this.t.length; ++i) s += this.t[i] + i; return s; } } export function f() { return new C(4).g(); }", "g", true, 6.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = 2147483647; i < N.length; ++i) s += 1; return s; }", "f", true, 0.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = 2147483648; i < N.length; ++i) s += 1; return s; }", "f", false, 0.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = -1; i < N.length; ++i) s += i; return s; }", "f", true, 0.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = 0; i < N.length; i += 1) s += N[i]; return s; }", "f", true, 3.0)]
  [TestCase("let N = [1, 2]; export function f() { let s = 0; for (let i = 0; i <= N.length; ++i) s += i; return s; }", "f", false, 3.0)]
  [TestCase("let N = [1, 2, 3]; export function f() { let s = 0; for (let i = 0; i < N.length; i += 2) s += N[i]; return s; }", "f", false, 4.0)]
  public void TheBoundariesOfACounter_AreTypedAsTheRangeProves(string source, string counted, bool isInteger, double expected) {
    var module = Imported(source).Module!;
    Assert.That(module.Functions.Single(candidate => candidate.Name.EndsWith(counted, StringComparison.Ordinal)).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(isInteger ? IrType.I32 : IrType.F64));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// The classes that stay doubles: a counter the body steps by a fraction, which is no counter (node: 3); and a bound nothing gives a
  /// type but the promotion of a recursion without an end, which the waiting step then takes as any step.
  /// </summary>
  [Test]
  public void ACounterTheBodyWrites_StaysADouble() {
    var module = Imported("let N = [1, 2, 3]; export function f() { let s = 0; for (let i = 0; i < N.length; ++i) { s += N[Math.floor(i)]; i += 0.5; } return s; }").Module!;
    Assert.That(Counter(module, "f"), Is.EqualTo(IrType.F64));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(3.0));
  }

  [Test]
  public void ABoundNothingGivesAType_LeavesTheCounterADouble() {
    var module = Imported("function r(k) { return r(k); } export function f() { let s = 0; const n = r(1); for (let i = 0; i < n; ++i) s += 1; return s; }").Module!;
    Assert.That(Counter(module, "f"), Is.EqualTo(IrType.F64));
  }

}
