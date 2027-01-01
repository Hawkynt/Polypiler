using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// A <c>++</c> or <c>--</c> of an element of a list whose value is used (#2537): the element is read once and written once, and
/// the expression yields the number before or after the step, as JavaScript's does. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptListStepValueTests {

  private const string Source = """
    function counters(n) { const c = []; for (let i = 0; i < n; ++i) c.push(i); return c; }
    /** @param {int32} n */
    export function post(n) { const c = counters(4); let t = 0; for (let i = 0; i < n; ++i) t = t * 10 + c[i % 4]++; return t * 100 + c[0] + c[1]; }
    /** @param {int32} n */
    export function pre(n) { const c = counters(4); let t = 0; for (let i = 0; i < n; ++i) t = t * 10 + ++c[i % 4]; return t * 100 + c[0] + c[1]; }
    /** @param {int32} n */
    export function down(n) { const c = counters(4); let t = 0; for (let i = 0; i < n; ++i) t = t * 10 + c[i % 4]-- + --c[3]; return t * 100 + c[0] + c[3]; }
    /** @param {int32} n */
    export function once(n) { const c = counters(4); let k = n; const v = c[k++]++; return v * 100 + k * 10 + c[n]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("steps.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path, equivalence classes and boundaries: postfix and prefix, up and down, no step at all, the list and the index evaluated once.</summary>
  [TestCase("post", 0, 1.0)]
  [TestCase("post", 1, 2.0)]
  [TestCase("post", 3, 1203.0)]
  [TestCase("post", 6, 1231205.0)]
  [TestCase("pre", 0, 1.0)]
  [TestCase("pre", 1, 102.0)]
  [TestCase("pre", 3, 12303.0)]
  [TestCase("pre", 6, 12342305.0)]
  [TestCase("down", 0, 3.0)]
  [TestCase("down", 1, 201.0)]
  [TestCase("down", 3, 22199.0)]
  [TestCase("down", 6, 22175594.0)]
  [TestCase("once", 0, 11.0)]
  [TestCase("once", 1, 122.0)]
  public void Step_YieldsWhatJavaScriptYields(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Happy path: a prefix step of an element of a fixed Array inside an expression yields the new element (#2679).</summary>
  [Test]
  public void PrefixStepOfAnArrayElement_YieldsTheNewElement() {
    var result = JavaScriptFrontend.Import("m.mjs", "/** @param {int32} n */ export function f(n) { const a = [n, 2]; const v = ++a[0]; return v + a[1] * 10 + a[0] * 100; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [4])), Is.EqualTo(525.0));
  }
}
