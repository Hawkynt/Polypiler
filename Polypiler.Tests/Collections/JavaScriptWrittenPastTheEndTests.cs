using System;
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
/// Limits #2513 left (#2576): an Array a parameter holds that its function writes past its end, and unshift of arrays onto an
/// empty list. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptWrittenPastTheEndTests {

  private const string Source = """
    class T { constructor() { this.t = [2]; } put(n) { this.t[n] = 9; return this.t.length; } }
    export function field(n) { const o = new T(); return o.put(n) * 10 + o.t[0]; }
    function fill(a, n) { for (let i = 0; i < n; i++) a[i] = i * 3; return a.length; }
    function bounded(a) { for (let i = 0; i < a.length; i++) a[i] = i * 3; a[1] = 7; return a.length; }
    export function inside(n) { const a = [1, 2, 3]; const len = bounded(a); return a[0] + a[1] * 10 + a[2] * 100 + len * 1000 + n; }
    export function param(n) { const a = [1, 2]; const len = fill(a, n); let s = 0; for (const v of a) s += v; return s * 100 + len; }
    export function rows(n) { const r = []; for (let i = 0; i < n; i++) r.unshift([i, i * 2]); let s = 0; for (const x of r) s = s * 10 + x[0] + x[1]; return s + r.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("past.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static object Given(string function, int argument)
    => _imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsInteger ? (object)argument : (double)argument;

  /// <summary>
  /// Happy path, boundaries (a write inside, at the end and one past it) and equivalence classes (a field written inside, a
  /// parameter's Array written past its end, one its function bounds by its own length, unshift of arrays): node's numbers.
  /// </summary>
  [TestCase("field", 0, 19.0)]
  [TestCase("inside", 0, 3670.0)]
  [TestCase("param", 0, 302.0)]
  [TestCase("param", 1, 202.0)]
  [TestCase("param", 2, 302.0)]
  [TestCase("param", 3, 903.0)]
  [TestCase("param", 4, 1804.0)]
  [TestCase("rows", 0, 0.0)]
  [TestCase("rows", 1, 1.0)]
  [TestCase("rows", 3, 633.0)]
  public void WritesPastTheEnd_AreNodes(string function, int argument, double expected) {
    object[] given = [Given(function, argument)];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>
  /// The Array a caller passes to a function that writes it past its end is a list, and the parameter takes one; the Array a
  /// function writes only up to its own length stays an array, as the caller makes it.
  /// </summary>
  [TestCase("fill", true)]
  [TestCase("bounded", false)]
  public void AParameterWrittenPastItsEnd_TakesAList(string function, bool list)
    => Assert.That(_imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsList, Is.EqualTo(list));

}
