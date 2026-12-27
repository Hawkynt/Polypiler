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
/// <c>concat</c> where a list takes part (#2410): an Array that grows by <c>push</c> joined to one of a
/// fixed length, to several, to nothing, and lists of records. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListConcatTests {

  private const string Source = """
    function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s = s * 7 + a[i]; return s; }
    export function f(n) { const a = []; for (let i = 0; i < n; i++) a.push(i + 1); const b = [9, 8]; const c = a.concat(b); return sum(c) * 100 + c.length; }
    export function g(n) { const a = [5, 6]; const b = []; for (let i = 0; i < n; i++) b.push(i * 2); const c = a.concat(b, a); return sum(c) * 100 + c.length; }
    export function h(n) { const a = []; for (let i = 0; i < n; i++) a.push(i); const c = a.concat(); c.push(42); return sum(c) * 100 + c.length * 10 + a.length; }
    export function k(n) { const a = []; for (let i = 0; i < n; i++) a.push({ v: i }); const c = a.concat(a); let s = 0; for (let i = 0; i < c.length; i++) s = s * 3 + c[i].v; return s * 100 + c.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("concat.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an empty list (0), one element (1) and several (3);
  /// a list receiver and a list argument; several arguments; no argument, whose copy grows apart from its
  /// source; records.
  /// </summary>
  [TestCase("f", 0, 7102.0)]
  [TestCase("f", 1, 12003.0)]
  [TestCase("f", 3, 330505.0)]
  [TestCase("g", 0, 205004.0)]
  [TestCase("g", 1, 1410405.0)]
  [TestCase("g", 3, 69001007.0)]
  [TestCase("h", 0, 4210.0)]
  [TestCase("h", 1, 4221.0)]
  [TestCase("h", 3, 10543.0)]
  [TestCase("k", 0, 0.0)]
  [TestCase("k", 1, 2.0)]
  [TestCase("k", 3, 14006.0)]
  public void ListsJoined_AreTheElementsInOrder(string function, int argument, double expected) {
    object[] given = [_imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? argument : (double)argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Error path: a list of records joined to records of another class is refused by name.</summary>
  [Test]
  public void AListOfAnotherClass_IsRefused() {
    var result = JavaScriptFrontend.Import("mixed.mjs", "export function e(n) { const a = []; for (let i = 0; i < n; i++) a.push({ v: i }); const b = [{ v: 7 }]; return a.concat(b).length; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains("concat"));
  }

}
