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
/// Calls with more or fewer arguments than parameters (#2495): an argument past the parameters is dropped where evaluating it
/// has no effect and cannot throw and evaluated where it does (#4508), and a parameter no argument is given for is undefined - for a function, a method, a constructor reached by
/// <c>new</c> and one reached by <c>super</c>. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptArityTests {

  private const string Source = """
    function twice(a) { return a * 2; }
    class Box {
      constructor(data) {
        this.items = [];
        if (data) for (let i = 0; i < data.length; ++i) this.items.push(data[i]);
      }
      count() { return this.items.length; }
      first(scale) { return this.items.length === 0 ? -1 : this.items[0] * scale; }
    }
    class Base {
      constructor(a, b) { this.a = a; this.b = b || 0; }
      sum() { return this.a + this.b; }
    }
    class Short extends Base { constructor(x) { super(x); } }
    class Long extends Base { constructor(x, y) { super(x, y, x * y); } }
    export function exact(n) { return twice(n); }
    export function one(n) { return twice(n, n + 1); }
    export function three(n) { return twice(n, n + 1, "x", [n]); }
    export function empty(n) { return new Box().count() + n; }
    export function full(n) { return new Box([n, 2, 3]).count() * 10 + new Box([n], n).first(2, n); }
    export function short(n) { return new Short(n).sum(); }
    export function long(n) { return new Long(n, 3).sum(); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("arity.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: as many arguments as parameters, one and three more, a constructor given none
  /// of its parameter and one given more, a method given more, a <c>super</c> call given fewer and one given more.
  /// </summary>
  [TestCase("exact", 0.0, 0.0)]
  [TestCase("exact", 4.0, 8.0)]
  [TestCase("one", 4.0, 8.0)]
  [TestCase("three", 4.0, 8.0)]
  [TestCase("empty", 0.0, 0.0)]
  [TestCase("empty", 4.0, 4.0)]
  [TestCase("full", 0.0, 30.0)]
  [TestCase("full", 4.0, 38.0)]
  [TestCase("short", 0.0, 0.0)]
  [TestCase("short", 4.0, 4.0)]
  [TestCase("long", 0.0, 3.0)]
  [TestCase("long", 4.0, 7.0)]
  public void Call_TakesTheParametersItHas(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: a spread past the parameters, and an argument past those of <c>super</c> that has an effect or may throw, whose
  /// call stands first in the constructor, are refused by name rather than dropped.
  /// </summary>
  [TestCase("function g(a) { return a; } export function f(n) { const xs = [1]; return g(n, ...xs); }", "a call of g with 2 arguments for 1 parameters")]
  [TestCase("class B { constructor(a) { this.a = a; } } class K extends B { constructor(a) { super(a, Math.random()); } } export function f(n) { return new K(n).a; }", "a call of the constructor of B with an argument past its 1 parameters that has an effect or may throw")]
  [TestCase("class B { constructor() { this.a = 1; } } class K extends B { constructor() { super(Math.random()); } } export function f(n) { return new K().a + n; }", "a call of the constructor of B with an argument past its 0 parameters that has an effect or may throw")]
  public void Effect_PastTheParameters_IsRefused(string source, string message) {
    var result = JavaScriptFrontend.Import("refused.mjs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

}
