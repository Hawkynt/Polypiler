using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Writes to lists at an index that is known to be inside (#3495): the test for an append at the length goes
/// and the write is an assignment; whatever may move the index, the list or its length keeps the test.
/// </summary>
[TestFixture]
public sealed class CppListStoreTests {

  private const string Test = "size())";

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static readonly IrLocal X = L("x", Ints);

  private static readonly IrLocal I = L("i", IrType.I32);

  private static readonly IrLocal K = L("k", IrType.I32);

  private static readonly IrLocal T = L("t", IrType.I32);

  private static readonly IrLocal N = L("n", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrExpr Get(IrExpr list, IrExpr index) => Op(IrCollectionOp.ListGet, IrType.I32, list, index);

  private static IrExpr Count(IrExpr list) => Op(IrCollectionOp.ListCount, IrType.I32, list);

  private static IrStmt Read(IrExpr list, IrExpr index) => new IrAssign(K, Get(list, index));

  /// <summary>What the JavaScript frontend gives for <c>list[index] = value</c>.</summary>
  private static IrIf Write(IrExpr list, IrExpr index, IrExpr value)
    => new(Bin(IrBinaryOp.Equal, index, Count(list)), Block(Do(IrCollectionOp.ListAdd, list, value)), Block(Do(IrCollectionOp.ListSet, list, index, value)));

  private static IrStmt Write(int value = 9) => Write(R(X), R(I), Num(value));

  private static IrConst Num(long value) => CppTestHarness.I(value);

  /// <summary>The body of <c>f</c> in the C++ of a module, a line a statement.</summary>
  private static string BodyOf(IrModule module) => Regex.Match(Text(module), @"^std::int32_t f\([^\n]*\{\n(.*?)\n\}$", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value.Replace("\n  ", "\n", StringComparison.Ordinal)[2..];

  private static string Text(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static IrFunction F(params IrStmt[] body) => Function("f", IrType.I32, [X, I, K, N], [.. body, new IrReturn(R(K))]);

  private static string Text(params IrStmt[] body) => BodyOf(new("M", [F(body)]));

  private static void Settled(string text) => Assert.That(text, Does.Not.Contain("push_back(").And.Contain("x[i] = 9").And.Not.Contain("ply_at(x, i) = 9"));

  /// <summary>The write needs no append, but its index may be below zero.</summary>
  private static void Below(string text) => Assert.That(text, Does.Not.Contain("push_back(").And.Contain("ply_at(x, i) = 9"));

  private static void Tested(string text) => Assert.That(text, Does.Contain("push_back(").And.Contain(Test));

  [Test]
  public void AnElementTheValueReads_IsAssignedInPlace() {
    var text = Text(new IrDeclare(T, Bin(IrBinaryOp.Multiply, Get(R(X), R(I)), Get(R(X), R(K)))), Write(R(X), R(I), R(T)));
    Assert.That(text, Is.EqualTo("ply_at(x, i) *= static_cast<std::uint32_t>(ply_at(x, k));\nreturn k;"));
  }

  [Test]
  public void TemporariesOfTheListTheIndexAndTheValue_AreWrittenInTheirPlaces() {
    var (list, index) = (L("t1", Ints), L("t2", IrType.I32));
    var next = Bin(IrBinaryOp.And, R(I), Num(3));
    var text = Text(new IrDeclare(list, R(X)), new IrDeclare(index, next), new IrDeclare(T, Bin(IrBinaryOp.Or, R(N), Get(R(X), next))), Write(R(list), R(index), R(T)));
    Assert.That(text, Is.EqualTo("ply_at(x, i & 3) |= n;\nreturn k;"));
  }

  [Test]
  public void ATemporaryReadAgain_OrOneWhoseValueWritesAVariable_Stays() {
    var value = Bin(IrBinaryOp.Subtract, R(N), Get(R(X), R(I)));
    var again = Text(new IrDeclare(T, value), Write(R(X), R(I), R(T)), new IrAssign(K, R(T)));
    var bound = Text(Read(R(X), R(N)), new IrDeclare(T, new IrBind(K, Num(3))), Write(R(X), R(N), R(T)));
    var assigned = Text(new IrDeclare(T, value), Write(R(X), R(I), R(T)), new IrAssign(T, Num(1)));
    Assert.Multiple(() => {
      Assert.That(again, Does.Contain("x[i] = t;\n").And.Not.Contain("push_back("));
      Assert.That(bound, Does.Contain("x[n] = t;\n").And.Not.Contain("push_back("));
      Assert.That(assigned, Does.Contain("x[i] = t;\n").And.Not.Contain("push_back("));
    });
  }

  [Test]
  public void AReadAWriteAndAnAppend_TellTheIndex() => Assert.Multiple(() => {
    Settled(Text(Read(R(X), R(I)), Write()));
    Settled(Text(Do(IrCollectionOp.ListSet, R(X), R(I), Num(1)), Write()));
    Assert.That(Text(Write(1), Write()).Split("push_back(").Length, Is.EqualTo(2), "the first write keeps its test, the second needs none");
    Tested(Text(Write()));
  });

  [Test]
  public void AConditionOnTheLength_TellsTheIndex() {
    var (index, count) = (R(I), Count(R(X)));
    IrStmt If(IrExpr condition) => new IrIf(condition, Block(Write()), null);
    IrStmt Unless(IrExpr condition) => new IrIf(condition, Block(new IrReturn(Num(0))), null);
    var positive = Bin(IrBinaryOp.Greater, R(N), Num(0));
    Assert.Multiple(() => {
      Below(Text(If(Bin(IrBinaryOp.Less, index, count))));
      Below(Text(If(Bin(IrBinaryOp.Greater, count, index))));
      Below(Text(If(new IrUnary(IrUnaryOp.LogicalNot, Bin(IrBinaryOp.LessOrEqual, count, index)))));
      Below(Text(If(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, index, count), positive))));
      Below(Text(Unless(Bin(IrBinaryOp.GreaterOrEqual, index, count)), Write()));
      Below(Text(Unless(Bin(IrBinaryOp.LogicalOr, positive, Bin(IrBinaryOp.GreaterOrEqual, index, count))), Write()));
      Below(Text(new IrWhile(Bin(IrBinaryOp.Less, index, count), Block(Write(), new IrAssign(I, Bin(IrBinaryOp.Add, R(I), Num(1)))))));
      Tested(Text(If(Bin(IrBinaryOp.LessOrEqual, index, count))));
      Tested(Text(If(Bin(IrBinaryOp.GreaterOrEqual, count, index))));
      Tested(Text(If(Bin(IrBinaryOp.Equal, count, index))));
      Tested(Text(If(Bin(IrBinaryOp.LogicalOr, Bin(IrBinaryOp.Less, index, count), positive))));
      Tested(Text(Unless(Bin(IrBinaryOp.LogicalAnd, positive, Bin(IrBinaryOp.GreaterOrEqual, index, count))), Write()));
      Tested(Text(If(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, index, count), Bin(IrBinaryOp.Equal, new IrBind(I, Num(7)), Num(7))))));
    });
  }

  [TestCase(2, false)]
  [TestCase(3, false)]
  [TestCase(4, true)]
  public void AConstantIndex_IsInsideUpToTheOneRead(int index, bool tests)
    => Assert.That(Text(Read(R(X), Num(3)), Write(R(X), Num(index), Num(9))).Contains("push_back(", StringComparison.Ordinal), Is.EqualTo(tests));

  [Test]
  public void AnIndexThatIsAnExpression_CountsByItsValue() {
    IrExpr Low(IrExpr index) => Bin(IrBinaryOp.And, index, Num(3));
    var deep = Enumerable.Range(0, 8).Aggregate((IrExpr)R(I), (index, _) => Bin(IrBinaryOp.Add, index, Num(1)));
    Assert.Multiple(() => {
      Assert.That(Text(Read(R(X), Low(R(I))), new IrDeclare(T, Low(R(I))), Write(R(X), R(T), Num(9))), Does.Contain("x[i & 3] = 9").And.Not.Contain("push_back("));
      Assert.That(Text(Read(R(X), Low(R(I))), new IrAssign(N, Low(R(I))), Write(R(X), R(N), Num(9))), Does.Contain("x[n] = 9").And.Not.Contain("push_back("));
      Tested(Text(Read(R(X), Low(R(I))), Write(R(X), Low(R(N)), Num(9))));
      Tested(Text(Read(R(X), deep), Write(R(X), deep, Num(9))));
      Tested(Text(Read(R(X), Get(R(X), Num(0))), Write(R(X), Get(R(X), Num(0)), Num(9))));
      Tested(Text(new IrDeclare(T, Low(R(I))), Read(R(X), R(T)), new IrAssign(I, Num(1)), Write(R(X), Low(R(I)), Num(9))));
    });
  }

  [Test]
  public void WhatMovesTheIndexOrTheList_KeepsTheTest() {
    var other = L("y", Ints);
    Assert.Multiple(() => {
      Tested(Text(Read(R(X), R(I)), new IrAssign(I, Num(1)), Write()));
      Tested(Text(Read(R(X), R(I)), new IrAssign(I, Bin(IrBinaryOp.Add, R(I), Num(1))), Write()));
      Tested(Text(Read(R(X), R(I)), new IrExprStmt(new IrStep(R(I), true, true, false)), Write()));
      Tested(Text(Read(R(X), R(I)), new IrAssign(X, Op(IrCollectionOp.ListNew, Ints)), Write()));
      Tested(Text(Read(R(X), R(I)), Do(IrCollectionOp.ListRemoveAt, R(X), Num(0)), Write()));
      Tested(Text(Read(R(X), R(I)), Do(IrCollectionOp.ListClear, R(X)), Write()));
      Tested(Text(new IrDeclare(other, R(X)), Read(R(X), R(I)), Do(IrCollectionOp.ListClear, R(other)), Write()));
      Settled(Text(Read(R(X), R(I)), Do(IrCollectionOp.ListInsert, R(X), Num(0), Num(4)), Write()).Replace("push_back(", "", StringComparison.Ordinal));
      Tested(Text(new IrDeclare(other, R(X)), Read(R(other), R(I)), new IrAssign(X, Op(IrCollectionOp.ListNew, Ints)), Write()));
    });
  }

  [Test]
  public void AStoreWhoseValueMovesTheList_TellsNothing() {
    var popped = new IrUnwrap(Op(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), R(X)));
    Tested(Text(Do(IrCollectionOp.ListSet, R(X), R(I), popped), Write()));
  }

  [Test]
  public void ACall_CountsByWhatItReaches() {
    var y = L("y", Ints);
    var pure = Function("pure", IrType.I32, [N], new IrReturn(Bin(IrBinaryOp.Add, R(N), Num(1))));
    var grows = Function("grows", IrType.Void, [y], Do(IrCollectionOp.ListAdd, R(y), Num(1)));
    var clears = Function("clears", IrType.Void, [y], Do(IrCollectionOp.ListClear, R(y)), new IrExprStmt(new IrCall("through", IrType.Void, [R(y)])));
    var through = Function("through", IrType.Void, [y], new IrExprStmt(new IrCall("clears", IrType.Void, [R(y)])));
    string Calling(IrExpr call) => BodyOf(new("M", [F(Read(R(X), R(I)), new IrExprStmt(call), Write()), pure, grows, clears, through]));
    var function = IrType.Function(IrType.Void);
    var handed = L("g", function);
    Assert.Multiple(() => {
      Settled(Calling(new IrCall("pure", IrType.I32, [R(N)])));
      Settled(Calling(new IrCall("grows", IrType.Void, [R(X)])));
      Tested(Calling(new IrCall("clears", IrType.Void, [R(X)])));
      Tested(Calling(new IrCall("through", IrType.Void, [R(X)])));
      Tested(BodyOf(new("M", [Function("f", IrType.I32, [X, I, K, handed], Read(R(X), R(I)), new IrExprStmt(new IrInvoke(IrType.Void, R(handed), [])), Write(), new IrReturn(R(K)))])));
    });
  }

  [Test]
  public void AListInAGlobal_IsKnownUntilTheGlobalIsWritten() {
    var global = new IrGlobal("g", Ints, Op(IrCollectionOp.ListNew, Ints));
    var held = new IrGlobalRef(global);
    var replaces = Function("replaces", IrType.Void, [], new IrGlobalAssign(global, Op(IrCollectionOp.ListNew, Ints)));
    string Global(params IrStmt[] body) => BodyOf(new("M", [F(body), replaces]) { Globals = [global] });
    var write = Write(held, R(I), Num(9));
    Assert.Multiple(() => {
      Assert.That(Global(Read(held, R(I)), write), Does.Contain("ply_g_g[i] = 9").And.Not.Contain("push_back("));
      Tested(Global(Read(held, R(I)), new IrGlobalAssign(global, R(X)), write));
      Tested(Global(Read(held, R(I)), new IrExprStmt(new IrCall("replaces", IrType.Void, [])), write));
    });
  }

  [Test]
  public void AListInAField_IsKnownUntilAFieldOfTheNameIsWritten() {
    var field = new IrField("words", Ints, false);
    var other = new IrField("other", Ints, false);
    var box = new IrStructType("Box");
    box.Define([field, other]);
    var (b, t) = (L("b", IrType.Struct(box)), L("t1", Ints));
    var held = new IrFieldLoad(R(b), field);
    var made = Op(IrCollectionOp.ListNew, Ints);
    var stores = Function("stores", IrType.Void, [b], new IrFieldStore(R(b), field, made));
    string Field(params IrStmt[] body) => BodyOf(new("M", [Function("f", IrType.I32, [b, X, I, K, N], [.. body, new IrReturn(R(K))]), stores]) { Types = [box] });
    IrStmt[] write = [new IrDeclare(t, held), Write(R(t), R(I), Num(9))];
    Assert.Multiple(() => {
      Assert.That(Field([Read(held, R(I)), .. write]), Does.Contain("(*b.words)[i] = 9").And.Not.Contain("push_back("));
      Assert.That(Field([Read(held, R(I)), new IrFieldStore(R(b), other, made), .. write]), Does.Not.Contain("push_back("));
      Tested(Field([Read(held, R(I)), new IrFieldStore(R(b), field, made), .. write]));
      Tested(Field([Read(held, R(I)), new IrExprStmt(new IrCall("stores", IrType.Void, [R(b)])), .. write]));
      Tested(Field([Read(held, R(I)), new IrAssign(b, new IrStructDefault(b.Type)), .. write]));
      Tested(Field([new IrDeclare(t, held), Read(R(t), R(I)), new IrFieldStore(R(b), field, made), Write(R(t), R(I), Num(9))]));
    });
  }

  [Test]
  public void StatementsThatHoldOthers_StartWithoutWhatTheseChange() {
    var clear = Do(IrCollectionOp.ListClear, R(X));
    var item = L("item", IrType.I32);
    var step = new IrAssign(K, Bin(IrBinaryOp.Divide, Num(6), R(K)));
    IrStmt Try(IrStmt body) => new IrTry(Block(body), [new IrCatch(IrExceptionClass.Exception, null, null, Block(Write()))], null);
    IrStmt Switch(IrStmt body) => new IrSwitch(R(N), [new([1], false, Block(body, new IrBreak())), new([], true, Block(Write(), new IrBreak()))]);
    IrStmt Each(IrStmt body) => new IrForEachCollection(R(L("y", Ints)), EnumerationMode.Live, item, null, Block(new IrAssign(K, R(item)), Write(), body));
    string Text(params IrStmt[] body) {
      var function = Function("f", IrType.I32, [X, L("y", Ints), I, K, N], [.. body, new IrReturn(R(K))]);
      return BodyOf(new("M", [function with { Locals = [.. function.Locals, item] }]));
    }

    Assert.Multiple(() => {
      Settled(Text(Read(R(X), R(I)), Block(Write())));
      Settled(Text(Read(R(X), R(I)), Try(step)));
      Settled(Text(Read(R(X), R(I)), Switch(step)));
      Tested(Text(Read(R(X), R(I)), Try(clear)));
      Assert.That(Text(Read(R(X), R(I)), Switch(clear), Write()).Split("push_back("), Has.Length.EqualTo(3), "a section and what follows");
      Tested(Text(Read(R(X), R(I)), Each(clear)));
    });
  }

  [Test]
  public void BodiesInExpressions_AreWalkedAsTheyRun() {
    var maybe = L("m", IrType.Optional(IrType.I32));
    var fails = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("negative")]));
    var closure = L("c", IrType.Function(IrType.I32));
    var own = L("y", Ints);
    var lambda = new IrLambda(closure.Type, [], [], [own], Block(new IrDeclare(own, Op(IrCollectionOp.ListOf, Ints, Num(1), Num(2))), new IrExprStmt(Get(R(own), Num(1))), Write(R(own), Num(0), Num(9)), new IrReturn(Num(1))));
    string Optional(IrExpr value) => BodyOf(new("M", [Function("f", IrType.I32, [X, I, K, N, maybe], new IrAssign(K, value), Write(), new IrReturn(R(K)))]));
    Assert.Multiple(() => {
      Settled(Text(Read(R(X), R(I)), new IrIf(Bin(IrBinaryOp.Less, R(N), Num(0)), Block(fails), null), Write()));
      Settled(Text(new IrWhile(Bin(IrBinaryOp.Less, R(N), Num(0)), Block(Read(R(X), R(I)), new IrIf(Bin(IrBinaryOp.Less, R(K), Num(0)), Block(fails), null), Write()))));
      Settled(Text(new IrAssign(K, new IrBlockValue(Block(Read(R(X), R(I)), Write()), R(K)))));
      Tested(Optional(new IrCoalesce(R(maybe), Get(R(X), R(I)))));
      Settled(Optional(Bin(IrBinaryOp.Add, Get(R(X), R(I)), new IrCoalesce(R(maybe), Num(1)))));
      Assert.That(Text(new IrDeclare(closure, lambda), new IrAssign(K, new IrInvoke(IrType.I32, R(closure), []))), Does.Contain("y[0] = 9").And.Not.Contain("push_back("));
      Tested(Text(Read(R(X), R(I)), new IrWriteLine(new IrStrConst("k")), Write()));
    });
  }

  [Test]
  public void PathsThatMeet_KnowWhatBothKnow() {
    var positive = Bin(IrBinaryOp.Greater, R(N), Num(0));
    var read = Read(R(X), R(I));
    Assert.Multiple(() => {
      Settled(Text(new IrIf(positive, Block(read), Block(read)), Write()));
      Settled(Text(new IrIf(positive, Block(read), Block(new IrReturn(Num(0)))), Write()));
      Settled(Text(new IrAssign(K, new IrConditional(positive, Get(R(X), R(I)), Get(R(X), R(I)))), Write()));
      Tested(Text(new IrIf(positive, Block(read), null), Write()));
      Tested(Text(new IrAssign(K, new IrConditional(positive, Get(R(X), R(I)), Num(0))), Write()));
      Tested(Text(new IrIf(Bin(IrBinaryOp.LogicalAnd, positive, Bin(IrBinaryOp.Equal, Get(R(X), R(I)), Num(0))), Block(new IrAssign(K, Num(1))), null), Write()));
    });
  }

  [Test]
  public void ALoop_StartsWithoutWhatItChanges() {
    var step = new IrAssign(I, Bin(IrBinaryOp.Add, R(I), Num(1)));
    var below = Bin(IrBinaryOp.Less, R(I), Num(9));
    Assert.Multiple(() => {
      Settled(Text(Read(R(X), R(I)), new IrWhile(Bin(IrBinaryOp.Less, R(K), Num(9)), Block(Write(), new IrAssign(K, Bin(IrBinaryOp.Add, R(K), Num(1)))))));
      Settled(Text(new IrFor(below, Block(Read(R(X), R(I)), Write()), Block(step))));
      Settled(Text(new IrDoWhile(Block(Read(R(X), R(I)), Write(), step), below)));
      Tested(Text(Read(R(X), R(I)), new IrWhile(below, Block(Write(), step))));
      Tested(Text(Read(R(X), R(I)), new IrDoWhile(Block(Write(), step), below)));
      Tested(Text(Read(R(X), R(I)), new IrFor(below, Block(Write()), Block(step))));
      Tested(Text(Read(R(X), R(I)), new IrWhile(below, Block(Write(), step, Do(IrCollectionOp.ListClear, R(X))))));
    });
  }

  [Test]
  public void AVariableAClosureReads_IsNeverKnown() {
    var closure = L("c", IrType.Function(IrType.I32));
    var lambda = new IrLambda(closure.Type, [I], [], [], Block(new IrReturn(R(I))));
    Tested(Text(new IrDeclare(closure, lambda), Read(R(X), R(I)), Write()));
  }

  [Test]
  public void TheTestForAStorePastTheEnd_AndTheLoopThatFillsHoles_GoAsWell() {
    var set = Do(IrCollectionOp.ListSet, R(X), R(I), Num(9));
    var past = new IrIf(Bin(IrBinaryOp.Greater, R(I), Count(R(X))), Block(new IrReturn(Num(0))), Block(set));
    var write = Write(1) as IrIf;
    var fill = new IrWhile(Bin(IrBinaryOp.Less, Count(R(X)), R(I)), Block(Do(IrCollectionOp.ListAdd, R(X), Num(0))));
    var text = Text(Read(R(X), R(I)), fill, write! with { Else = Block(past) });
    Assert.Multiple(() => {
      Assert.That(text, Is.EqualTo("k = ply_at(x, i);\nx[i] = 9;\nreturn k;"));
      Assert.That(Text(fill, write with { Else = Block(past) }), Does.Contain("while ").And.Contain(Test));
      Assert.That(Text(set, new IrIf(Bin(IrBinaryOp.Equal, R(I), Count(R(X))), Block(new IrReturn(Num(5))), null)), Is.EqualTo("ply_at(x, i) = 9;\nreturn k;"));
      Assert.That(Text(set, write with { Else = Block(new IrDeclare(T, R(N)), new IrAssign(K, R(T))) }), Does.Not.Contain("push_back(").And.Contain("k = t"));
    });
  }

  [Test]
  public void AModuleLegalizedTwice_IsTheSame() {
    var module = new IrModule("M", [F(new IrDeclare(T, Bin(IrBinaryOp.Xor, Get(R(X), R(I)), Get(R(X), R(K)))), Write(R(X), R(I), R(T)), Write(R(X), R(N), Num(9)))]);
    var once = Legalize(module, CppProfile.Cpp20);
    Assert.That(CppEmitter.Emit(once, CppProfile.Cpp20)[1].Content, Is.EqualTo(CppEmitter.Emit(Legalize(once, CppProfile.Cpp20), CppProfile.Cpp20)[1].Content));
  }

  [Test]
  public void AModuleThatWritesNoList_StaysTheSame() {
    var module = new IrModule("M", [F(Read(R(X), R(I)))]);
    Assert.That(CppListStores.Settle(module), Is.SameAs(module));
  }

  [TestCase(7, true)]
  [TestCase(5, false)]
  public void AnIndex_IsRememberedUpToTwelveNodes(int sums, bool tests) {
    var index = Enumerable.Range(0, sums).Aggregate((IrExpr)R(I), (made, _) => Bin(IrBinaryOp.And, made, Num(7)));
    Assert.That(Text(Read(R(X), index), Write(R(X), index, Num(9))).Contains("push_back(", StringComparison.Ordinal), Is.EqualTo(tests));
  }

  // A method of the module counts by its body, a virtual one by every body it may select, a new object by its constructor.
  [TestCase("n = b.Look(n);", false)]
  [TestCase("n = b.Cut(x);", true)]
  [TestCase("n = b.Pick(x);", true)]
  [TestCase("n = b.Same(n);", false)]
  [TestCase("n = Box.Twice(n);", false)]
  [TestCase("b = new Box();", false)]
  [TestCase("b = new Small(x);", true)]
  [TestCase("n = face.Any(n);", true)]
  [TestCase("if (n < 0) throw new ArgumentException(\"n\");", false)]
  [TestCase("foreach (var e in Up(2)) n += e;", true)]
  [TestCase("x.RemoveAt(0);", true)]
  public void AMethod_CountsByEveryBodyItMayRun(string between, bool tests) {
    var text = Text(ImportCSharp($$"""
      using System; using System.Collections.Generic;
      public interface IFace { int Any(int n); }
      public class Box : IFace {
        public int Look(int n) => n + 1;
        public int Cut(List<int> l) { l.Clear(); return 0; }
        public virtual int Pick(List<int> l) => l.Count;
        public virtual int Same(int n) => n;
        public static int Twice(int n) => n * 2;
        public int Any(int n) => n;
      }
      public class Small : Box {
        public Small(List<int> l) { l.Clear(); }
        public override int Pick(List<int> l) { l.Clear(); return 1; }
        public override int Same(int n) => n - 1;
      }
      public static class Snippet {
        static IEnumerable<int> Up(int n) { for (int i = 0; i < n; ++i) yield return i; }
        public static int F(List<int> x, Box b, IFace face, int i, int n) { x[i] = 1; {{between}} if (i == x.Count) x.Add(9); else x[i] = 9; return n; }
      }
      """));
    Assert.That(text.Contains("push_back(9)", StringComparison.Ordinal), Is.EqualTo(tests), text);
  }

}
