using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The indexes that count down from the length of what they read (#4878): the tests of the index, run by the interpreter before
/// and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-decided-sizes.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppFallingIndexTests {

  private static readonly IrType _numbers = IrType.Array(IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _sum = L("sum", IrType.I32);
  private static readonly IrLocal _a = L("a", _numbers);
  private static readonly IrLocal _l = L("l", IrType.List(IrType.I32));
  private static readonly IrLocal _s = L("s", IrType.String);

  private static IrExpr Length(IrLocal of) => of.Type.IsList ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(of)])
    : of.Type.IsString ? new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(of)])
    : new IrArrayLength(R(of));

  private static IrExpr Element(IrLocal of, IrExpr index) => of.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(of), index])
    : of.Type.IsString ? new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [R(of), index]))
    : new IrArrayLoad(R(of), index);

  /// <summary>An element behind a test of its index against the length, 1000 where it fails.</summary>
  private static IrExpr Tested(IrLocal of, IrExpr index) => new IrConditional(Bin(IrBinaryOp.Less, index, Length(of)), Element(of, index), I(1000));

  private static IrExpr Less(IrExpr value, long by) => Bin(IrBinaryOp.Subtract, value, new IrConst(value.Type, by));

  private static IrExpr From(long least) => Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(least));

  /// <summary><c>sum = sum * 3 + value</c>, so that the order counts.</summary>
  private static IrStmt Add(IrExpr value) => new IrAssign(_sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_sum), I(3)), value));

  private static IrStmt Step(long by = 1) => new IrAssign(_i, Less(R(_i), by));

  private static IrStmt Counter(IrExpr first) => new IrDeclare(_i, first);

  private static IrStmt Loop(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, Block(body));

  private static IrStmt If(IrExpr condition, params IrStmt[] body) => new IrIf(condition, Block(body), null);

  /// <summary>A function <c>f(n)</c> with the numbers 1 to <c>n</c>, at most 31, in an array, a list and a text, that gives <c>sum</c>.</summary>
  private static IrModule Module(params IrStmt[] body) => new("M", [
    Function("g", IrType.I32, [_a, _l, _s, _n], [new IrDeclare(_sum, I(1)), .. body, new IrReturn(R(_sum))]),
    Function("f", IrType.I32, [_n],
      new IrDeclare(_a, new IrNewArray(_numbers, Bin(IrBinaryOp.And, R(_n), I(31)))),
      new IrDeclare(_l, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      new IrDeclare(_s, new IrStrConst("")),
      new IrDeclare(_k, I(0)),
      Loop(Bin(IrBinaryOp.Less, R(_k), Length(_a)),
        new IrStore(R(_a), R(_k), Bin(IrBinaryOp.Add, R(_k), I(1))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(_l), Bin(IrBinaryOp.Add, R(_k), I(1))])),
        new IrAssign(_s, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [R(_s), new IrStrConst("b")])),
        new IrAssign(_k, Bin(IrBinaryOp.Add, R(_k), I(1)))),
      new IrReturn(new IrCall("g", IrType.I32, [R(_a), R(_l), R(_s), R(_n)])))
  ]);

  private static string Ran(IrModule module, int number) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, number)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static void Becomes(IrModule module, IrModule expected) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppDecidedSizes.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(expected)));
    foreach (var number in new[] { 0, 1, 2, 3, 7 })
      Assert.That(Ran(changed, number), Is.EqualTo(Ran(module, number)), $"f({number})");
  }

  /// <summary>What a body becomes that reads an element behind a test: one without it, or itself.</summary>
  private static void Reads(bool isKnown, Func<Func<IrLocal, IrExpr, IrExpr>, IrStmt[]> body) => Becomes(Module(body(Tested)), Module(body(isKnown ? Element : Tested)));

  private static IEnumerable<IrLocal> Containers() => [_a, _l, _s];

  [TestCaseSource(nameof(Containers))]
  public void AnIndexFromTheLastElementDown_NeedsNoTest(IrLocal of)
    => Reads(true, read => [Counter(Less(Length(of), 1)), Loop(From(0), Add(read(of, R(_i))), Step())]);

  [TestCase(0, false)]
  [TestCase(1, true)]
  [TestCase(2, true)]
  public void TheFirstIndex_IsBelowTheLength(int less, bool isKnown)
    => Reads(isKnown, read => [Counter(Less(Length(_a), less)), Loop(From(0), Add(read(_a, R(_i))), Step())]);

  [TestCase(0)]
  [TestCase(2)]
  public void AnyStepDown_IsOne(int by)
    => Reads(true, read => [Counter(Less(Length(_a), 1)), new IrDeclare(_j, I(9)), Loop(Bin(IrBinaryOp.LogicalAnd, From(0), Bin(IrBinaryOp.Greater, R(_j), I(0))), Add(read(_a, R(_i))), Step(by), new IrAssign(_j, Less(R(_j), 1)))]);

  [Test]
  public void AStepInFrontOfTheAccess_GoesBelowTheLength() {
    Reads(true, read => [Counter(Length(_a)), Loop(From(1), Step(), Add(read(_a, R(_i))))]);
    Reads(false, read => [Counter(Length(_a)), Loop(From(1), Add(read(_a, R(_i))), Step())]);
    Reads(false, read => [Counter(Length(_a)), Loop(From(1), Step(0), Add(read(_a, R(_i))), Step())]);
  }

  [Test]
  public void AStepOnOnePath_LeavesTheIndexAtMostTheLength() {
    IrExpr odd = Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.And, R(_sum), I(1)), I(1));
    Reads(false, read => [Counter(Length(_a)), Loop(From(1), If(odd, Step()), Add(read(_a, R(_i))), Step())]);
    Reads(true, read => [Counter(Length(_a)), Loop(From(2), If(odd, Step()), Step(), Add(read(_a, R(_i))))]);
  }

  [Test]
  public void TheElementInFrontOfTheIndex_IsInsideToo() {
    Reads(true, read => [Counter(Less(Length(_a), 1)), Loop(From(1), Add(read(_a, Less(R(_i), 1))), Step())]);
    Reads(true, read => [Counter(Length(_a)), Loop(From(1), Add(read(_a, Less(R(_i), 1))), Step())]);
    Reads(false, read => [Counter(Length(_a)), Loop(From(1), Add(read(_a, Less(R(_i), 0))), Step())]);
    Reads(false, read => [Counter(Less(Length(_a), 1)), Loop(From(0), Add(read(_a, Bin(IrBinaryOp.Add, R(_i), I(1)))), Step())]);
  }

  [Test]
  public void TheElementInFrontOfAnIndexBelowNoLength_KeepsItsTest()
    => Reads(false, read => [Counter(Bin(IrBinaryOp.And, R(_n), I(3))), Loop(From(1), Add(read(_a, Less(R(_i), 1))), Step())]);

  [Test]
  public void TheSmallerOfTwoNumbers_IsBelowTheLengthOfBoth() {
    IrExpr Smaller(IrExpr one, IrExpr other) => new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [one, other]);
    Reads(true, read => [Counter(Smaller(Less(Length(_a), 1), I(2))), Loop(From(0), Add(read(_a, R(_i))), Step())]);
    Reads(true, read => [Counter(Smaller(I(2), Less(Length(_a), 1))), Loop(From(0), Add(read(_a, R(_i))), Step())]);
    Reads(false, read => [Counter(Smaller(I(2), R(_n))), Loop(From(0), Add(read(_a, R(_i))), Step())]);
  }

  [Test]
  public void AnIndexGivenOneThatIsInside_IsInsideAsWell()
    => Reads(true, read => [new IrDeclare(_j, Less(Length(_a), 1)), If(Bin(IrBinaryOp.Greater, R(_n), I(1)), Counter(R(_j)), Loop(From(0), Add(read(_a, R(_i))), Step()))]);

  [Test]
  public void BehindTheLoop_TheIndexIsStillBelow()
    => Reads(true, read => [Counter(Less(Length(_a), 1)), Loop(From(3), Step()), If(From(0), Add(read(_a, R(_i))))]);

  [Test]
  public void AnInnerLoopThatStepsDown_KeepsTheIndexOfTheOuterOne()
    => Reads(true, read => [Counter(Less(Length(_a), 1)), Loop(From(0), Loop(From(4), Step()), Add(read(_a, R(_i))), Step())]);

  [Test]
  public void ALoopThatTestsAtItsEnd_StartsWithTheIndexInside()
    => Reads(true, read => [Counter(Less(Length(_a), 1)), If(From(0), new IrDoWhile(Block(Add(read(_a, R(_i))), Step()), From(0)))]);

  [Test]
  public void AFor_IsALoopLikeTheOthers()
    => Reads(true, read => [Counter(Less(Length(_a), 1)), new IrFor(From(0), Block(Add(read(_a, R(_i)))), Block(Step()))]);

  /// <summary>Statements that give <c>i</c> something else than less, in a loop that runs at most nine times.</summary>
  private static IEnumerable<TestCaseData> Others() {
    yield return Other("up", new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1))));
    yield return Other("a new value", new IrAssign(_i, R(_n)));
    yield return Other("by a variable", new IrAssign(_i, Bin(IrBinaryOp.Subtract, R(_i), R(_n))));
    yield return Other("by less than nothing", Step(-1));
    yield return Other("of another variable", new IrAssign(_i, Less(R(_n), 1)));
    yield return Other("in an expression", Add(new IrBind(_i, R(_n))));
    yield return Other("an increment", new IrExprStmt(new IrStep(R(_i), true, false, false)));

    static TestCaseData Other(string name, IrStmt write) => new TestCaseData(write).SetArgDisplayNames(name);
  }

  [TestCaseSource(nameof(Others))]
  public void AnIndexThatIsGivenAnythingElse_KeepsItsTest(IrStmt write) => Reads(false, read => [
    Counter(Less(Length(_a), 1)), new IrDeclare(_j, I(9)),
    Loop(Bin(IrBinaryOp.Greater, R(_j), I(0)), new IrAssign(_j, Less(R(_j), 1)), If(From(0), Add(read(_a, R(_i))), Step()), If(Bin(IrBinaryOp.Equal, R(_j), I(5)), write))
  ]);

  [Test]
  public void AStepThatMayWrap_IsNone() {
    // 2^31 steps down from the least number there is the largest one; no run gets there, so the walk alone shows it.
    var largest = C(IrType.I32, int.MaxValue);
    Reads(false, read => [Counter(Less(Length(_a), 1)), new IrDeclare(_j, I(3)),
      Loop(Bin(IrBinaryOp.Greater, R(_j), I(0)), new IrAssign(_j, Less(R(_j), 1)), new IrAssign(_i, Bin(IrBinaryOp.Subtract, R(_i), largest)), If(From(0), Add(read(_a, R(_i)))))]);
  }

  [Test]
  public void ALengthWithoutASign_IsNoIndexBelowIt() {
    var u = L("u", IrType.U32);
    Reads(false, read => [new IrDeclare(u, Less(new IrConvert(IrType.U32, Length(_a)), 1)), Add(read(_a, Bin(IrBinaryOp.And, new IrConvert(IrType.I32, R(u)), I(7))))]);
  }

  [Test]
  public void AnArrayTheLoopReplaces_KeepsItsTest() {
    IrStmt other = new IrAssign(_a, new IrNewArray(_numbers, I(1)));
    Reads(false, read => [Counter(Less(Length(_a), 1)), Loop(From(0), Add(read(_a, R(_i))), other, Step())]);
    Reads(true, read => [Counter(Less(Length(_a), 1)), Loop(From(0), Add(read(_a, R(_i))), Step()), other]);
  }

  [Test]
  public void AListThatGetsShorter_KeepsItsTest() {
    IrStmt Change(IrCollectionOp op, params IrExpr[] more) => new IrExprStmt(new IrCollection(op, IrType.Void, [R(_l), .. more]));
    Reads(false, read => [Counter(Less(Length(_l), 1)), Loop(From(0), Add(read(_l, R(_i))), Change(IrCollectionOp.ListClear), Step())]);
    Reads(true, read => [Counter(Less(Length(_l), 1)), Loop(From(0), Add(read(_l, R(_i))), Change(IrCollectionOp.ListAdd, I(4)), Step())]);
  }

  [Test]
  public void AnIndexAClosureWrites_KeepsItsTest() {
    IrStmt change = new IrDeclare(L("change", IrType.Function(IrType.Void, [])), IrLambda.Of([], IrType.Void, [], Block(new IrAssign(_i, R(_n)))));
    Reads(false, read => [Counter(Less(Length(_a), 1)), change, Loop(From(0), Add(read(_a, R(_i))), Step())]);
  }

  [Test]
  public void AnIndexDeclaredInTheLoop_StartsAnew()
    => Reads(true, read => [new IrDeclare(_j, I(3)), Loop(Bin(IrBinaryOp.Greater, R(_j), I(0)), new IrAssign(_j, Less(R(_j), 1)), Counter(Less(Length(_a), 1)), Loop(From(0), Add(read(_a, R(_i))), Step()))]);

  [Test]
  public void TheNumbersAForEachGives_AreNoSteps() {
    IrStmt Passes(IrExpr value) => new IrForEachCollection(R(_l), EnumerationMode.Live, _i, null, Block(If(From(0), Add(value), Step())));
    Becomes(Module(Passes(Tested(_a, R(_i)))), Module(Passes(Tested(_a, R(_i)))));
    Reads(false, read => [new IrDeclare(_j, I(3)), Loop(Bin(IrBinaryOp.Greater, R(_j), I(0)), new IrAssign(_j, Less(R(_j), 1)), Passes(read(_a, R(_i))))]);
  }

  [Test]
  public void AnAccessBelowZero_TrapsAsBefore()
    => Reads(false, read => [Counter(Less(Length(_a), 1)), Loop(From(-1), Add(read(_a, R(_i))), Step())]);

  [Test]
  public void AWriteToAListBelowItsLength_IsOne() {
    IrStmt written = new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(_l), R(_i), I(5)]));
    IrStmt appends = new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(_l), I(5)]));
    IrStmt write = new IrIf(Bin(IrBinaryOp.Equal, R(_i), Length(_l)), Block(appends), Block(written));
    IrModule Passes(IrExpr first, IrStmt body) => Module(Counter(first), Loop(From(0), body, Step()), Add(Length(_l)));

    var known = Passes(Less(Length(_l), 1), write);
    Assert.That(IrPrinter.Print(CppListStores.Settle(known)), Is.EqualTo(IrPrinter.Print(Passes(Less(Length(_l), 1), written))));
    var unknown = Passes(Length(_l), write);
    Assert.That(IrPrinter.Print(CppListStores.Settle(unknown)), Is.EqualTo(IrPrinter.Print(unknown)));
    foreach (var number in new[] { 0, 1, 3 })
      Assert.That(Ran(CppListStores.Settle(known), number), Is.EqualTo(Ran(known, number)));
  }

}
