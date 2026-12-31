using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Lists that are made with their elements: a write below their number is no append, whether that is a constant (#4211) or
/// what a condition compares the index with (#4212), and a list of zeros that never grows is a <c>std::array</c>.
/// </summary>
[TestFixture]
public sealed class CppListLengthTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);
  private static readonly IrType Row = IrType.Array(IrType.I32);
  private static readonly IrLocal X = L("x", Ints);
  private static readonly IrLocal Y = L("y", Ints);
  private static readonly IrLocal Z = L("z", Ints);
  private static readonly IrLocal A = L("a", Row);
  private static readonly IrLocal N = L("n", IrType.I32);
  private static readonly IrLocal K = L("k", IrType.I32);
  private static readonly IrLocal J = L("j", IrType.I32);
  private static readonly IrLocal W = L("w", IrType.I64);
  private static readonly IrLocal D = L("d", IrType.F64);
  private static readonly IrModuleConst Size = new("SIZE", IrType.I32, [4]);
  private static readonly IrGlobal Total = new("total", IrType.I32, I(3));

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrExpr Zeros(IrExpr length) => Op(IrCollectionOp.ListFromArray, Ints, new IrNewArray(Row, length));

  private static IrExpr Listed(int count) => Op(IrCollectionOp.ListOf, Ints, [.. Enumerable.Range(1, count).Select(value => I(value))]);

  private static IrDeclare Make(IrExpr length) => new(X, Zeros(length));

  /// <summary>What the JavaScript frontend gives for <c>list[index] = 9</c>.</summary>
  private static IrIf Write(IrLocal list, IrExpr index)
    => new(Bin(IrBinaryOp.Equal, index, Count(list)), Block(Do(IrCollectionOp.ListAdd, R(list), I(9))), Block(Do(IrCollectionOp.ListSet, R(list), index, I(9))));

  private static IrStmt Write() => Write(X, R(K));

  private static IrStmt If(IrExpr condition, params IrStmt[] body) => new IrIf(condition, Block(body), null);

  private static IrExpr Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrExpr Plus(IrExpr left, long right) => Bin(IrBinaryOp.Add, left, C(left.Type, right));

  private static IrExprStmt Call(string name, params IrExpr[] arguments) => new(new IrCall(name, IrType.Void, arguments));

  private static string Text(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  /// <summary>The C++ of <c>f</c>, whose list <c>x</c> is read at the end; behind it stand functions a statement may call.</summary>
  private static string Text(params IrStmt[] body) {
    var function = Function("f", IrType.I32, [N, K, J, W, D, Y, A], [.. body, new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, R(X), I(0)))]);
    var module = new IrModule("M", [
      function,
      Function("grows", IrType.Void, [Z], Do(IrCollectionOp.ListAdd, R(Z), I(1))),
      Function("clears", IrType.Void, [Z], Do(IrCollectionOp.ListClear, R(Z))),
      Function("counts", IrType.Void, [], new IrGlobalAssign(Total, I(1))),
      Function("nothing", IrType.Void, [])
    ]) { Constants = [Size], Globals = [Total] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = Text(module);
    var start = text.IndexOf("\nstd::int32_t f(", StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)];
  }

  private static void Plain(params IrStmt[] body) => Assert.That(Text(body), Does.Not.Contain("push_back(9)"));

  private static void Tested(params IrStmt[] body) => Assert.That(Text(body), Does.Contain("push_back(9)"));

  // ---- a known number of elements ----

  /// <summary>Test design of #4211, 2 and 7: an index at the last element, at the length, above it and below zero.</summary>
  [TestCase(3, false)]
  [TestCase(4, true)]
  [TestCase(5, true)]
  [TestCase(-1, false)]
  public void AConstantIndex_IsInsideBelowTheNumberOfElements(int index, bool tests)
    => Assert.That(Text(Make(I(4)), Write(X, I(index))).Contains("push_back(", StringComparison.Ordinal), Is.EqualTo(tests));

  /// <summary>Test design of #4211, 2: the largest number of a range.</summary>
  [TestCase(3, 0, false)]
  [TestCase(3, 1, true)]
  [TestCase(1, 2, false)]
  [TestCase(1, 3, true)]
  public void AnIndexOfARange_IsInsideWhereItsLargestIs(int mask, int added, bool tests)
    => Assert.That(Text(Make(I(4)), Write(X, Plus(Bin(IrBinaryOp.And, R(K), I(mask)), added))).Contains("push_back(", StringComparison.Ordinal), Is.EqualTo(tests));

  [Test]
  public void ACounterOfALoop_IsInsideUpToTheLength() {
    static IrStmt[] Loop(int end) => [Make(I(4)), new IrAssign(J, I(0)), new IrFor(Less(R(J), I(end)), Block(Write(X, R(J))), Block(new IrAssign(J, Plus(R(J), 1))))];
    Assert.Multiple(() => {
      Plain(Loop(4));
      Tested(Loop(5));
    });
  }

  /// <summary>Test design of #4211, 3: how a list is made.</summary>
  [Test]
  public void TheNumberOfElements_IsKnownByWhatTheListIsMadeOf() => Assert.Multiple(() => {
    Plain(new IrDeclare(X, Listed(3)), Write(X, I(2)));
    Tested(new IrDeclare(X, Listed(3)), Write(X, I(3)));
    Plain(Make(new IrConstRef(Size)), Write(X, I(3)));
    Tested(Make(new IrConstRef(Size)), Write(X, I(4)));
    Tested(Make(I(0)), Write(X, I(0)));
    Tested(Make(R(N)), Write(X, I(0)));
    Tested(new IrDeclare(X, Op(IrCollectionOp.ListNew, Ints)), Write(X, I(0)));
  });

  /// <summary>Test design of #4211, 4 and 5: what makes the list another one or shorter ends it, what makes it longer does not.</summary>
  [Test]
  public void AList_HoldsItsElementsUntilItMayGetShorter() {
    var handed = L("g", IrType.Function(IrType.Void));
    var write = Write(X, I(3));
    Assert.Multiple(() => {
      Plain(Make(I(4)), new IrExprStmt(new IrCall("nothing", IrType.Void, [])), write);
      Assert.That(Text(Make(I(4)), Do(IrCollectionOp.ListAdd, R(X), I(1)), write).Split("push_back(9)"), Has.Length.EqualTo(1));
      Plain(Make(I(4)), Call("grows", R(X)), write);
      Plain(Make(I(4)), new IrDeclare(Z, R(X)), Write(Z, I(3)));
      Tested(Make(I(4)), Do(IrCollectionOp.ListRemoveAt, R(X), I(0)), write);
      Tested(Make(I(4)), new IrDeclare(Z, R(X)), Do(IrCollectionOp.ListClear, R(Z)), write);
      Tested(Make(I(4)), Call("clears", R(X)), write);
      Tested(Make(I(4)), new IrAssign(X, Zeros(I(2))), write);
      Tested(Make(I(4)), new IrAssign(X, R(Y)), write);
      Tested(Make(I(4)), new IrDeclare(handed, new IrLambda(handed.Type, [X], [], [], Block(Do(IrCollectionOp.ListClear, R(X))))), new IrExprStmt(new IrInvoke(IrType.Void, R(handed), [])), write);
    });
  }

  /// <summary>Test design of #4211, 6: the paths that meet.</summary>
  [TestCase(1, false)]
  [TestCase(3, true)]
  public void TwoPaths_KnowTheSmallerNumber(int index, bool tests) {
    var text = Text(new IrDeclare(X, Op(IrCollectionOp.ListNew, Ints)), new IrIf(Less(R(N), I(0)), Block(new IrAssign(X, Zeros(I(4)))), Block(new IrAssign(X, Zeros(I(2))))), Write(X, I(index)));
    Assert.That(text.Contains("push_back(9)", StringComparison.Ordinal), Is.EqualTo(tests));
  }

  [Test]
  public void OnePathWithoutANumber_KnowsNone()
    => Tested(new IrDeclare(X, Listed(4)), If(Less(R(N), I(0)), new IrAssign(X, R(Y))), Write(X, I(1)));

  /// <summary>Test design of #4211, 1 and 2: a list of zeros in the frame, or on the heap where it may grow.</summary>
  [Test]
  public void AListOfZeros_IsAnArrayOfTheFrameWhereItNeverGrows() => Assert.Multiple(() => {
    Assert.That(Text(Make(I(4)), Write(X, I(3))), Does.Contain("  std::array<std::int32_t, 4> x{};\n").And.Contain("  x[3] = 9;"));
    Assert.That(Text(Make(new IrConstRef(Size)), Write(X, I(3))), Does.Contain("  std::array<std::int32_t, ply_c_size> x{};\n"));
    Assert.That(Text(Make(I(4)), Write(X, I(4))), Does.Contain("std::vector<std::int32_t> x(4);").And.Not.Contain("std::array<"));
    Assert.That(Text(Make(R(N))), Does.Contain("std::vector<std::int32_t> x = ").And.Not.Contain("std::array<"));
    Assert.That(Text(new IrDeclare(X, Zeros(I(4))), new IrAssign(X, Zeros(I(4)))), Does.Contain("std::array<std::int32_t, 4> x{};").And.Contain("x = std::array<std::int32_t, 4>{};"));
  });

  // ---- a number that is computed ----

  /// <summary>Test design of #4212, 2 and 3: the condition in front of the write.</summary>
  [Test]
  public void ACondition_TellsThatTheIndexIsBelowTheLength() {
    var (index, length) = (R(K), R(N));
    static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);
    var early = new IrReturn(I(0));
    Assert.Multiple(() => {
      Plain(Make(length), If(Less(index, length), Write()));
      Plain(Make(length), If(Bin(IrBinaryOp.Greater, length, index), Write()));
      Plain(Make(length), If(Not(Bin(IrBinaryOp.GreaterOrEqual, index, length)), Write()));
      Plain(Make(length), If(Bin(IrBinaryOp.LessOrEqual, length, index), early), Write());
      Plain(Make(length), If(Bin(IrBinaryOp.LogicalAnd, Less(index, length), Less(I(0), index)), Write()));
      Plain(Make(length), new IrWhile(Less(index, length), Block(Write(), new IrAssign(K, Plus(R(K), 1)))));
      Tested(Make(length), If(Bin(IrBinaryOp.LessOrEqual, index, length), Write()));
      Tested(Make(length), If(Less(index, Plus(length, 1)), Write()));
      Tested(Make(length), If(Less(length, index), Write()));
      Tested(Make(length), If(Bin(IrBinaryOp.NotEqual, index, length), Write()));
      Tested(Make(length), If(Bin(IrBinaryOp.LogicalOr, Less(index, length), Less(I(0), index)), Write()));
      Tested(Make(length), Write());
    });
  }

  /// <summary>Test design of #4212, 3: a comparison of floating-point numbers that fails may have met a NaN.</summary>
  [Test]
  public void AFailedComparisonOfFloats_TellsNothing() {
    static IrExpr Wide(IrExpr value) => new IrConvert(IrType.F64, value);
    var (index, length) = (Wide(R(K)), Wide(R(N)));
    Assert.Multiple(() => {
      Plain(Make(R(N)), If(Less(index, length), Write()));
      Tested(Make(R(N)), If(Bin(IrBinaryOp.GreaterOrEqual, R(D), length), new IrReturn(I(0))), Write());
    });
  }

  /// <summary>Test design of #4212, 4: what a length is computed from.</summary>
  [Test]
  public void ALength_IsAnythingThatHasANameWhileNothingChangesIt() {
    void Same(IrExpr length) => Plain(Make(length), If(Less(R(K), length), Write()));
    Assert.Multiple(() => {
      Same(Plus(R(N), 1));
      Same(Bin(IrBinaryOp.Multiply, R(N), new IrConstRef(Size)));
      Same(new IrUnary(IrUnaryOp.Negate, R(N)));
      Same(new IrGlobalRef(Total));
      Same(new IrArrayLength(R(A)));
      Same(Count(Y));
      Plain(Make(R(N)), new IrDeclare(L("m", IrType.I32), R(N)), If(Less(R(K), R(L("m", IrType.I32))), Write()));
      Tested(Make(new IrArrayLoad(R(A), I(0))), If(Less(R(K), new IrArrayLoad(R(A), I(0))), Write()));
      Tested(Make(R(N)), If(Less(R(K), R(J)), Write()));
      Tested(Make(Plus(R(N), 1)), If(Less(R(K), Plus(R(N), 2)), Write()));
      Tested(Make(Bin(IrBinaryOp.Multiply, R(N), I(2))), If(Less(R(K), Bin(IrBinaryOp.Add, R(N), I(2))), Write()));
    });
  }

  /// <summary>Test design of #4212, 6: a conversion that keeps every number counts for nothing, one that may change it does.</summary>
  [Test]
  public void AConversion_IsLeftOutWhereItKeepsTheNumber() {
    static IrExpr To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new IrConvert(type, value, contract);
    Assert.Multiple(() => {
      Plain(Make(R(N)), If(Less(To(IrType.I64, R(K)), To(IrType.I64, R(N))), Write()));
      Plain(Make(To(IrType.I32, R(W), IrConversion.Trap)), If(Less(To(IrType.I64, R(K)), R(W)), Write()));
      Tested(Make(To(IrType.I32, R(W))), If(Less(To(IrType.I64, R(K)), R(W)), Write()));
      Tested(Make(To(IrType.I32, R(D), IrConversion.Trap)), If(Less(To(IrType.F64, R(K)), R(D)), Write()));
    });
  }

  private static CppLengthTerm? Term(IrExpr value) => CppLengthTerm.Of(value, reference => reference.Local == J ? null : reference, new HashSet<string> { "hidden" });

  /// <summary>Test design of #4212, 4: the lists and arrays whose length is one, and what is no number with a name.</summary>
  [Test]
  public void ATerm_IsMadeOfWhatHasAName() {
    var box = new IrStructType("Box");
    var (row, list, hidden) = (new IrField("row", Row, false), new IrField("list", Ints, false), new IrField("hidden", Ints, false));
    box.Define([row, list, hidden]);
    var held = R(L("b", IrType.Struct(box)));
    IrExpr Counted(IrExpr of) => Op(IrCollectionOp.ListCount, IrType.I32, of);
    var (rows, lists) = (new IrGlobalRef(new("rows", Row, new IrNewArray(Row, I(1)))), new IrGlobalRef(new("lists", Ints, Listed(1))));
    Assert.Multiple(() => {
      Assert.That(Term(new IrArrayLength(new IrFieldLoad(held, row)))!.HasCount, Is.False);
      Assert.That(Term(new IrArrayLength(rows))!.HasCount, Is.False);
      Assert.That(Term(Counted(new IrFieldLoad(held, list)))!.HasCount, Is.True);
      Assert.That(Term(Counted(lists))!.HasCount, Is.True);
      Assert.That(Term(Counted(new IrFieldLoad(held, hidden))), Is.Null);
      Assert.That(Term(Counted(Listed(2))), Is.Null);
      Assert.That(Term(new IrArrayLength(new IrNewArray(Row, I(2)))), Is.Null);
      Assert.That(Term(Op(IrCollectionOp.ListGet, IrType.I32, R(Y), I(0))), Is.Null);
      Assert.That(Term(new IrFieldLoad(new IrStructDefault(IrType.Struct(box)), row)), Is.Null);
      Assert.That(Term(new IrUnary(IrUnaryOp.LogicalNot, B(true))), Is.Null);
      Assert.That(Term(new IrUnary(IrUnaryOp.Negate, R(J))), Is.Null);
      Assert.That(Term(new IrConvert(IrType.U8, R(J))), Is.Null);
      Assert.That(Term(Bin(IrBinaryOp.Add, R(J), I(1))), Is.Null);
      Assert.That(Term(Bin(IrBinaryOp.Add, R(N), R(J))), Is.Null);
      Assert.That(Term(Less(R(N), I(1))), Is.Null);
      Assert.That(Term(Enumerable.Range(0, 60).Aggregate((IrExpr)R(N), (sum, _) => Plus(sum, 1))), Is.Null, "too long to remember");
      Assert.That(Term(R(N))!.Equals(null), Is.False);
    });
  }

  /// <summary>Test design of #4212, 6: the types a number goes through.</summary>
  [Test]
  public void ATerm_LeavesOutTheConversionsThatKeepEveryNumber() {
    var kind = IrType.Enum(new IrEnumType("Kind", IrType.I32, [new("Low", 3)]));
    static IrExpr To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new IrConvert(type, value, contract);
    var (n, w) = (R(N), R(W));
    Assert.Multiple(() => {
      Assert.That(Term(To(IrType.I64, n)), Is.EqualTo(Term(n)));
      Assert.That(Term(To(IrType.F64, n)), Is.EqualTo(Term(n)));
      Assert.That(Term(To(IrType.U8, n, IrConversion.Trap)), Is.EqualTo(Term(n)));
      Assert.That(Term(To(IrType.F64, w)), Is.Not.EqualTo(Term(w)));
      Assert.That(Term(To(IrType.F32, n)), Is.Not.EqualTo(Term(n)));
      Assert.That(Term(To(IrType.U32, n)), Is.Not.EqualTo(Term(n)));
      Assert.That(Term(To(kind, n)), Is.Not.EqualTo(Term(n)));
      Assert.That(Term(To(IrType.I32, R(L("e", kind)))), Is.Not.EqualTo(Term(R(L("e", kind)))));
      Assert.That(Term(To(IrType.I32, R(D), IrConversion.Trap)), Is.Not.EqualTo(Term(R(D))));
    });
  }

  /// <summary>Test design of #4212, 5: what is written ends what is known by it.</summary>
  [Test]
  public void WhatChangesALengthOrAnIndex_EndsIt() {
    var global = new IrGlobalRef(Total);
    IrStmt[] Between(IrExpr length, IrStmt change) => [Make(length), change, If(Less(R(K), length), Write())];
    IrStmt[] Behind(IrExpr length, IrStmt change) => [Make(length), If(Less(R(K), length), change, Write())];
    Assert.Multiple(() => {
      Tested(Between(R(N), new IrAssign(N, Plus(R(N), 1))));
      Tested(Between(R(N), new IrExprStmt(new IrStep(R(N), true, true, false))));
      Tested(Between(R(N), new IrAssign(X, R(Y))));
      Tested(Between(global, new IrGlobalAssign(Total, I(9))));
      Tested(Between(global, new IrExprStmt(new IrStep(global, false, true, false))));
      Tested(Between(global, Call("counts")));
      Tested(Between(new IrArrayLength(R(A)), new IrAssign(A, new IrNewArray(Row, I(9)))));
      Tested(Between(Count(Y), Do(IrCollectionOp.ListAdd, R(Y), I(1))));
      Tested(Between(Count(Y), Do(IrCollectionOp.ListInsert, R(Y), I(0), I(1))));
      Tested(Between(Count(Y), Do(IrCollectionOp.ListClear, R(Y))));
      Tested(Between(Count(Y), Call("grows", R(Y))));
      Tested(Between(Count(Y), new IrAssign(Y, Listed(9))));
      Tested(Behind(R(N), new IrAssign(K, Plus(R(K), 1))));
      Plain(Between(Count(Y), Do(IrCollectionOp.ListSet, R(Y), I(0), I(1))));
      Plain(Between(global, Call("grows", R(Y))));
      Plain(Behind(R(N), new IrAssign(J, I(1))));
    });
  }

  /// <summary>Test design of #4212, 5: an append that is taken to never run, and one of them that does.</summary>
  [Test]
  public void AppendsBehindATest_NeverRunWhereNoneOfThemDoes() {
    IrStmt[] Loop(params IrStmt[] body) => [Make(Count(Y)), new IrWhile(Less(R(K), Count(Y)), Block([.. body, new IrAssign(K, Plus(R(K), 1))]))];
    Assert.Multiple(() => {
      Plain(Loop(Write()));
      Plain(Loop(Write(Y, R(K)), Write()));
      Assert.That(Text(Loop(Write(Y, R(J)), Write())).Split("push_back(9)"), Has.Length.EqualTo(3), "y may get longer, so x may be the shorter one");
      Assert.That(Text(Loop(Write(), Write(Y, R(J)))).Split("push_back(9)"), Has.Length.EqualTo(3), "in the pass before as well");
    });
  }

  /// <summary>Test design of #4212, 5: what a closure holds may change at any call.</summary>
  [Test]
  public void ALengthAClosureHolds_IsNotKnown() {
    var closure = L("g", IrType.Function(IrType.I32));
    var lambda = new IrLambda(closure.Type, [N], [], [], Block(new IrReturn(R(N))));
    Tested(new IrDeclare(closure, lambda), Make(R(N)), If(Less(R(K), R(N)), Write()));
  }

  /// <summary>The C++ of a write below a field of an object, behind a change; a store to the field where none is given.</summary>
  private static string FieldText(IrStmt? change, bool hides) {
    var size = new IrField("size", IrType.I32, false);
    var (above, type) = (new IrClassType("Above"), new IrClassType("Box"));
    above.Inherit(null, []);
    above.DefineMembers([], [], [], []);
    type.DefineMembers([], [], [], []);
    above.Define(hides ? [size] : [new("other", IrType.I32, false)]);
    type.Inherit(above, []);
    type.Define([size]);
    var box = L("b", IrType.Object(type));
    var length = new IrFieldLoad(R(box), size);
    var step = change ?? new IrFieldStore(R(box), size, Plus(length, 1));
    var function = Function("f", IrType.I32, [box, K, J], Make(length), step, If(Less(R(K), length), Write()), new IrReturn(I(0)));
    var module = new IrModule("M", [function]) { Types = [above, type] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Text(module);
  }

  /// <summary>Test design of #4212, 4, 5 and 7: a field of an object as length.</summary>
  [Test]
  public void AField_IsKnownUntilOneOfItsNameIsWrittenAndWhereNoneHidesIt() => Assert.Multiple(() => {
    Assert.That(FieldText(new IrAssign(J, I(1)), false), Does.Not.Contain("push_back(9)"));
    Assert.That(FieldText(new IrAssign(J, I(1)), true), Does.Contain("push_back(9)"));
    Assert.That(FieldText(null, false), Does.Contain("push_back(9)"));
  });

  /// <summary>Test design of #4211 and #4212, 1: the values of the interpreter, in three standards.</summary>
  [TestCase(CppStandard.Cpp17), TestCase(CppStandard.Cpp20), TestCase(CppStandard.Cpp23), Category("Slow")]
  public void TheProgram_GivesTheValuesOfTheInterpreter(CppStandard standard) {
    var fill = new IrFor(Less(R(J), R(N)), Block(Write(X, R(J))), Block(new IrAssign(J, Plus(R(J), 1))));
    var grown = Function("grown", IrType.I32, [N, K], new IrDeclare(X, Zeros(I(4))), Write(X, Bin(IrBinaryOp.And, R(K), I(7))), new IrReturn(Count(X)));
    var small = Function("small", IrType.I32, [N, K], new IrDeclare(X, Zeros(I(4))), Write(X, Bin(IrBinaryOp.And, R(K), I(3))), new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, R(X), I(2))));
    var filled = Function("filled", IrType.I32, [N, K], new IrDeclare(X, Zeros(R(N))), new IrDeclare(J, I(0)), fill, new IrReturn(Bin(IrBinaryOp.Add, Count(X), Op(IrCollectionOp.ListGet, IrType.I32, R(X), R(K)))));
    var module = new IrModule("Lengths", [grown, small, filled]);
    (string Name, int N, int K)[] calls = [("grown", 0, 3), ("grown", 0, 4), ("small", 0, 2), ("small", 0, 3), ("filled", 3, 0), ("filled", 5, 4)];
    var expected = string.Join(' ', calls.Select(call => Eval(module, call.Name, call.N, call.K)));
    var printed = string.Concat(calls.Select((call, index) => $"  std::cout << {(index == 0 ? "" : "' ' << ")}lengths::{call.Name}({call.N}, {call.K});\n"));
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    Assert.That(CompileAndRun(Legalize(module, profile), profile, $"#include \"lengths.hpp\"\n#include <iostream>\n\nint main() {{\n{printed}}}\n").Trim(), Is.EqualTo(expected));
  }

}
