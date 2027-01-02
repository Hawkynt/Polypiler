using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using static Polypiler.Backends.Testing.RustVariantCases;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The branches for kinds of the dynamic type a module never makes (#4757): gone with the functions only they called, unless
/// a caller may give the value or the kind is made after all.
/// </summary>
[TestFixture]
public sealed class UnmadeKindTests {

  private const int Map = (int)IrVariantTag.Map;
  private const int Text = (int)IrVariantTag.String;

  private static readonly IrLocal _v = L("v", IrType.Variant);
  private static readonly IrLocal _t = L("t", IrType.I32);

  private static IrExpr TagOf(IrExpr value) => new IrVariantTagOf(value);

  private static IrStmt If(IrExpr condition, int result) => new IrIf(condition, Block(new IrReturn(I(result))), null);

  private static IrFunction Asks(params IrStmt[] body) => Function("Asks", false, IrType.I32, [_v], body);

  /// <summary>A module whose export calls the function with an integer.</summary>
  private static IrModule Module(IrFunction asks, params IrFunction[] others)
    => new("M", [asks, .. others, Function("F", true, IrType.I32, [], new IrReturn(new IrCall("Asks", IrType.I32, [Number(1)])))]);

  private static string Emitted(IrModule module) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module, level: OptimizationLevel.None));
  }

  /// <summary>The function with nothing left to ask, which gives 2.</summary>
  private const string Answered = @"fn asks\(\w+: &(PlyVariant|\[PlyVariant\])(, \w+: i32)?\) -> i32 \{\n    2\n\}";

  private static IEnumerable<TestCaseData> Gone() {
    TestCaseData Case(string name, params IrStmt[] body) => new TestCaseData(Asks(body)).SetArgDisplayNames(name);
    yield return Case("the tag itself", If(AreEqual(TagOf(R(_v)), I(Map)), 1), new IrReturn(I(2)));
    yield return Case("a variable of it", new IrDeclare(_t, TagOf(R(_v))), If(AreEqual(R(_t), I(Map)), 1), new IrReturn(I(2)));
    yield return Case("a kind that is written", If(AreEqual(TagOf(R(_v)), I(Text)), 1), new IrReturn(I(2)));
    yield return Case("one of two", If(new IrBinary(IrBinaryOp.LogicalOr, AreEqual(TagOf(R(_v)), I(Map)), AreEqual(TagOf(R(_v)), I(Text))), 1), new IrReturn(I(2)));
    yield return Case("any other", If(new IrBinary(IrBinaryOp.NotEqual, TagOf(R(_v)), I(Map)), 2), new IrReturn(I(1)));
    yield return Case("no kind at all", If(AreEqual(TagOf(R(_v)), I(99)), 1), new IrReturn(I(2)));
  }

  [TestCaseSource(nameof(Gone))]
  public void ABranchForAKindNothingMakes_IsGone(IrFunction asks)
    => Assert.That(Emitted(Module(asks)), Does.Match(Answered));

  private static IEnumerable<TestCaseData> Kept() {
    var n = L("n", IrType.I32);
    TestCaseData Case(string name, params IrStmt[] body) => new TestCaseData(Module(Asks(body))).SetArgDisplayNames(name);
    yield return Case("a kind that is made", If(AreEqual(TagOf(R(_v)), I((int)IrVariantTag.I32)), 1), new IrReturn(I(2)));
    yield return Case("what every variable starts as", If(AreEqual(TagOf(R(_v)), I((int)IrVariantTag.Empty)), 1), new IrReturn(I(2)));
    yield return Case("a variable that is given more", new IrDeclare(_t, TagOf(R(_v))), new IrAssign(_t, I(Map)), If(AreEqual(R(_t), I(Map)), 1), new IrReturn(I(2)));
    yield return Case("another comparison", If(new IrBinary(IrBinaryOp.Less, TagOf(R(_v)), I(Map)), 1), new IrReturn(I(2)));
    yield return Case("a value that is made for it", If(AreEqual(TagOf(new IrCall("Asked", IrType.Variant, [])), I(Map)), 1), new IrReturn(I(2)));
    yield return new TestCaseData(new IrModule("M", [Function("Asks", true, IrType.I32, [_v], If(AreEqual(TagOf(R(_v)), I(Text)), 1), new IrReturn(I(2)))])).SetArgDisplayNames("a kind a caller may give");
    yield return new TestCaseData(new IrModule("M", [
      Function("Asks", true, IrType.I32, [L("all", IrType.Array(IrType.Variant)), n], If(AreEqual(TagOf(new IrArrayLoad(R(L("all", IrType.Array(IrType.Variant))), I(0))), I(Text)), 1), new IrReturn(I(2)))
    ])).SetArgDisplayNames("a kind an element may have");
  }

  [TestCaseSource(nameof(Kept))]
  public void ABranchThatMayRun_Stays(IrModule module) {
    if (module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrCall { Function: "Asked" })))
      module = module with { Functions = [.. module.Functions, Function("Asked", false, IrType.Variant, [], new IrReturn(Number(1)))] };
    Assert.That(Emitted(module), Does.Contain("fn asks(").And.Not.Match(Answered));
  }

  /// <summary>A caller's value has a variant of the enum, which a kind without a form has none of.</summary>
  [Test]
  public void AKindWithoutAForm_CannotBeGiven() {
    var asks = Function("Asks", true, IrType.I32, [_v], If(AreEqual(TagOf(R(_v)), I(Map)), 1), new IrReturn(I(2)));
    Assert.That(Emitted(new IrModule("M", [asks])), Does.Match(Answered));
  }

  [Test]
  public void ASection_LosesItsLabel() {
    IrSwitchSection Section(bool isDefault, int result, params long[] labels) => new(labels, isDefault, Block(new IrReturn(I(result))));
    var asks = Asks(new IrSwitch(TagOf(R(_v)), [Section(false, 1, Map), Section(false, 2, Text, (int)IrVariantTag.I32), Section(true, 3, Map + 1)]), new IrReturn(I(4)));
    Assert.That(Emitted(Module(asks)), Does.Contain("        3 => ").And.Contain("        _ => ").And.Not.Contain("258").And.Not.Contain("259").And.Not.Contain("| 8").And.Not.Contain("8 |"));
  }

  /// <summary>The helper a branch called goes with it, and the kind only that helper made with both; an unused function of the source stays.</summary>
  [Test]
  public void AFunctionOnlyTheBranchCalled_IsGone() {
    var asks = Asks(
      new IrIf(AreEqual(TagOf(R(_v)), I(Map)), Block(new IrReturn(new IrCall("Read", IrType.I32, [new IrVariantOf(IrVariantTag.String, new IrStrConst("a"))]))), null),
      If(AreEqual(TagOf(R(_v)), I(Text)), 1), new IrReturn(I(2)));
    var module = Module(asks, Function("Read", false, IrType.I32, [_v], new IrReturn(TagOf(R(_v)))), Function("Unused", false, IrType.Void, [L("n", IrType.I32)]));
    Assert.That(Emitted(module), Does.Match(Answered).And.Not.Contain("fn read(").And.Contain("fn unused(").And.Not.Contain("String("));
  }

}
