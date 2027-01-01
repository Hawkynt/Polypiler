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
/// The tests of an index against a length that is known, which are left out. Every module is run by the interpreter before
/// and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-decided-sizes.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppDecidedSizeTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _list = IrType.List(IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _a = L("a", _bytes);
  private static readonly IrLocal _l = L("l", _list);
  private static readonly IrLocal _t = L("$t4", IrType.U8);

  private static IrConst Byte(long value) => new(IrType.U8, value);

  private static IrExpr Unsigned(IrExpr value) => new IrConvert(IrType.U32, value);

  private static IrExpr Length(IrLocal array) => array.Type.IsList ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(array)]) : new IrArrayLength(R(array));

  /// <summary><c>(uint)index &lt; (uint)a.Length</c>, as the JavaScript frontend tests an index.</summary>
  private static IrBinary Inside(IrExpr index, IrLocal? array = null) => Bin(IrBinaryOp.Less, Unsigned(index), Unsigned(Length(array ?? _a)));

  private static IrStore Store(IrExpr index, IrExpr? value = null) => new(R(_a), index, value ?? Byte(7));

  /// <summary><c>if (index &lt; a.Length) a[index] = 7</c>.</summary>
  private static IrIf Guarded(IrExpr index) => new(Inside(index), Block(Store(index)), null);

  private static IrDeclare Made(long length) => new(_a, new IrNewArray(_bytes, I(length)));

  private static IrWhile CountedTo(IrExpr end, params IrStmt[] body)
    => new(Bin(IrBinaryOp.Less, R(_i), end), Block([.. body, new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))]));

  private static IrDeclare Counter(long first = 0) => new(_i, I(first));

  /// <summary>A module that gives the sum of the elements 0, 3 and 15 of <c>a</c> that are there.</summary>
  private static IrModule Module(params IrStmt[] body) {
    IrExpr At(int index) => new IrConditional(Bin(IrBinaryOp.Less, I(index), Length(_a)), new IrConvert(IrType.I32, new IrArrayLoad(R(_a), I(index))), I(0));
    var read = Function("read", IrType.I32, [_a], new IrReturn(Bin(IrBinaryOp.Add, At(0), Bin(IrBinaryOp.Add, At(3), At(15)))));
    return new("M", [read, Function("f", IrType.I32, [_n], [.. body, new IrReturn(new IrCall("read", IrType.I32, [R(_a)]))])]);
  }

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static void Becomes(IrModule module, IrModule expected) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppDecidedSizes.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(expected)));
    foreach (var argument in new[] { int.MinValue, -1, 0, 1, 15, 16, 17, 40 })
      Assert.That(Ran(changed, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
  }

  private static void Stays(params IrStmt[] body) => Becomes(Module(body), Module(body));

  [TestCase(0)]
  [TestCase(15)]
  public void AConstantIndexBelowTheLength_NeedsNoTest(int index) => Becomes(Module(Made(16), Guarded(I(index))), Module(Made(16), Store(I(index))));

  [TestCase(16)]
  [TestCase(-1)]
  public void AConstantIndexOutside_KeepsItsTest(int index) => Stays(Made(16), Guarded(I(index)));

  [Test]
  public void ACounterBelowTheLength_NeedsNoTest()
    => Becomes(Module(Made(16), Counter(), CountedTo(I(16), Guarded(R(_i)))), Module(Made(16), Counter(), CountedTo(I(16), Store(R(_i)))));

  [TestCase(0, 17)]
  [TestCase(-1, 16)]
  public void ACounterThatLeavesTheArray_KeepsItsTest(int first, int end) => Stays(Made(16), Counter(first), CountedTo(I(end), Guarded(R(_i))));

  [Test]
  public void AnArrayOfUnknownLength_KeepsItsTest()
    => Stays(new IrDeclare(_a, new IrNewArray(_bytes, Bin(IrBinaryOp.And, R(_n), I(31)))), Guarded(I(3)));

  [Test]
  public void AnArrayThatMayBeAnotherOne_KeepsItsTest()
    => Stays(Made(16), new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(1)), Block(new IrAssign(_a, new IrNewArray(_bytes, I(2)))), null), Guarded(I(3)));

  [Test]
  public void AnArrayThatMayBeAnotherOneOfTheSameLength_NeedsNoTest() {
    IrStmt other = new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(1)), Block(new IrAssign(_a, new IrNewArray(_bytes, I(16)))), null);
    Becomes(Module(Made(16), other, Guarded(I(3))), Module(Made(16), other, Store(I(3))));
  }

  [Test]
  public void AnIndexThatWasRead_NeedsNoTest() {
    IrStmt made = new IrDeclare(_a, new IrNewArray(_bytes, Bin(IrBinaryOp.And, R(_n), I(31)))), read = new IrDeclare(_t, new IrArrayLoad(R(_a), I(3)));
    Becomes(Module(made, read, Guarded(I(3))), Module(made, read, Store(I(3))));
    Stays(made, read, Guarded(I(4)));
  }

  private static IEnumerable<TestCaseData> Comparisons() {
    yield return new TestCaseData(Bin(IrBinaryOp.Less, I(3), Length(_a)), true).SetArgDisplayNames("3 < length");
    yield return new TestCaseData(Bin(IrBinaryOp.Greater, Length(_a), I(3)), true).SetArgDisplayNames("length > 3");
    yield return new TestCaseData(Bin(IrBinaryOp.GreaterOrEqual, I(3), Length(_a)), false).SetArgDisplayNames("3 >= length");
    yield return new TestCaseData(Bin(IrBinaryOp.LessOrEqual, Length(_a), I(3)), false).SetArgDisplayNames("length <= 3");
    yield return new TestCaseData(Bin(IrBinaryOp.Less, new IrConvert(IrType.I64, I(3)), new IrConvert(IrType.I64, Length(_a))), true).SetArgDisplayNames("3L < (long)length");
  }

  [TestCaseSource(nameof(Comparisons))]
  public void EveryOrderOfTheComparison_IsAnswered(IrExpr test, bool isInside) {
    IrStmt write = Store(I(3)), other = Store(I(0));
    Becomes(Module(Made(16), new IrIf(test, Block(write), Block(other))), Module(Made(16), isInside ? write : other));
  }

  [Test]
  public void AComparisonOfSomethingElse_Stays() {
    Stays(Made(16), new IrIf(Bin(IrBinaryOp.Equal, Length(_a), I(3)), Block(Store(I(3))), null));
    Stays(Made(16), new IrIf(Bin(IrBinaryOp.Less, Length(_a), R(_n)), Block(Store(I(3))), null));
    // 256 bytes have a length of 0 in a byte.
    Stays(Made(256), new IrIf(Bin(IrBinaryOp.Less, I(3), new IrConvert(IrType.I32, new IrConvert(IrType.U8, Length(_a)))), Block(Store(I(3))), null));
    Stays(Made(16), new IrIf(Bin(IrBinaryOp.Less, new IrConst(IrType.F64, 3), new IrConvert(IrType.F64, Length(_a))), Block(Store(I(3))), null));
  }

  [Test]
  public void AChoice_IsTheElement() {
    IrStmt Read(IrExpr value) => Store(I(0), value);
    var element = new IrArrayLoad(R(_a), I(3));
    Becomes(Module(Made(16), Read(new IrConditional(Inside(I(3)), element, Byte(0)))), Module(Made(16), Read(element)));
    Stays(Made(16), Read(new IrConditional(Inside(R(_n)), new IrArrayLoad(R(_a), R(_n)), Byte(0))));
  }

  [Test]
  public void AListThatGetsShorter_KeepsItsTest() {
    IrExpr Made(params int[] values) => new IrCollection(IrCollectionOp.ListOf, _list, [.. values.Select(value => I(value))]);
    IrStmt list = new IrDeclare(_l, Made(1, 2, 3, 4)), last = new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), [R(_l)]));
    IrStmt Test() => new IrIf(Inside(I(3), _l), Block(Store(I(3))), null);
    Becomes(Module(CppDecidedSizeTests.Made(16), list, Test()), Module(CppDecidedSizeTests.Made(16), list, Store(I(3))));
    Stays(CppDecidedSizeTests.Made(16), list, last, Test());
  }

  /// <summary><c>$t4 = value; if (3 &lt; a.Length) a[3] = $t4</c>, as the JavaScript frontend writes.</summary>
  private static IrStmt[] Named(IrLocal local, IrExpr value, IrExpr? index = null) => [new IrDeclare(local, value), new IrIf(Inside(index ?? I(3)), Block(Store(index ?? I(3), R(local))), null)];

  [Test]
  public void ATemporaryOfTheStore_IsWrittenInItsPlace() {
    var value = new IrConvert(IrType.U8, R(_n));
    Becomes(Module([Made(16), .. Named(_t, value)]), Module(Made(16), Store(I(3), value)));
  }

  [Test]
  public void ANameOfTheSource_IsKept() {
    foreach (var name in new[] { "$t", "$total", "t4", "$k4" }) {
      var local = L(name, IrType.U8);
      Becomes(Module([Made(16), .. Named(local, new IrConvert(IrType.U8, R(_n)))]), Module(Made(16), new IrDeclare(local, new IrConvert(IrType.U8, R(_n))), Store(I(3), R(local))));
    }
  }

  [Test]
  public void ATemporarySomethingElseReads_IsKept() {
    var value = new IrConvert(IrType.U8, R(_n));
    Becomes(Module([Made(16), .. Named(_t, value), Store(I(0), R(_t))]), Module(Made(16), new IrDeclare(_t, value), Store(I(3), R(_t)), Store(I(0), R(_t))));
  }

  [Test]
  public void AValueThatMovesTheIndex_IsKeptInFront() {
    var value = new IrConvert(IrType.U8, new IrBind(_i, I(5)));
    Becomes(Module([Made(16), Counter(3), .. Named(_t, value, Bin(IrBinaryOp.And, R(_i), I(7)))]),
      Module(Made(16), Counter(3), new IrDeclare(_t, value), Store(Bin(IrBinaryOp.And, R(_i), I(7)), R(_t))));
  }

  [Test]
  public void AValueThatShowsTheIndex_IsKeptInFront() {
    IrStmt made = new IrDeclare(_a, new IrNewArray(_bytes, Bin(IrBinaryOp.And, R(_n), I(31))));
    var element = new IrArrayLoad(R(_a), I(3));
    Becomes(Module([made, .. Named(_t, element)]), Module(made, new IrDeclare(_t, element), Store(I(3), R(_t))));
    Becomes(Module([Made(16), .. Named(_t, element)]), Module(Made(16), Store(I(3), element)));
  }

  [Test]
  public void AValueThatReadsNothing_IsMovedWhateverShowsTheIndex() {
    IrStmt made = new IrDeclare(_a, new IrNewArray(_bytes, Bin(IrBinaryOp.And, R(_n), I(31)))), read = new IrDeclare(L("first", IrType.U8), new IrArrayLoad(R(_a), I(3)));
    var value = new IrConvert(IrType.U8, R(_n));
    Becomes(Module([made, read, .. Named(_t, value)]), Module(made, read, Store(I(3), value)));
  }

  [Test]
  public void ATemporaryAClosureWrites_IsKept() {
    var value = new IrConvert(IrType.U8, R(_n));
    IrStmt step = new IrDeclare(L("step", IrType.Function(IrType.Void, [])), IrLambda.Of([], IrType.Void, [], Block(new IrAssign(_t, Byte(9)))));
    Becomes(Module([Made(16), .. Named(_t, value), step]), Module(Made(16), new IrDeclare(_t, value), Store(I(3), R(_t)), step));
  }

  [Test]
  public void AnIndexWithAnEffect_IsComputed() {
    Stays(Made(16), Counter(), Guarded(Bin(IrBinaryOp.And, new IrBind(_i, I(5)), I(7))));
    Stays(Made(16), Guarded(Bin(IrBinaryOp.And, new IrCall("read", IrType.I32, [R(_a)]), I(7))));
  }

  [Test]
  public void AStoreWithAnotherBranchOrCondition_KeepsItsVariable() {
    var value = new IrConvert(IrType.U8, R(_n));
    IrStmt named = new IrDeclare(_t, value), store = Store(I(3), R(_t));
    Becomes(Module(Made(16), named, new IrIf(Inside(I(3)), Block(store), Block(Store(I(0))))), Module(Made(16), named, store));
    var isOne = Bin(IrBinaryOp.Equal, R(_n), I(1));
    Becomes(Module(Made(16), named, new IrIf(Bin(IrBinaryOp.LogicalAnd, Inside(I(3)), isOne), Block(store), null)), Module(Made(16), named, new IrIf(isOne, Block(store), null)));
  }

  [Test]
  public void AnIndexANeighbourMayWrite_KeepsTheValueInFront() {
    var value = new IrConvert(IrType.U8, R(_n));
    var step = new IrDeclare(L("step", IrType.Function(IrType.Void, [])), IrLambda.Of([], IrType.Void, [], Block(new IrAssign(_i, I(9)))));
    Becomes(Module([Made(16), Counter(3), step, .. Named(_t, value, Bin(IrBinaryOp.And, R(_i), I(7)))]),
      Module(Made(16), Counter(3), step, new IrDeclare(_t, value), Store(Bin(IrBinaryOp.And, R(_i), I(7)), R(_t))));
    // A division may trap.
    Becomes(Module([Made(16), .. Named(_t, value, Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.And, R(_n), I(7)), I(5)))]),
      Module(Made(16), new IrDeclare(_t, value), Store(Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.And, R(_n), I(7)), I(5)), R(_t))));
  }

  /// <summary><c>i - 1</c> in 64 bits, which the JavaScript frontend cuts to 32 and compares with what it cut.</summary>
  private static IrBinary Before(IrLocal counter) => Bin(IrBinaryOp.Subtract, new IrConvert(IrType.I64, R(counter)), new IrConst(IrType.I64, 1));

  private static IrExpr Cut(IrExpr number) => new IrConvert(IrType.I32, number);

  private static IrStmt Whole(IrLocal counter, bool isSwapped = false) {
    IrExpr whole = Before(counter), cut = new IrConvert(IrType.I64, Cut(whole));
    return new IrIf(Bin(IrBinaryOp.LogicalAnd, Inside(Cut(whole)), isSwapped ? Bin(IrBinaryOp.Equal, whole, cut) : Bin(IrBinaryOp.Equal, cut, whole)), Block(Store(Cut(whole))), null);
  }

  [TestCase(false)]
  [TestCase(true)]
  public void AnIndexThatIsCutAndLosesNothing_NeedsNoTest(bool isSwapped)
    => Becomes(Module(Made(16), Counter(1), CountedTo(I(17), Whole(_i, isSwapped))), Module(Made(16), Counter(1), CountedTo(I(17), Store(Cut(Before(_i))))));

  [Test]
  public void AnIndexThatMayLoseABit_KeepsItsTest() => Stays(Made(16), Whole(_n));

  [Test]
  public void AModuleWithoutSuchATest_IsItself() {
    foreach (var module in new[] { new IrModule("M", [Function("f", IrType.I32, [_n], new IrReturn(R(_n)))]), Module(new IrDeclare(_a, new IrNewArray(_bytes, Bin(IrBinaryOp.And, R(_n), I(31)))), Guarded(R(_n))) })
      Assert.That(CppDecidedSizes.Run(module), Is.SameAs(module));
  }

  [Test]
  public void TheLegalization_RunsItAsAPartOfO0015() {
    string Cpp(TargetPassOptions passes) => CppEmitter.Emit(CppEmitter.Legalize(Module(Made(16), Guarded(I(3))), () => PrecomputedImplementations.Module, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(Cpp(TargetPassOptions.Default), Does.Contain("a[3] = 7").And.Not.Contain("if ("));
    foreach (var passes in new[] { TargetPassOptions.None, new TargetPassOptions { Disabled = new HashSet<string> { "O0015" } } })
      Assert.That(Cpp(passes), Does.Contain("if ("));
  }

}
