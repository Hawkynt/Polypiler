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
/// A var is one variable of the whole function (ECMA-262 §14.7.4), so the counter a <c>for (var …)</c> header declares
/// is read after its loop in the block around it, holding what the loop left (#3685): <c>this.nbIts = i</c> of
/// <c>aead/elephant.js</c>. The latest such loop of the name is the one named. The expected values are node's on the
/// same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptForVarAfterLoopTests {

  private const string Source = """
    export function last(n) { let s = 0; for (var i = 2; i < n; ++i) s += i; return s * 100 + i; }
    export function siblings(n) { let s = 0; for (var i = 0; i < 3; i++) s++; for (var i = 1; i < n; i++) s += 2; return s * 100 + i; }
    export function nested(n) { let s = 0; for (var i = 0; i < n; i++) s++; if (n > 1) { s += i; } return s; }
    export function written(n) { for (var i = 0; i < n; i++) {} i += 5; i = i * 2; return i; }
    export function stored(n) { const t = [0, 0, 0]; for (var i = 0; i < 3; i++) t[i] = n; t[i] = 7; return t.length * 100 + t[3] * 10 + t[2]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("forvar.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static IrFunction Function(string name) => _imported.Module!.Functions.Single(function => function.Name == name);

  /// <summary>The argument as the parameter takes it.</summary>
  private static object[] Typed(string function, int value) => [Function(function).Parameters[0].Type == IrType.I32 ? (object)value : (double)value];

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the counter read right behind a loop that ran and one that did not;
  /// behind the second of two sibling loops of the name; in a block nested in the one around the loop; written and
  /// compound-assigned after it. The interpreter and the C# translation compute what node does.
  /// </summary>
  [TestCase("last", 0, 2.0)]
  [TestCase("last", 2, 2.0)]
  [TestCase("last", 5, 905.0)]
  [TestCase("siblings", 1, 301.0)]
  [TestCase("siblings", 5, 1105.0)]
  [TestCase("nested", 1, 1.0)]
  [TestCase("nested", 5, 10.0)]
  [TestCase("written", 0, 10.0)]
  [TestCase("written", 5, 20.0)]
  public void TheCounter_AfterItsLoop_HoldsWhatTheLoopLeft(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary just outside: a counter that outlives its loop is no index the loop proves inside, as it holds the bound
  /// there. The store behind the loop of an Array of three grows it to four.
  /// </summary>
  [TestCase(0, 470.0)]
  [TestCase(2, 472.0)]
  public void TheCounter_AfterItsLoop_IsNoIndexTheLoopProves(int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "stored", Typed("stored", argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("stored").Invoke(null, Typed("stored", argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: the loop stands in a block the read is not in, so it may not have run, and a nested function reads the
  /// counter after the loop. Both are refused, as before.
  /// </summary>
  [TestCase("export function hidden(n) { if (n > 0) { for (var i = 0; i < n; i++) {} } return i; }")]
  [TestCase("export function inner(n) { let s = 0; for (var i = 0; i < 3; i++) { for (var j = 0; j < n; j++) s++; } return s + j; }")]
  [TestCase("export function closure(n) { for (var i = 0; i < n; i++) {} const f = () => i; return f(); }")]
  public void TheCounter_OfALoopTheReadIsNotBehind_IsRefused(string source) {
    var imported = JavaScriptFrontend.Import("refused.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }
}
