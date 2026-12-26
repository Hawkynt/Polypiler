using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Tests of the length of a local array or list that are always the same (#3666). Every module is run by the interpreter
/// before and after; the values java prints are those of node for the same source.
/// </summary>
[TestFixture]
public sealed class JvmKnownLengthsTests {

  private static readonly IrType _listType = IrType.List(IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _list = L("list", _listType);
  private static readonly IrLocal _other = L("other", _listType);
  private static readonly IrLocal _array = L("array", IrType.Array(IrType.I32));

  private static readonly int[] _inputs = [-1, 0, 1, 3, 4, 5, 15, 16, 17];

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrExpr Get(IrLocal list, IrExpr index) => Op(IrCollectionOp.ListGet, IrType.I32, R(list), index);

  private static IrStmt Add(IrLocal list, IrExpr value) => new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(list), value));

  private static IrStmt Set(IrLocal list, IrExpr index, IrExpr value) => new IrExprStmt(Op(IrCollectionOp.ListSet, IrType.Void, R(list), index, value));

  /// <summary>A new list of zeros.</summary>
  private static IrExpr Made(IrExpr length) => Op(IrCollectionOp.ListFromArray, _listType, new IrNewArray(_array.Type, length));

  /// <summary><c>list[index] = value</c> as the JavaScript frontend gives it.</summary>
  private static IrStmt Store(IrLocal list, IrExpr index, IrExpr value)
    => new IrIf(Bin(IrBinaryOp.Equal, index, Count(list)), Block(Add(list, value)), Block(Set(list, index, value)));

  /// <summary><c>array[index] = value</c> of a typed array.</summary>
  private static IrStmt Ignoring(IrExpr index, IrExpr value) => new IrIf(Inside(index), Block(new IrStore(R(_array), index, value)), null);

  private static IrExpr Inside(IrExpr index) => Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_array))), new IrConvert(IrType.U32, index));

  /// <summary><c>for (i = 0; i &lt; end; ++i) body</c>.</summary>
  private static IrStmt Loop(IrExpr end, params IrStmt[] body) => Loop(_i, end, body);

  private static IrStmt Loop(IrLocal at, IrExpr end, params IrStmt[] body) => new IrBlock([
    new IrDeclare(at, I(0)),
    new IrFor(Bin(IrBinaryOp.Less, R(at), end), Block(body), Block(new IrAssign(at, Bin(IrBinaryOp.Add, R(at), I(1)))))
  ]);

  private static IrModule Module(params IrStmt[] body) => new("M", [Function("f", IrType.I32, [_n], body)]);

  /// <summary>A module whose <c>f</c> hands its list to <c>g</c>.</summary>
  private static IrModule Calling(IrType result, params IrStmt[] callee) => new("M", [
    Function("f", IrType.I32, [_n], new IrDeclare(_list, Made(I(4))), new IrExprStmt(new IrCall("g", result, [R(_list), I(1)])), Store(_list, I(3), I(7)), new IrReturn(Get(_list, I(3)))),
    Function("g", false, result, [_other, _i], callee)
  ]);

  private static string Ran(IrModule module, int n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>How many comparisons with a length, those of loops aside, the first function has left; the results are those of before.</summary>
  private static int Left(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var written = JvmKnownLengths.Run(module);
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    foreach (var n in _inputs)
      Assert.That(Ran(written, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    return Tests(written.Functions[0].Body);
  }

  private static int Tests(IrBlock block) => block.Statements.Sum(statement
    => (statement is IrWhile or IrFor ? 0 : IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Count(node => node is IrBinary { Op: >= IrBinaryOp.Equal } test && IrTree.Nodes(test).Any(part => part is IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount })))
      + (statement is IrBlock inner ? Tests(inner) : IrTree.Blocks(statement).Sum(Tests)));

  private static IrStmt Result(IrLocal list) => new IrReturn(Bin(IrBinaryOp.Add, Count(list), Get(list, I(0))));

  [TestCase(15, 0)]
  [TestCase(16, 0)]
  [TestCase(17, 1)]
  public void ALoopOverAListOfConstantLength(int end, int left)
    => Assert.That(Left(Module(new IrDeclare(_list, Made(I(16))), Loop(I(end), Store(_list, R(_i), Bin(IrBinaryOp.Add, R(_i), R(_n)))), Result(_list))), Is.EqualTo(left));

  [Test]
  public void ALoopToTheLengthTheListWasMadeWith() {
    Assert.That(Left(Module(new IrDeclare(_list, Made(R(_n))), Loop(R(_n), Store(_list, R(_i), R(_i))), Add(_list, I(1)), Result(_list))), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, Made(R(_n))), Loop(Bin(IrBinaryOp.Add, R(_n), I(1)), Store(_list, R(_i), R(_i))), Add(_list, I(1)), Result(_list))), Is.EqualTo(1));
    Assert.That(Left(Module(new IrDeclare(_list, Made(R(_n))), new IrAssign(_n, I(5)), Loop(R(_n), Store(_list, R(_i), R(_i))), Result(_list))), Is.EqualTo(1), "n is another number now");
  }

  [Test]
  public void ALoopToTheLengthOfTheList_AsksNothingInside()
    => Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), Add(_list, R(_n)), Loop(Count(_list), Store(_list, R(_i), R(_i))), Result(_list))), Is.Zero);

  [TestCase(-1, 0)]
  [TestCase(0, 0)]
  [TestCase(3, 0)]
  [TestCase(4, 0)]
  [TestCase(5, 0)]
  public void AConstantIndex_TrapsAndAppendsAsBefore(int index, int left)
    => Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), Store(_list, I(index), R(_n)), Result(_list))), Is.EqualTo(left));

  [Test]
  public void AnAppendThatRuns_CountsForTheStoresBehindIt() {
    var written = JvmKnownLengths.Run(Module(new IrDeclare(_list, Made(I(4))), Store(_list, I(4), I(9)), Store(_list, I(4), R(_n)), Result(_list))).Functions[0].Body;
    Assert.That(IrTree.Nodes(written).OfType<IrCollection>().Select(node => node.Op).Where(op => op is IrCollectionOp.ListAdd or IrCollectionOp.ListSet), Is.EqualTo(new[] { IrCollectionOp.ListAdd, IrCollectionOp.ListSet }));
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), Store(_list, I(4), I(9)), Store(_list, I(4), R(_n)), Result(_list))), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), Store(_list, R(_n), I(9)), Store(_list, I(4), I(1)), Store(_list, I(3), I(1)), Result(_list))), Is.EqualTo(2), "whether n is 4 is open");
    Assert.That(Left(Module(new IrDeclare(_list, Op(IrCollectionOp.ListNew, _listType)), Add(_list, I(1)), new IrExprStmt(Op(IrCollectionOp.ListInsert, IrType.Void, R(_list), I(0), I(2))), Store(_list, I(1), R(_n)), Result(_list))), Is.Zero);
  }

  [Test]
  public void SeveralOpenTests_AreAskedAgainUntilNoAssumptionIsLeft() {
    // Each list is as long as the one before it lets it be: one test after the other opens.
    var lists = Enumerable.Range(0, 7).Select(index => L("l" + index, _listType)).ToList();
    var body = new List<IrStmt>();
    foreach (var list in lists)
      body.Add(new IrDeclare(list, Made(I(2))));
    body.Add(Store(lists[0], R(_n), I(1)));
    foreach (var (before, list) in lists.Zip(lists.Skip(1))) {
      var at = L("at " + list.Name, IrType.I32);
      body.Add(new IrDeclare(at, Count(before)));
      body.Add(Store(list, R(at), I(1)));
      body.Add(new IrDeclare(L("then " + list.Name, IrType.I32), Count(list)));
    }

    body.Add(new IrReturn(lists.Select(Count).Aggregate((left, right) => Bin(IrBinaryOp.Add, left, right))));
    Assert.That(Left(Module([.. body])), Is.GreaterThan(0));
  }

  private static IEnumerable<TestCaseData> OtherUses() {
    static TestCaseData Case(string name, int left, params IrStmt[] between)
      => new TestCaseData(left, between).SetArgDisplayNames(name);

    yield return Case("nothing", 0);
    yield return Case("read", 0, new IrAssign(_n, Bin(IrBinaryOp.Add, Get(_list, I(1)), Op(IrCollectionOp.ListIndexOfStrict, IrType.I32, R(_list), I(3)))));
    yield return Case("walked", 0, new IrForEachCollection(R(_list), EnumerationMode.Live, _i, null, Block(new IrAssign(_n, R(_i)))));
    yield return Case("copied", 0, new IrDeclare(_array, Op(IrCollectionOp.ListCopyToArray, _array.Type, R(_list))), Ignoring(I(3), I(1)));
    yield return Case("another new list", 0, new IrAssign(_list, Op(IrCollectionOp.ListOf, _listType, I(1), I(2), I(3), I(4))));
    yield return Case("a shorter list", 0, new IrAssign(_list, Made(I(3))));
    yield return Case("perhaps a shorter list", 1, new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(new IrAssign(_list, Made(I(3)))), null));
    yield return Case("removed from", 1, new IrExprStmt(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(_list), I(0))));
    yield return Case("cleared", 1, new IrExprStmt(Op(IrCollectionOp.ListClear, IrType.Void, R(_list))));
    yield return Case("another name", 1, new IrDeclare(_other, R(_list)), new IrExprStmt(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(_other), I(0))));
    yield return Case("the list of another name", 1, new IrDeclare(_other, Made(I(3))), new IrAssign(_list, R(_other)));
    yield return Case("bound", 1, new IrExprStmt(Op(IrCollectionOp.ListCount, IrType.I32, new IrBind(_list, Made(I(3))))));
  }

  [TestCaseSource(nameof(OtherUses))]
  public void TheListIsUsedInBetween(int left, IrStmt[] between)
    => Assert.That(Left(Module([new IrDeclare(_list, Made(I(4))), .. between, Store(_list, I(3), R(_n)), Result(_list)])), Is.EqualTo(left));

  /// <summary>A use that may change the list, by another function of the module.</summary>
  private static IrStmt Shared(IrLocal list) => new IrExprStmt(new IrCall("g", IrType.Void, [R(list)]));

  private static IrModule Sharing(params IrStmt[] body) => new("M", [
    .. Module([.. body, Result(_list)]).Functions,
    Function("g", false, IrType.Void, [_other], new IrIf(Bin(IrBinaryOp.Greater, Count(_other), I(3)), Block(new IrExprStmt(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(_other), I(0)))), null), Add(_other, I(1)))
  ]);

  [Test]
  public void AnotherUse_CountsFromThereOn() {
    var (j, k) = (L("j", IrType.I32), L("k", IrType.I32));
    var made = new IrDeclare(_list, Made(I(4)));
    Assert.That(Left(Sharing(made, Store(_list, I(3), R(_n)), Shared(_list))), Is.Zero);
    Assert.That(Left(Sharing(made, Shared(_list), Store(_list, I(3), R(_n)))), Is.EqualTo(1));
    Assert.That(Left(Sharing(made, Loop(I(3), Store(_list, I(3), R(_n)), Shared(_list)))), Is.EqualTo(1), "the loop comes back");
    Assert.That(Left(Sharing(made, Loop(I(3), Store(_list, I(3), R(_n))), Loop(k, I(3), Loop(j, I(2), Shared(_list))))), Is.Zero, "another loop");
    Assert.That(Left(Sharing(made, Loop(I(3), Store(_list, I(3), R(_n)), Loop(j, I(2), Shared(_list)), Shared(_list)))), Is.EqualTo(1), "the outer loop comes back");
    var inner = L("inner", _listType);
    Assert.That(Left(Sharing(made, Loop(I(3), new IrDeclare(inner, Made(I(2))), Store(inner, I(1), R(_n)), Shared(inner)))), Is.Zero, "a new list in every pass");
    Assert.That(Left(Sharing(made, Loop(I(3), new IrDeclare(inner, Made(I(2))), Loop(j, I(2), Store(inner, I(1), R(_n)), Shared(inner))))), Is.EqualTo(1));
    Assert.That(Left(Sharing(made, new IrDeclare(_i, I(3)), new IrWhile(Bin(IrBinaryOp.Less, R(_i), Count(_list)), Block(Store(_list, R(_i), R(_n)), Shared(_list), new IrAssign(_i, I(9)))))), Is.EqualTo(1));
    Assert.That(Left(Sharing(made, new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(Shared(_list)), Block(Store(_list, I(3), I(1)))))), Is.EqualTo(1), "the order of the text decides");
  }

  [Test]
  public void AConstantOfTheModule_IsItsValue() {
    var size = new IrConstRef(new("SIZE", IrType.I32, [16]));
    Assert.That(Left(Module(new IrDeclare(_list, Made(size)), Loop(size, Store(_list, R(_i), R(_n))), Result(_list)) with { Constants = [size.Constant] }), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, Op(IrCollectionOp.ListFromArray, _listType, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(4)), new IrNewArray(_array.Type, I(4)), new IrNewArray(_array.Type, I(3))))), Store(_list, I(3), I(1)), Result(_list))), Is.EqualTo(1), "one of two arrays");
    var test = new IrDeclare(L("same", IrType.Bool), Bin(IrBinaryOp.Equal, size, I(16)));
    Assert.That(JvmKnownLengths.Run(Module(new IrDeclare(_list, Made(size)), test, Store(_list, I(3), I(1)), Result(_list))).Functions[0].Body.Statements[1], Is.SameAs(test), "no length");
  }

  [Test]
  public void ALiteral_IsAsLongAsItSays() {
    var literal = new IrIntrinsic(IrIntrinsicOp.ArrayOf, _array.Type, [I(1), R(_n), I(3), I(4)]);
    Assert.That(Left(Module(new IrDeclare(_array, literal), new IrDeclare(_list, Op(IrCollectionOp.ListFromArray, _listType, literal)), Store(_list, I(3), R(_n)), Ignoring(I(3), I(1)), Result(_list))), Is.Zero);
  }

  [Test]
  public void AListInAnotherList_IsKnownElsewhere() {
    var lists = L("lists", IrType.List(_listType));
    var inner = L("inner", _listType);
    Assert.That(Left(Module(
      new IrDeclare(_list, Made(I(4))),
      new IrDeclare(lists, Op(IrCollectionOp.ListOf, lists.Type, R(_list))),
      new IrForEachCollection(R(lists), EnumerationMode.Live, inner, null, Block(new IrExprStmt(Op(IrCollectionOp.ListClear, IrType.Void, R(inner))), Store(inner, I(0), I(1)))),
      Store(_list, I(1), R(_n)), Store(lists, 0), Result(_list))), Is.EqualTo(2));

    static IrStmt Store(IrLocal list, params object[] rest) => rest is [IrExpr index, IrExpr value]
      ? JvmKnownLengthsTests.Store(list, index, value)
      : new IrIf(Bin(IrBinaryOp.Equal, I(0), Count(list)), Block(new IrReturn(I(0))), null);
  }

  [Test]
  public void AFunctionThatKeepsTheLength_IsNoOtherUse() {
    Assert.That(Left(Calling(IrType.Void, Set(_other, R(_i), Get(_other, I(0))))), Is.Zero);
    Assert.That(Left(Calling(IrType.Void, new IrIf(Bin(IrBinaryOp.Greater, R(_i), I(0)), Block(new IrExprStmt(new IrCall("g", IrType.Void, [R(_other), Bin(IrBinaryOp.Subtract, R(_i), I(1))]))), null))), Is.Zero, "calls itself");
    Assert.That(Left(Calling(IrType.Void, Add(_other, I(1)))), Is.EqualTo(1));
    Assert.That(Left(Calling(IrType.Void, new IrExprStmt(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(_other), I(0))))), Is.EqualTo(1));
    Assert.That(Left(Calling(_listType, new IrReturn(R(_other)))), Is.EqualTo(1));
    Assert.That(Left(Calling(IrType.Void, new IrIf(Bin(IrBinaryOp.Greater, R(_i), I(0)), Block(Add(_other, I(1)), new IrExprStmt(new IrCall("g", IrType.Void, [R(_other), I(0)]))), null))), Is.EqualTo(1));
    Assert.That(Left(Calling(IrType.Void, new IrExprStmt(new IrBlockValue(Block(Set(_other, I(0), I(1))), I(0))))), Is.EqualTo(1), "a block value is not looked into");
  }

  [Test]
  public void AParameter_HasALength_WhereItIsAnArray() {
    var caller = Function("f", IrType.I32, [_n], new IrDeclare(_array, new IrNewArray(_array.Type, I(3))), new IrReturn(new IrCall("g", IrType.I32, [R(_array)])));
    var callee = Function("g", false, IrType.I32, [_array], Loop(new IrArrayLength(R(_array)), Ignoring(R(_i), I(2))), Ignoring(I(0), I(1)), new IrReturn(new IrArrayLoad(R(_array), I(2))));
    var written = JvmKnownLengths.Run(new IrModule("M", [caller, callee]));
    Assert.That(IrVerifier.Verify(written), Is.Empty);
    Assert.That(Tests(written.Functions[1].Body), Is.EqualTo(1), "the array may be empty");
    Assert.That(Ran(written, 0), Is.EqualTo(Ran(new IrModule("M", [caller, callee]), 0)));

    var list = Function("g", false, IrType.I32, [_other], Store(_other, I(0), I(1)), new IrReturn(Count(_other)));
    Assert.That(Tests(JvmKnownLengths.Run(new IrModule("M", [list])).Functions[0].Body), Is.EqualTo(1), "a caller may know the list by two names");
  }

  [Test]
  public void AnArray_IsKnownByItsVariable() {
    var made = new IrDeclare(_array, new IrNewArray(_array.Type, I(4)));
    IrStmt end = new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLength(R(_array)), new IrArrayLoad(R(_array), I(0))));
    Assert.That(Left(Module(made, Loop(I(4), Ignoring(R(_i), R(_n))), end)), Is.Zero);
    Assert.That(Left(Module(made, Loop(I(5), Ignoring(R(_i), R(_n))), end)), Is.EqualTo(1));
    Assert.That(Left(Module(made, Ignoring(I(-1), R(_n)), Ignoring(I(4), R(_n)), Ignoring(R(_n), I(1)), end)), Is.EqualTo(2), "-1 as an unsigned number is not looked into");
    Assert.That(Left(Module(made, new IrAssign(_array, new IrNewArray(_array.Type, Bin(IrBinaryOp.Add, new IrArrayLength(R(_array)), I(1)))), Ignoring(I(4), R(_n)), end)), Is.Zero);
    Assert.That(Left(Module(made, new IrAssign(_array, new IrNewArray(_array.Type, new IrStep(R(_n), true, true, false))), Ignoring(I(0), I(2)), end)), Is.EqualTo(1));
    Assert.That(Left(Module(made, new IrDeclare(_i, I(0)), new IrAssign(_i, new IrConditional(Inside(new IrStep(R(_n), true, true, false)), I(1), I(0))), end)), Is.EqualTo(1), "the statement writes a variable");
    Assert.That(Left(Module(made, new IrDeclare(_i, new IrConditional(Inside(I(3)), I(1), I(0))), new IrReturn(new IrConditional(Inside(I(4)), I(1), R(_i))))), Is.Zero);
  }

  [Test]
  public void AnArrayOrListALoopGives_IsNotKnown() {
    var rows = L("rows", IrType.List(_array.Type));
    var row = new IrNewArray(_array.Type, I(4));
    var made = new IrDeclare(rows, Op(IrCollectionOp.ListOf, rows.Type, row, row));
    IrStmt end = new IrReturn(Count(rows));
    Assert.That(Left(Module(made, new IrForEachCollection(R(rows), EnumerationMode.Live, _array, null, Block(Ignoring(I(3), R(_n)))), end)), Is.EqualTo(1));
    Assert.That(Left(Module(new IrForEachCollection(Op(IrCollectionOp.ListOf, rows.Type, row), EnumerationMode.Live, _array, null, Block(Ignoring(I(3), R(_n)))), new IrReturn(I(1)))), Is.EqualTo(1));
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrForEachSequence(_i, new IrArraySequence(row), Block(Store(_list, I(3), R(_i)))), Result(_list))), Is.Zero);
  }

  [Test]
  public void AListDeclaredWithoutOne_IsKnownBehindEveryBranch() {
    var odd = Bin(IrBinaryOp.Equal, R(_n), I(3));
    Assert.That(Left(Module(new IrDeclare(_list, null), new IrIf(odd, Block(new IrAssign(_list, Made(I(4)))), Block(new IrAssign(_list, Made(I(6))))), Store(_list, I(3), R(_n)), Result(_list))), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, null), new IrIf(odd, Block(new IrAssign(_list, Made(I(4)))), Block(new IrAssign(_list, Made(I(3))))), Store(_list, I(3), R(_n)), Result(_list))), Is.EqualTo(1));
  }

  [Test]
  public void AnArrayPassedByReference_IsNotKnown() {
    var passed = _array with { Name = "passed", Mode = IrLocalMode.Ref };
    var module = Module(new IrDeclare(_array, new IrNewArray(_array.Type, I(4))), new IrExprStmt(new IrCall("g", IrType.Void, [new IrRef(R(_array))])), Ignoring(I(3), R(_n)), new IrReturn(new IrArrayLength(R(_array))));
    Assert.That(Left(module with { Functions = [.. module.Functions, Function("g", false, IrType.Void, [passed], new IrRefStore(passed, new IrNewArray(_array.Type, I(2))))] }), Is.EqualTo(1));
  }

  [Test]
  public void AComparisonKeptAsAValue_IsAConstant() {
    var inside = L("inside", IrType.Bool);
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrDeclare(inside, new IrUnary(IrUnaryOp.LogicalNot, Bin(IrBinaryOp.Less, I(4), Count(_list)))), new IrReturn(new IrConditional(R(inside), I(1), I(2))))), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrDeclare(inside, Bin(IrBinaryOp.Less, I(3), Count(_list))), new IrReturn(new IrConditional(R(inside), I(1), I(2))))), Is.Zero);
  }

  [Test]
  public void AnArrayThatMayBeNull_StillTraps() {
    var other = L("b", _array.Type);
    var length = new IrArrayLength(R(_array));
    foreach (var test in new[] { Bin(IrBinaryOp.GreaterOrEqual, length, length), Bin(IrBinaryOp.Equal, length, new IrArrayLength(R(other))), Bin(IrBinaryOp.GreaterOrEqual, length, I(0)), Bin(IrBinaryOp.GreaterOrEqual, new IrConvert(IrType.U32, length), U32(0)) })
      Assert.That(Left(Module(new IrDeclare(other, new IrNull(_array.Type)), new IrDeclare(_array, R(other)), new IrIf(test, Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.EqualTo(1), test.ToString());
  }

  [Test]
  public void EveryComparison_IsAnswered_EitherWay() {
    foreach (var op in new[] { IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual })
      foreach (var at in new[] { 3, 4, 5 })
        foreach (var isLeft in new[] { false, true })
          Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrIf(isLeft ? Bin(op, Count(_list), I(at)) : Bin(op, I(at), Count(_list)), Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.Zero, $"{op} {at} {isLeft}");
  }

  [Test]
  public void WideAndFloatIndexes() {
    var made = new IrDeclare(_list, Made(I(4)));
    Assert.That(Left(Module(made, new IrIf(Bin(IrBinaryOp.Less, I64(3), new IrConvert(IrType.I64, Count(_list))), Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.Zero);
    Assert.That(Left(Module(made, new IrIf(Bin(IrBinaryOp.Less, U64(3), new IrConvert(IrType.U64, Count(_list))), Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.EqualTo(1));
    Assert.That(Left(Module(made, new IrIf(Bin(IrBinaryOp.Less, F64(3), new IrConvert(IrType.F64, Count(_list))), Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.EqualTo(1));
    Assert.That(Left(Module(made, new IrIf(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, I(3), R(_n)), Count(_list)), Block(new IrReturn(I(1))), null), new IrReturn(I(2)))), Is.EqualTo(1), "the division traps");
  }

  [Test]
  public void AClosureThatKnowsTheList() {
    var type = IrType.Function(IrType.I32);
    var made = new IrDeclare(_list, Made(I(4)));
    var capturing = new IrLambda(type, [_list], [], [], Block(Store(_list, I(3), I(1)), new IrReturn(I(1))));
    Assert.That(Tests(JvmKnownLengths.Run(Module(made, new IrDeclare(L("g", type), capturing), Store(_list, I(3), R(_n)), Result(_list))).Functions[0].Body), Is.EqualTo(2), "one in the closure, one behind it");
    var free = capturing with { Captures = [], Body = Block(new IrReturn(I(1))) };
    Assert.That(Tests(JvmKnownLengths.Run(Module(made, new IrDeclare(L("g", type), free), Store(_list, I(3), R(_n)), Result(_list))).Functions[0].Body), Is.Zero);
  }

  [Test]
  public void WhatNothingReaches_StaysAsItIs()
    => Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrIf(Bin(IrBinaryOp.Greater, Count(_list), I(9)), Block(Store(_list, R(_n), I(1))), null), Store(_list, I(3), R(_n)), Result(_list))), Is.Zero);

  [Test]
  public void OneNodeInTwoPlaces_IsAnsweredForBoth() {
    var inside = new IrExprStmt(new IrConditional(Bin(IrBinaryOp.Less, R(_i), Count(_list)), I(1), I(0)));
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrDeclare(_i, I(3)), inside, new IrAssign(_i, I(4)), inside, Result(_list))), Is.EqualTo(2));
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrDeclare(_i, I(3)), inside, new IrAssign(_i, I(2)), inside, new IrIf(B(false), Block(inside), null), Result(_list))), Is.Zero);
    Assert.That(Left(Module(new IrDeclare(_list, Made(I(4))), new IrDeclare(_i, I(3)), new IrIf(B(false), Block(inside), null), inside, Result(_list))), Is.Zero);
  }

  [Test]
  public void AFunctionOverTheBudget_StaysAsItIs() {
    // Every loop repeats those inside it.
    var body = Block(Store(_list, I(3), R(_n)));
    for (var depth = 0; depth < 12; ++depth) {
      var at = L("d" + depth, IrType.I32);
      body = Block(new IrDeclare(at, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(at), I(1)), new([.. body.Statements, new IrAssign(at, Bin(IrBinaryOp.Add, R(at), I(1)))])));
    }

    Assert.That(Left(Module([new IrDeclare(_list, Made(I(4))), .. body.Statements, Result(_list)])), Is.EqualTo(1));
  }

  [Test]
  public void AModuleWithoutSuchTests_IsTheSame() {
    var module = Module(new IrReturn(R(_n)));
    Assert.That(JvmKnownLengths.Run(module), Is.SameAs(module));
    module = Module(new IrDeclare(_list, Made(I(4))), new IrExprStmt(new IrBlockValue(Block(), I(1))), Store(_list, I(3), I(1)), Result(_list));
    Assert.That(JvmKnownLengths.Run(module), Is.SameAs(module));
  }

  private const string Source = """
    export function copy(x) {
      /** @type {uint8[]} */
      const r = new Array(16);
      for (let i = 0; i < 16; i++) r[i] = i + x;
      let sum = 0;
      for (let i = 0; i < r.length; i++) sum += r[i];
      r.push(1);
      return sum | 0;
    }
    export function ignore(n) {
      const r = new Uint8Array(4);
      for (let i = 0; i <= n; i++) r[i] = i + 1;
      return (r[0] + r[1] + r[2] + r[3]) | 0;
    }
    """;

  private static IrModule Legal(TargetPassOptions? passes)
    => JvmEmitter.Legalize(JavaScriptFrontend.Import("Lengths.mjs", Source).Module!, () => PrecomputedImplementations.Module, passes: passes);

  private static int Appends(IrModule module)
    => IrTree.Nodes(module.Functions.Single(function => function.Name == "copy").Body).Count(node => node is IrCollection { Op: IrCollectionOp.ListAdd });

  [Test]
  public void TheOptions_SwitchItOff() {
    Assert.That(Appends(Legal(null)), Is.EqualTo(1), "push alone");
    Assert.That(Appends(Legal(TargetPassOptions.None)), Is.EqualTo(2));
  }

  [Test]
  public void Java_PrintsTheValuesOfNode() => Assert.That(RunHarness(JvmEmitter.Emit(Legal(null), JvmProfile.Default, new JvmEmitOptions()), """
    public class Harness {
      public static void main(String[] args) {
        for (int n : new int[] { 0, 1, 3, 5 }) System.out.println(Lengths.copy(n) + " " + Lengths.ignore(n));
      }
    }
    """), Is.EqualTo("120 1\n136 3\n168 10\n200 10"));

}
