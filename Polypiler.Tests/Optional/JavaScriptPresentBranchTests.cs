using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// The branch of <c>r === undefined ? -1 : r</c> that reads <c>r</c> where the test rules undefined out is of the value <c>r</c> holds
/// when present (#3002; ECMA-262 §13.14), also where <c>r</c> is the result of a function of the file the fixpoint has not typed yet:
/// the function keeps a number result rather than a variant. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptPresentBranchTests {

  private const string Source = """
    function twice(b) { if (b > 0) return b * 2; }
    function named(b) { if (b > 0) return 'n' + b; }
    function listed(b) { if (b > 0) return [b, b]; }
    export function strictUndefined(a) { const r = twice(a); return r === undefined ? -1 : r; }
    export function strictPresent(a) { const r = twice(a); return r !== undefined ? r : -1; }
    export function looseNull(a) { const r = twice(a); return r == null ? -1 : r; }
    export function loosePresent(a) { const r = twice(a); return r != null ? r : -1; }
    export function text(a) { const r = named(a); return r === undefined ? '-' : r; }
    export function count(a) { const r = listed(a); return (r === undefined ? [] : r).length; }
    export function kept(a) { const r = twice(a); const s = r === undefined ? r : r; return s === undefined ? -1 : s; }
    export function still(a) { const r = twice(a); return r === undefined ? r : r; }
    export function reversed(a) { const r = twice(a); return undefined === r ? -1 : r; }
    export function chained(a) { const r = first(a); return r === undefined ? -1 : r; }
    function first(b) { return second(b); }
    function second(b) { if (b > 0) return b * 2; }
    function deep(b) { if (b <= 0) return undefined; const r = deep(b - 1); return r === undefined ? 1 : r; }
    export function recursive(a) { const r = deep(a); return r === undefined ? -1 : r; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("present.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static IrType ResultOf(string name) => _imported.Module!.Functions.Single(function => function.Name == name).ReturnType;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: <c>===</c> and <c>!==</c> of undefined, <c>==</c> and <c>!=</c> of null, of a
  /// number result present (3), absent on the bound (0) and below it (-1); each function keeps a double result, also where the
  /// literal stands on the left, the result comes through functions declared later, or the function calls itself.
  /// </summary>
  [TestCase("strictUndefined", 3.0, 6.0)]
  [TestCase("strictUndefined", 0.0, -1.0)]
  [TestCase("strictUndefined", -1.0, -1.0)]
  [TestCase("strictPresent", 3.0, 6.0)]
  [TestCase("strictPresent", 0.0, -1.0)]
  [TestCase("looseNull", 3.0, 6.0)]
  [TestCase("looseNull", 0.0, -1.0)]
  [TestCase("loosePresent", 3.0, 6.0)]
  [TestCase("loosePresent", -1.0, -1.0)]
  [TestCase("reversed", 3.0, 6.0)]
  [TestCase("reversed", 0.0, -1.0)]
  [TestCase("chained", 3.0, 6.0)]
  [TestCase("chained", 0.0, -1.0)]
  [TestCase("recursive", 3.0, 1.0)]
  [TestCase("recursive", 0.0, -1.0)]
  public void APresentBranchOfANumber_IsANumber(string name, double a, double expected) {
    Assert.That(ResultOf(name), Is.EqualTo(IrType.F64));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, name, [a])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(name).Invoke(null, [a])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Equivalence classes: a string result and an array result read present.</summary>
  [TestCase(3.0, "n3", 2)]
  [TestCase(0.0, "-", 0)]
  public void APresentBranchOfAStringOrAnArray_IsThatType(double a, string text, int count) {
    Assert.That(ResultOf("text"), Is.EqualTo(IrType.String));
    Assert.That(IrInterpreter.Call(_imported.Module!, "text", [a]), Is.EqualTo(text), "interpreter");
    Assert.That(_compiled.Method("text").Invoke(null, [a]), Is.EqualTo(text), "C#");
    Assert.That(System.Convert.ToInt32(IrInterpreter.Call(_imported.Module!, "count", [a])), Is.EqualTo(count), "interpreter");
    Assert.That(System.Convert.ToInt32(_compiled.Method("count").Invoke(null, [a])), Is.EqualTo(count), "C#");
  }

  /// <summary>Error path: a conditional whose other branch reads the value absent stays optional, and the test of it then decides.</summary>
  [TestCase(3.0, 6.0)]
  [TestCase(0.0, -1.0)]
  public void ABranchThatMayStillBeUndefined_StaysOptional(double a, double expected) {
    Assert.That(ResultOf("kept"), Is.EqualTo(IrType.F64));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "kept", [a])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method("kept").Invoke(null, [a])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Error path: both branches read the value, one of them absent, so the result is an optional double and never a variant.</summary>
  [TestCase(3.0, 6.0)]
  [TestCase(0.0, null)]
  public void BothBranchesReadingTheValue_YieldAnOptional(double a, double? expected) {
    var type = ResultOf("still");
    Assert.That(type.IsOptional, Is.True);
    Assert.That(type.Underlying, Is.EqualTo(IrType.F64));
    Assert.That(_compiled.Method("still").Invoke(null, [a]), Is.EqualTo(expected), "C#");
  }

}
