using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// <c>sort()</c> without a comparator on a typed array, which ECMA-262 23.2.4.7 (TypedArraySortCompare) orders by number, -0 before
/// +0 and NaN after every number - not by text, as an Array's <c>sort()</c> does. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedArraySortTests {

  private const string Source = """
    export function f64(n) { const a = new Float64Array([3, -0, 0, NaN, -1.5, 10, 2, NaN, 0, -0]); a.sort(); let s = 0; for (let i = 0; i < a.length; ++i) s = s * 3 + (a[i] !== a[i] ? 7 : (a[i] === 0 && 1 / a[i] < 0) ? 5 : a[i]); return s + n; }
    export function i32(n) { const a = new Int32Array([5, -2, 9, 0, -7, n]); a.sort(); return a[0] * 1000 + a[1] * 100 + a[5]; }
    export function u8(n) { const a = new Uint8Array([200, 10, 255, 0, n]); a.sort(); return a[0] + a[1] * 256 + a[4]; }
    export function chained(n) { const a = new Float32Array([2.5, n, -1]); return a.sort()[0]; }
    export function empty(n) { const a = new Float64Array(0); a.sort(); return a.length + n; }
    export function single(n) { const a = new Int16Array([n]); a.sort(); return a[0]; }
    export function big(n) { const a = new BigInt64Array([5n, -3n, BigInt(n)]); a.sort(); return Number(a[0]) * 100 + Number(a[2]); }
    export function equalOnes(n) { const a = new Float64Array([n, 1, n, 1]); a.sort(); return a[0] * 1000 + a[1] * 100 + a[2] * 10 + a[3]; }
    """;

  private static ImportResult Result(string source = Source) {
    var result = JavaScriptFrontend.Import("sorted.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result;
  }

  /// <summary>
  /// Happy path, equivalence classes and boundaries in the interpreter and in C#: doubles with both zeros and NaNs, int32, uint8 that
  /// compares as int32, float32 through the array sort() returns, BigInt64, an empty array, one element and equal elements.
  /// </summary>
  [TestCase("f64", 0.0, 14576.5)]
  [TestCase("i32", 3.0, -7191.0)]
  [TestCase("u8", 7.0, 2047.0)]
  [TestCase("chained", -4.0, -4.0)]
  [TestCase("empty", 4.0, 4.0)]
  [TestCase("single", -9.0, -9.0)]
  [TestCase("big", 7.0, -293.0)]
  [TestCase("equalOnes", 2.0, 1122.0)]
  [TestCase("equalOnes", 0.0, 11.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, double argument, double expected) {
    var module = Result().Module!;
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the order is exact, so the caveat of a comparator that returns a double does not apply.</summary>
  [Test]
  public void TheNumericOrder_HasNoSortCaveat()
    => Assert.That(Result().Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.SortOrder));

  /// <summary>Error path: an Array's sort() orders by text, and stays refused by name.</summary>
  [Test]
  public void AnArraysSortWithoutAComparator_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("sorted.mjs", "export function f(n) { const a = [10, n]; a.sort(); return a[0]; }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("sort() without a comparator, which orders the elements by their text"));

  /// <summary>Python and Perl write the module, the sort and the sign of a zero legalized as each needs.</summary>
  [Test]
  public void PythonAndPerl_WriteTheModule() {
    var module = Result().Module!;
    var python = PythonEmitter.Legalize(module, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate);
    Assert.That(PythonEmitter.Emit(python).Single().Content, Does.Contain("def f64("));
    var perl = PerlEmitter.Legalize(module, () => PrecomputedImplementations.Module, PerlProfile.Default, FloatMode.Accurate);
    Assert.That(PerlEmitter.Emit(perl, PerlProfile.Default).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content, Does.Contain("sub f64"));
  }
}
