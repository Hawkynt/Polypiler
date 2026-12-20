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
/// A parameter default that is any expression (#2422): ECMA-262 §10.2.11 evaluates it, in parameter order
/// and in the scope of the parameters before it, where the argument is <c>undefined</c>. The expected values
/// are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptComputedDefaultTests {

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  private static void Check(ImportResult imported, string function, object?[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, given)), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  private static object Number(ImportResult imported, string function, int value)
    => imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? value : (double)value;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a default of the length of an earlier parameter, one
  /// that reads an earlier default, an argument given as 0 and left out, and a method default that reads <c>this</c>.
  /// </summary>
  [TestCase(4, 109070306.0)]
  [TestCase(-1, 99020306.0)]
  public void ComputedDefaults_AreTheValuesWhereArgumentsAreLeftOut(int k, double expected) {
    var imported = Imported("""
      function sum(a, n = a.length, start = n - 2) { let s = 0; for (let i = start < 0 ? 0 : start; i < n; i++) s += a[i]; return s; }
      class C { constructor(k) { this.size = k; } span(x, w = this.size * 2) { return x + w; } }
      export function f(k) { const a = [1, 2, 3, k]; return sum(a) * 10000 + sum(a, 2) * 100 + sum(a, 3, 0) + new C(k).span(1) * 1000000 + new C(k).span(1, 0) * 100000000; }
      """);
    Check(imported, "f", [Number(imported, "f", k)], expected);
  }

  /// <summary>Equivalence class and boundary: a default that reads a variable of the module, an argument of 0 that is no undefined.</summary>
  [TestCase(3, 31.0)]
  [TestCase(0, 1.0)]
  public void DefaultReadingAModuleVariable_TakesIt(int k, double expected) {
    var imported = Imported("function g(x = y) { return x; } const y = 1; export function f(k) { return g() + g(k) * 10; }");
    Check(imported, "f", [Number(imported, "f", k)], expected);
  }

  /// <summary>
  /// Boundary and equivalence classes: a parameter every call leaves out starts with its default alone, and
  /// an Array parameter whose default is an earlier parameter is the reference that is absent or given.
  /// </summary>
  [TestCase(2, 9222.0)]
  [TestCase(5, 12555.0)]
  public void OmittedEverywhereAndReferenceDefaults_TakeThem(int k, double expected) {
    var imported = Imported("""
      function g(a, n = a.length * 3) { return n; }
      function p(a, b = a) { return b[0] * 10 + a[0]; }
      export function f(k) { return g([k, k]) * 1000 + p([k]) + p([k], [k + 1]) * 100; }
      """);
    Check(imported, "f", [Number(imported, "f", k)], expected);
  }

  /// <summary>Equivalence class: an exported function a caller from outside may call without the argument.</summary>
  [Test]
  public void ExportedFunction_MayBeCalledWithoutTheArgument() {
    var imported = Imported("/** @param {float64[]} a */\nexport function g(a, n = a.length) { return n; }");
    Assert.That(imported.Module!.Functions.Single(candidate => candidate.Name == "g").Parameters[1].Type.IsOptional, Is.True);
    Check(imported, "g", [new[] { 1.0, 2.0, 3.0 }, null], 3.0);
    Check(imported, "g", [new[] { 1.0 }, 0.0], 0.0);
  }

  /// <summary>Error path: a parameter that a call may pass null for and another leaves out cannot tell the two apart, and is refused by name.</summary>
  [Test]
  public void NullAndUndefinedReachingTheParameter_IsRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs", """
      function g(a, b = a.length) { return b === null ? -1 : b; }
      export function f(n) { const a = [n]; return g(a) + g(a, null); }
      """);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a default value of the parameter b, which a call may pass null"));
  }

}
