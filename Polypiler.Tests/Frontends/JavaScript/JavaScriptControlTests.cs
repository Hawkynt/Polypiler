using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Labelled jumps and switches that fall through (#229), on the shapes the fixture
/// <c>tests/fixtures/prototype/js/control.mjs</c>, whose outcomes node recorded, does not show. The
/// expected values are what node 24.22.2 computes for the same functions.
/// </summary>
[TestFixture]
public sealed class JavaScriptControlTests {

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Call(string source, params object[] arguments) => IrInterpreter.Call(Imported(source), "f", arguments);

  [TestCase("a", 3)]
  [TestCase("b", 2)]
  [TestCase("c", 4)]
  [TestCase("", 4)]
  public void ASwitchOnTextThatFallsThrough_RunsTheSectionsFromTheChosenOne(string text, int expected)
    => Assert.That(Call("/** @param {string} s\n @returns {int32} */ export function f(s) { let r = 0; switch (s) { case \"a\": r += 1; case \"b\": r += 2; break; default: r += 4; } return r; }", text), Is.EqualTo(expected));

  [TestCase(1, 1)]
  [TestCase(9, 0)]
  public void ASwitchThatFallsThroughWithoutDefault_RunsNothingWhenNoLabelMatches(int x, int expected)
    => Assert.That(Call("/** @param {int32} x\n @returns {int32} */ export function f(x) { let r = 0; switch (x) { case 1: r += 1; case 2: } return r; }", x), Is.EqualTo(expected));

  [TestCase(1, 11)]
  [TestCase(2, 12)]
  public void ALabelledSwitch_IsLeftByItsLabel(int x, int expected)
    => Assert.That(Call("/** @param {int32} x\n @returns {int32} */ export function f(x) { let r = 0; done: switch (x) { case 1: r += 1; if (x > 0) break done; case 2: r += 2; } return r + 10; }", x), Is.EqualTo(expected));

  [Test]
  public void ALabelledContinueOfTheInnermostLoop_FromASwitch_IsTheIrsOwnJump() {
    var module = Imported("/** @param {int32} n\n @returns {int32} */ export function f(n) { let c = 0; inner: for (let i = 0; i < n; ++i) { switch (i | 0) { case 1: continue inner; } c += 1; } return c; }");

    Assert.That(IrInterpreter.Call(module, "f", [4]), Is.EqualTo(3));
    Assert.That(module.Functions.Single().Locals.Select(local => local.Name), Has.None.EqualTo("$jump"));
  }

  [TestCase(0, 0)]
  [TestCase(3, 6)]
  public void ALabelledWhileAndDoWhile_AreContinuedAndLeftByTheirLabels(int n, int expected)
    => Assert.That(Call("/** @param {int32} n\n @returns {int32} */ export function f(n) { let c = 0; let i = 0; w: while (i < n) { ++i; let j = 0; d: do { ++j; for (let k = 0; k < 2; ++k) { if (k === 1) continue d; if (j === 3) continue w; if (j > 4) break w; c += 1; } } while (j < 4); } return c; }", n), Is.EqualTo(expected));

  [Test]
  public void ALabelledBlockWithoutABreakOfItsLabel_IsTheBlockItself() {
    var module = Imported("/** @param {int32} a\n @returns {int32} */ export function f(a) { let r = a; plain: { r += 1; } return r; }");

    Assert.That(IrInterpreter.Call(module, "f", [2]), Is.EqualTo(3));
    Assert.That(IrTree.Nodes(module.Functions.Single().Body).OfType<IrExpr>(), Is.Not.Empty);
    Assert.That(module.Functions.Single().Body.Statements.OfType<IrDoWhile>(), Is.Empty);
  }

  [TestCase(-1, 1)]
  [TestCase(1, 3)]
  public void ALabelledIf_IsLeftByItsLabel(int a, int expected)
    => Assert.That(Call("/** @param {int32} a\n @returns {int32} */ export function f(a) { let r = 1; skip: if (a > 0) { r = 2; if (a > 5) break skip; r = 3; } return r; }", a), Is.EqualTo(expected));

  [Test]
  public void ABreakOutOfABlock_LeavesWhatItAssignedUnknownBehindIt() {
    var refusal = JavaScriptFrontend.Import("snippet.mjs", "/** @param {int32} a\n @returns {int32} */ export function f(a) { let r; b: { if (a > 0) break b; r = 1; } return r; }").Diagnostics;

    Assert.That(refusal, Has.Count.EqualTo(1));
  }

  [Test]
  public void ABreakOfAnOuterSwitchFromAnInnerLoop_GoesThroughThePendingJump() {
    var source = "/** @param {int32} x\n @returns {int32} */ export function f(x) { let r = 0; switch (x) { case 1: for (let i = 0; i < 9; ++i) { r += 1; if (i === 2) break; } r += 100; break; case 2: for (let i = 0; i < 9; ++i) { r += 1; if (i === 2) { r += 1000; } } } return r; }";
    Assert.That(Call(source, 1), Is.EqualTo(103));

    var labelled = "/** @param {int32} x\n @returns {int32} */ export function f(x) { let r = 0; s: switch (x) { case 1: for (let i = 0; i < 9; ++i) { r += 1; if (i === 2) break s; } r += 100; } return r; }";
    var module = Imported(labelled);
    Assert.That(IrInterpreter.Call(module, "f", [1]), Is.EqualTo(3));
    Assert.That(module.Functions.Single().Locals.Select(local => local.Name), Does.Contain("$jump"));
  }

}
