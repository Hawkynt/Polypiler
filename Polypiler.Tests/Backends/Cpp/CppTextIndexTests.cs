using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The units of a text at an index that is known to be inside (#4863): the tests of the index, run by the interpreter before and
/// after, and the C++ of the unit. It is compiled and run in <c>tests/features/lang/cpp/be-cpp-decided-sizes.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppTextIndexTests {

  private static readonly string[] _texts = ["", "a", "abc", "a\u00e9\u00ff"];

  private static readonly IrLocal _s = L("s", IrType.String);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _sum = L("sum", IrType.I32);

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static IrExpr Length(IrExpr? text = null) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text ?? R(_s)]);

  private static IrExpr Unit(IrExpr index, IrExpr? text = null) => new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text ?? R(_s), index]);

  private static IrExpr Int(IrExpr value) => new IrConvert(IrType.I32, value);

  private static IrExpr Below(IrExpr index, IrExpr? text = null) => Bin(IrBinaryOp.Less, index, Length(text));

  private static IrExpr From0(IrExpr index) => Bin(IrBinaryOp.GreaterOrEqual, index, I(0));

  /// <summary><c>s.charCodeAt(index) | 0</c>, as the JavaScript frontend writes it, with 1000 for 0.</summary>
  private static IrExpr Tested(IrExpr index, IrExpr? text = null) => new IrConditional(Bin(IrBinaryOp.LogicalAnd, From0(index), Below(index, text)), Int(Unit(index, text)), I(1000));

  private static IrStmt Add(IrExpr value) => new IrAssign(_sum, Bin(IrBinaryOp.Add, R(_sum), value));

  private static IrStmt Step() => new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)));

  private static IrStmt Counter(int first = 0) => new IrDeclare(_i, I(first));

  private static IrWhile Loop(IrExpr condition, params IrStmt[] body) => new(condition, Block([.. body, Step()]));

  /// <summary>A function <c>f(s, n)</c> that gives <c>sum</c>, and one for each text that calls it with that.</summary>
  private static IrModule Module(params IrStmt[] body) => new("M", [
    Function("f", IrType.I32, [_s, _n], [new IrDeclare(_sum, I(0)), .. body, new IrReturn(R(_sum))]), .. Callers()
  ]);

  private static IEnumerable<IrFunction> Callers() => _texts.Select((text, index) => Function($"f{index}", IrType.I32, [_n], new IrReturn(new IrCall("f", IrType.I32, [new IrStrConst(text), R(_n)]))));

  private static string Ran(IrModule module, int text, int number) {
    var ran = IrInterpreter.Run(module, $"f{text}", [IrValue.Of(IrType.I32, number)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static void Becomes(IrModule module, IrModule expected) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppDecidedSizes.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(expected)));
    foreach (var text in Enumerable.Range(0, _texts.Length))
      foreach (var number in new[] { -1, 0, 1, 2, 3 })
        Assert.That(Ran(changed, text, number), Is.EqualTo(Ran(module, text, number)), $"f(\"{_texts[text]}\", {number})");
  }

  private static void Stays(params IrStmt[] body) => Becomes(Module(body), Module(body));

  [Test]
  public void ACounterBelowTheLength_NeedsNoTest()
    => Becomes(Module(Counter(), Loop(Below(R(_i)), Add(Tested(R(_i))))), Module(Counter(), Loop(Below(R(_i)), Add(Int(Unit(R(_i)))))));

  [Test]
  public void ACounterFromBelowZero_KeepsBothTests() => Stays(Counter(-1), Loop(Below(R(_i)), Add(Tested(R(_i)))));

  [Test]
  public void AnIndexThatMayBeTheLength_KeepsThatTest() {
    IrStmt Passes(Func<IrExpr, IrExpr> test) => Loop(Bin(IrBinaryOp.LessOrEqual, R(_i), Length()), Add(test(R(_i))));
    IrExpr Half(IrExpr index) => new IrConditional(Below(index), Int(Unit(index)), I(1000));
    Becomes(Module(Counter(), Passes(index => Half(index))), Module(Counter(), Passes(index => Half(index))));
    var next = Bin(IrBinaryOp.Add, R(_i), I(1));
    Stays(Counter(), Loop(Below(R(_i)), Add(new IrConditional(Below(next), Int(Unit(next)), I(1000)))));
  }

  [Test]
  public void ALengthInAVariable_IsTheLength() {
    IrStmt length = new IrDeclare(L("l", IrType.I32), Length());
    var below = Bin(IrBinaryOp.Less, R(_i), R(L("l", IrType.I32)));
    Becomes(Module(length, Counter(), Loop(below, Add(Tested(R(_i))))), Module(length, Counter(), Loop(below, Add(Int(Unit(R(_i)))))));
  }

  [Test]
  public void AnIndexThatWasRead_NeedsNoTest() {
    IrExpr Half() => new IrConditional(Below(R(_n)), Int(Unit(R(_n))), I(1000));
    Becomes(Module(Add(Int(Unit(R(_n)))), Add(Half())), Module(Add(Int(Unit(R(_n)))), Add(Int(Unit(R(_n))))));
    Stays(Add(Half()), Add(Half()));
  }

  [Test]
  public void ATextThatIsAnotherOne_KeepsItsTest() {
    IrStmt Shorter() => new IrAssign(_s, new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [R(_s), I(1)]));
    IrExpr Half() => new IrConditional(Below(R(_i)), Int(Unit(R(_i))), I(1000));
    Stays(Counter(), Loop(Below(R(_i)), Shorter(), Add(Half())));
    // In the next pass it is the one the condition compared.
    Becomes(Module(Counter(), Loop(Below(R(_i)), Add(Half()), Shorter())), Module(Counter(), Loop(Below(R(_i)), Add(Int(Unit(R(_i)))), Shorter())));
  }

  [Test]
  public void ANameOfTheText_KeepsTheOneItWasGiven() {
    var t = L("t", IrType.String);
    IrStmt named = new IrDeclare(t, R(_s)), other = new IrAssign(_s, new IrStrConst("x"));
    IrStmt Passes(IrExpr value) => Loop(Below(R(_i)), Add(value));
    Becomes(Module(named, Counter(), Passes(Tested(R(_i), R(t)))), Module(named, Counter(), Passes(Int(Unit(R(_i), R(t))))));
    var half = new IrConditional(Below(R(_i), R(t)), Int(Unit(R(_i), R(t))), I(1000));
    Stays(named, other, Counter(), Passes(half));
  }

  [Test]
  public void ATextAClosureWrites_KeepsItsTest() {
    IrStmt change = new IrDeclare(L("change", IrType.Function(IrType.Void, [])), IrLambda.Of([], IrType.Void, [], Block(new IrAssign(_s, new IrStrConst("")))));
    Stays(change, Counter(), Loop(Below(R(_i)), Add(new IrConditional(Below(R(_i)), Int(Unit(R(_i))), I(1000)))));
  }

  [Test]
  public void ACallOfAFunctionNobodyKnows_LeavesATextOfAVariable() {
    var any = L("any", IrType.Function(IrType.Void, []));
    IrStmt made = new IrDeclare(any, IrLambda.Of([], IrType.Void, [], Block())), call = new IrExprStmt(new IrInvoke(IrType.Void, R(any), []));
    Becomes(Module(made, Counter(), Loop(Below(R(_i)), call, Add(Tested(R(_i))))), Module(made, Counter(), Loop(Below(R(_i)), call, Add(Int(Unit(R(_i)))))));
  }

  /// <summary>A module whose text is in a global, with a call of a function that may give it another one.</summary>
  private static IrModule Global(bool isWritten, IrExpr value, IrGlobal text) => new("M", [
    Function("g", IrType.Void, [], isWritten ? [new IrGlobalAssign(text, new IrStrConst("x"))] : []),
    Function("f", IrType.I32, [_s, _n], new IrGlobalAssign(text, R(_s)), new IrDeclare(_sum, I(0)), Counter(),
      Loop(Below(R(_i), new IrGlobalRef(text)), new IrExprStmt(new IrCall("g", IrType.Void, [])), Add(value)), new IrReturn(R(_sum))), .. Callers()
  ]) { Globals = [text] };

  [TestCase(false)]
  [TestCase(true)]
  public void ATextInAGlobal_IsKnownUntilACallMayWriteIt(bool isWritten) {
    var text = new IrGlobal("text", IrType.String, new IrStrConst(""));
    IrExpr unit = Int(Unit(R(_i), new IrGlobalRef(text))), tested = new IrConditional(Below(R(_i), new IrGlobalRef(text)), unit, I(1000));
    Becomes(Global(isWritten, tested, text), Global(isWritten, isWritten ? tested : unit, text));
  }

  private static IEnumerable<TestCaseData> Signs() {
    yield return new TestCaseData(From0(R(_i)), true).SetArgDisplayNames("i >= 0");
    yield return new TestCaseData(Bin(IrBinaryOp.Less, R(_i), I(0)), false).SetArgDisplayNames("i < 0");
    yield return new TestCaseData(From0(R(_n)), null).SetArgDisplayNames("n >= 0");
    yield return new TestCaseData(Bin(IrBinaryOp.Less, R(_n), I(0)), null).SetArgDisplayNames("n < 0");
    yield return new TestCaseData(Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(1)), null).SetArgDisplayNames("i >= 1");
    yield return new TestCaseData(Bin(IrBinaryOp.LessOrEqual, I(0), R(_i)), null).SetArgDisplayNames("0 <= i");
    yield return new TestCaseData(Bin(IrBinaryOp.Greater, R(_i), I(0)), null).SetArgDisplayNames("i > 0");
    yield return new TestCaseData(From0(new IrBind(_n, R(_i))), null).SetArgDisplayNames("(n = i) >= 0");
    yield return new TestCaseData(Bin(IrBinaryOp.GreaterOrEqual, new IrConvert(IrType.F64, R(_i)), new IrConst(IrType.F64, 0)), null).SetArgDisplayNames("(double)i >= 0.0");
  }

  [TestCaseSource(nameof(Signs))]
  public void ATestOfTheSign_IsAnsweredByTheRange(IrExpr test, bool? answer) {
    IrStmt Passes(IrExpr value) => Loop(Below(R(_i)), Add(value));
    var choice = new IrConditional(test, I(1), I(2));
    Becomes(Module(Counter(), Passes(choice)), Module(Counter(), Passes(answer is { } known ? I(known ? 1 : 2) : choice)));
  }

  private static string Cpp(IrModule module, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static IrModule Passes(IrExpr value, params IrStmt[] before) => Module([.. before, Counter(), Loop(Below(R(_i)), new IrDeclare(_x, value), Add(Bin(IrBinaryOp.Multiply, R(_x), R(_x))))]);

  [Test]
  public void AUnit_IsASubscript() {
    Assert.That(Cpp(Passes(Tested(R(_i)))), Does.Contain("x = static_cast<std::int32_t>(static_cast<std::uint8_t>(s[i]));").And.Not.Contain("ply_str_at").And.Not.Contain("i >= 0"));
    Assert.That(Cpp(Passes(Bin(IrBinaryOp.And, Int(Unit(R(_i))), I(127)))), Does.Contain("x = static_cast<std::uint8_t>(s[i]) & 127;"));
    Assert.That(Cpp(Passes(Int(new IrConvert(IrType.U8, Unit(R(_i)))))), Does.Contain("x = static_cast<std::int32_t>(static_cast<std::uint8_t>(s[i]));"));
    Assert.That(Cpp(Passes(Tested(R(_n)))), Does.Contain("ply_str_at(s, n)"));
  }

  [Test]
  public void AUnitOnItsOwn_HasTheTypeOfTheIr() {
    var unit = L("unit", IrType.U16);
    var module = Module(Counter(), Loop(Below(R(_i)), new IrDeclare(unit, Unit(R(_i))), Add(Int(R(unit)))));
    Assert.That(Cpp(module), Does.Contain("std::uint16_t unit = static_cast<std::uint8_t>(s[i]);"));
  }

  [Test]
  public void AUnitOf16Bits_IsTheElement() {
    IrStmt wide = new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(1)), Block(new IrAssign(_s, new IrStrConst("\u20ac"))), null);
    Assert.That(Cpp(Passes(Tested(R(_i)), wide)), Does.Contain("x = static_cast<std::int32_t>(s[i]);").And.Contain("std::u16string").And.Not.Contain("ply_str_at"));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void AStringOfAUnit_IsMadeOfTheCharacter(bool isWide) {
    var one = new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [Unit(R(_i))]);
    IrStmt other = new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(1)), Block(new IrAssign(_s, new IrStrConst(isWide ? "\u20ac" : "e"))), null);
    Assert.That(Cpp(Passes(Length(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [one, R(_s)])), other)), Does.Contain(isWide ? "std::u16string(1, s[i])" : "std::string(1, s[i])"));
  }

  [Test]
  public void TheTests_ArePartOfO0015() {
    foreach (var passes in new[] { TargetPassOptions.None, new TargetPassOptions { Disabled = new HashSet<string> { "O0015" } } })
      Assert.That(Cpp(Passes(Tested(R(_i))), passes), Does.Contain("i >= 0").And.Contain("s[i]"));
  }

}
