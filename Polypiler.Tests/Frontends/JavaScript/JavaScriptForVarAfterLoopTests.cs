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
/// <c>aead/elephant.js</c>. Another loop or var of the name assigns to the same variable. The expected values are
/// node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptForVarAfterLoopTests {

  private const string Source = """
    export function last(n) { let s = 0; for (var i = 2; i < n; ++i) s += i; return s * 100 + i; }
    export function siblings(n) { let s = 0; for (var i = 0; i < 3; i++) s++; for (var i = 1; i < n; i++) s += 2; return s * 100 + i; }
    export function nested(n) { let s = 0; for (var i = 0; i < n; i++) s++; if (n > 1) { s += i; } return s; }
    export function written(n) { for (var i = 0; i < n; i++) {} i += 5; i = i * 2; return i; }
    export function stored(n) { const t = [0, 0, 0]; for (var i = 0; i < 3; i++) t[i] = n; t[i] = 7; return t.length * 100 + t[3] * 10 + t[2]; }
    export function again(n) { let s = 0; for (var i = 0; i < 3; i++) s++; s += i; for (var i = 5; i < 7; i++) s++; return s * 100 + i; }
    export function fromitself(n) { let s = 0; for (var i = 0; i < 3; i++) s++; for (var i = i + 1; i < 8; i++) s++; return s * 100 + i; }
    export function kept(n) { let s = 0; for (var i = 0; i < 3; i++) s++; for (var i; i < 8; i++) s++; return s * 100 + i; }
    export function inner(n) { let s = 0; for (var i = 0; i < 3; i++) s++; if (n > 0) { for (var i = 10; i < 12; i++) s++; } return s * 100 + i; }
    export function passes(n) { let s = 0; for (var i = 0; i < 3; i++) s++; for (var j = 0; j < 2; j++) { s = s * 10 + i; for (var i = 5; i < 7; i++) s++; } return s; }
    export function plain(n) { for (var i = 0; i < 3; i++) {} var i = 5; var i; return i + n; }
    export function together(n) { let s = 0; for (var i = 0, k = 9; i < 4; i++) k--; s += i; for (var i = 0, k = 2; i < 4; i++) k += 2; return s * 100 + k; }
    export function hidden(n) { for (var i = 0; i < 3; i++) {} { let i = 9; n += i; } for (let i = 0; i < 2; i++) n++; return n * 10 + i; }
    export function widened(n) { let s = 0; for (var i = 0; i < 3; i++) s += i; for (var i = 0.5; i < 3; i++) s += i; return s * 10 + i; }
    export function cases(n) { for (var i = 0; i < 3; i++) {} switch (n) { case 1: for (var i = 0; i < 7; i++) {} break; case 4: i += 5; break; default: { let i = 2; n += i; } } return n * 100 + i; }
    export function parameter(n) { for (var i = 0; i < 3; i++) {} const t = [1, 2, 3].map(i => i + 1); return t[1] * 10 + i; }
    export function named(n) { const o = { i: 7 }; i: for (var i = 0; i < 5; i++) { for (;;) { if (i === 2) break i; break; } } return o.i * 10 + i; }
    export function shared(n) { for (var i = 0; i < 3; i++) {} if (n > 0) { for (var i = 0; i < 9; i++) {} } return i; }
    let i = 50;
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
  /// compound-assigned after it; a later var of the name beside it, in an inner block, on the next pass of a loop around
  /// both, without a value and from its own; a let, a parameter, a label, a key and a variable of the module of its name. The interpreter and the C# translation compute what node does.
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
  [TestCase("again", 1, 807.0)]
  [TestCase("fromitself", 1, 708.0)]
  [TestCase("kept", 1, 808.0)]
  [TestCase("inner", 0, 303.0)]
  [TestCase("inner", 1, 512.0)]
  [TestCase("passes", 1, 359.0)]
  [TestCase("plain", 4, 9.0)]
  [TestCase("together", 1, 410.0)]
  [TestCase("hidden", 1, 123.0)]
  [TestCase("widened", 1, 78.5)]
  [TestCase("cases", 1, 107.0)]
  [TestCase("cases", 4, 408.0)]
  [TestCase("cases", 0, 203.0)]
  [TestCase("parameter", 1, 33.0)]
  [TestCase("named", 1, 72.0)]
  [TestCase("shared", 0, 3.0)]
  [TestCase("shared", 1, 9.0)]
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
  [TestCase("export function each(n) { let s = 0; for (var i = 0; i < 3; i++) {} for (var i of [4, 5]) s += i; return s + i; }")]
  [TestCase("export function caught(n) { for (var i = 0; i < 3; i++) {} try { if (n > 0) throw new Error('x'); } catch (i) { n = 9; } return n + i; }")]
  public void TheCounter_OfALoopTheReadIsNotBehind_IsRefused(string source) {
    var imported = JavaScriptFrontend.Import("refused.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

  /// <summary>
  /// Error path: a var hides a variable and a constant of the module in the whole function, also where the read is not behind
  /// its loop. The name is refused, where the value of the module (50) came out without a word.
  /// </summary>
  [TestCase("let i = 50; export function f(n) { if (n > 0) { for (var i = 0; i < 3; i++) {} } return i; }")]
  [TestCase("const i = 50; export function f(n) { if (n > 0) { for (var i = 0; i < 3; i++) {} } return i; }")]
  [TestCase("let i = 50; export function f(n) { for (var i = 0; i < 3; i++) {} const g = () => i; return g(); }")]
  [TestCase("let i = 50; export function f(n) { if (n > 0) { var [i, j] = [1, 2]; n = i + j; } i = 4; return n; }")]
  [TestCase("const i = 50; export function f(n) { if (n > 0) { for (var i of [1, 2]) n += i; } i = 4; return n; }")]
  public void AVar_HidesTheModulesName_InTheWholeFunction(string source) {
    var imported = JavaScriptFrontend.Import("module.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains("'i' is not supported"));
  }
}
