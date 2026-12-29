using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The number of elements of a list a function of the module gives back, or that a loop appends to, tells which writes are no appends (#4218).</summary>
[TestFixture]
public sealed class CppListResultTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);
  private static readonly IrType Row = IrType.Array(IrType.I32);
  private static readonly IrLocal X = L("x", Ints);
  private static readonly IrLocal R0 = L("r", Ints);
  private static readonly IrLocal S = L("s", Ints);
  private static readonly IrLocal A = L("a", Row);
  private static readonly IrLocal N = L("n", IrType.I32);
  private static readonly IrLocal M = L("m", IrType.I32);
  private static readonly IrLocal K = L("k", IrType.I32);
  private static readonly IrLocal I0 = L("i", IrType.I32);
  private static readonly IrLocal J = L("j", IrType.I32);
  private static readonly IrLocal W = L("w", IrType.I64);
  private static readonly IrLocal D = L("d", IrType.F64);
  private static readonly IrLocal V = L("v", IrType.F64);
  private static readonly IrGlobal Total = new("total", IrType.I32, I(3));

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrStmt Add(IrLocal list, int value = 1) => Do(IrCollectionOp.ListAdd, R(list), I(value));

  private static IrExpr Listed(int count) => Op(IrCollectionOp.ListOf, Ints, [.. Enumerable.Range(1, count).Select(value => I(value))]);

  private static IrExpr Zeros(IrExpr length) => Op(IrCollectionOp.ListFromArray, Ints, new IrNewArray(Row, length));

  private static IrExpr Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrExpr Plus(IrExpr left, long right) => Bin(IrBinaryOp.Add, left, C(left.Type, right));

  private static IrStmt If(IrExpr condition, params IrStmt[] body) => new IrIf(condition, Block(body), null);

  private static IrExpr To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new IrConvert(type, value, contract);

  private static IrDeclare New(IrLocal list) => new(list, Op(IrCollectionOp.ListNew, Ints));

  /// <summary>A loop that counts <paramref name="counter"/> from zero while it is below <paramref name="end"/>.</summary>
  private static IrStmt[] Count(IrLocal counter, IrExpr end, params IrStmt[] body)
    => [new IrDeclare(counter, C(counter.Type, 0)), new IrFor(Less(R(counter), end), Block(body), Block(new IrAssign(counter, Plus(R(counter), 1))))];

  /// <summary>What the JavaScript frontend gives for <c>x[index] = 9</c>.</summary>
  private static IrIf Write(IrExpr index)
    => new(Bin(IrBinaryOp.Equal, index, Op(IrCollectionOp.ListCount, IrType.I32, R(X))), Block(Do(IrCollectionOp.ListAdd, R(X), I(9))), Block(Do(IrCollectionOp.ListSet, R(X), index, I(9))));

  private static IrFunction Making(IrLocal[] parameters, params IrStmt[] body) => Function("make", Ints, parameters, body);

  private static IrExpr Make(params IrExpr[] arguments) => new IrCall("make", Ints, arguments);

  /// <summary>Whether the write in <c>f</c> keeps the append.</summary>
  private static bool Appends(IReadOnlyList<IrFunction> others, params IrStmt[] body) {
    var function = Function("f", IrType.I32, [N, M, K, W, D, A], [.. body, new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, R(X), I(0)))]);
    var module = new IrModule("M", [function, .. others]) { Globals = [Total] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.Contains("push_back(9)", StringComparison.Ordinal);
  }

  /// <summary>Whether a write at <c>k</c> behind <c>k &lt; n</c> keeps the append in the list <c>make(n)</c> gives.</summary>
  private static bool AppendsBelow(params IrStmt[] body) => Appends([Making([N], body)], new IrDeclare(X, Make(R(N))), If(Less(R(K), R(N)), Write(R(K))));

  // ---- a function that makes a list ----

  /// <summary>Test design of #4218, 1 and 2: the number is the argument, the index the last element, the length, or above it.</summary>
  [TestCase(3, false)]
  [TestCase(4, true)]
  public void AConstantArgument_IsTheNumberOfElements(int index, bool appends) => Assert.Multiple(() => {
    IrStmt[][] bodies = [
      [new IrReturn(Zeros(R(N)))],
      [new IrDeclare(R0, Zeros(R(N))), new IrReturn(R(R0))],
      [New(R0), .. Count(I0, R(N), Add(R0)), new IrReturn(R(R0))]
    ];
    foreach (var body in bodies)
      Assert.That(Appends([Making([N], body)], new IrDeclare(X, Make(I(4))), Write(I(index))), Is.EqualTo(appends));
  });

  /// <summary>Test design of #4218, 3: a number that is computed, in terms of the caller.</summary>
  [Test]
  public void AComputedArgument_IsTheLengthACounterIsComparedWith() {
    var make = Making([N], [New(R0), .. Count(I0, R(N), Add(R0)), new IrReturn(R(R0))]);
    bool Below(IrExpr length, IrExpr bound, params IrStmt[] between) => Appends([make], [new IrDeclare(X, Make(length)), .. between, If(Less(R(K), bound), Write(R(K)))]);
    Assert.Multiple(() => {
      Assert.That(Below(R(M), R(M)), Is.False);
      Assert.That(Below(Plus(R(M), 2), Plus(R(M), 2)), Is.False);
      Assert.That(Below(new IrArrayLength(R(A)), new IrArrayLength(R(A))), Is.False);
      Assert.That(Below(new IrGlobalRef(Total), new IrGlobalRef(Total)), Is.False);
      Assert.That(Below(R(M), Plus(R(M), 1)), Is.True);
      Assert.That(Below(R(M), R(N)), Is.True, "the parameter of the other function has the name of a variable here");
      Assert.That(Below(R(M), R(M), new IrAssign(M, Plus(R(M), 1))), Is.True);
      Assert.That(Below(I(-3), R(M)), Is.True);
      Assert.That(Below(new IrStep(R(M), true, false, false), R(M)), Is.True, "what the call itself changes");
    });
  }

  /// <summary>Test design of #4218, 4: what the function does besides.</summary>
  [Test]
  public void AFunction_TellsOnlyWhatHoldsAtEveryReturn() {
    IrStmt[] filled = [New(R0), .. Count(I0, R(N), Add(R0))];
    var back = new IrReturn(R(R0));
    Assert.Multiple(() => {
      Assert.That(AppendsBelow([.. filled, back]), Is.False);
      Assert.That(AppendsBelow([If(Less(R(N), I(2)), new IrReturn(Zeros(R(N)))), .. filled, back]), Is.False);
      Assert.That(AppendsBelow([If(Less(R(N), I(2)), new IrReturn(Listed(2))), .. filled, back]), Is.True);
      Assert.That(AppendsBelow([.. filled, new IrAssign(N, I(1)), back]), Is.True, "the parameter is another number");
      Assert.That(AppendsBelow([.. filled, Do(IrCollectionOp.ListRemoveAt, R(R0), I(0)), back]), Is.True);
      Assert.That(AppendsBelow(new IrDeclare(M, Plus(R(N), 1)), new IrReturn(Zeros(R(M)))), Is.True);
      Assert.That(AppendsBelow(new IrDeclare(M, R(N)), new IrReturn(Zeros(R(M)))), Is.False, "a variable that stands for the parameter");
      Assert.That(AppendsBelow(new IrTry(Block(new IrReturn(Zeros(R(N)))), [], Block(new IrGlobalAssign(Total, I(1))))), Is.True);
      Assert.That(AppendsBelow(If(Less(R(N), I(0)), new IrReturn(Zeros(R(N)))), new IrReturn(Make(Plus(R(N), -1)))), Is.True, "a function that calls itself");
      Assert.That(AppendsBelow(new IrReturn(Op(IrCollectionOp.ListNew, Ints))), Is.True);
    });
  }

  /// <summary>Test design of #4218, 4: the functions whose length says nothing where they are called.</summary>
  [Test]
  public void ALengthTheCallerCannotName_KeepsTheAppend() {
    var any = Function("any", IrType.I32, [], new IrReturn(new IrGlobalRef(Total)));
    bool Below(params IrStmt[] body) => Appends([Making([N], body), any], new IrDeclare(X, Make(R(N))), If(Less(R(K), R(N)), Write(R(K))));
    Assert.Multiple(() => {
      Assert.That(Below(new IrDeclare(M, new IrCall("any", IrType.I32, [])), new IrReturn(Zeros(R(M)))), Is.True, "a variable of the function");
      Assert.That(Below(new IrAssign(N, Plus(R(N), -1)), new IrReturn(Zeros(R(N)))), Is.True, "the parameter was written before");
      Assert.That(Below(Throwing(Less(R(N), I(100))), new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("none")]))), Is.True, "no return at all");
    });
  }

  /// <summary>Test design of #4218, 4: several returns, a constant at each.</summary>
  [TestCase(1, false)]
  [TestCase(2, true)]
  public void SeveralReturns_TellTheSmallestNumber(int index, bool appends)
    => Assert.That(Appends([Making([N], If(Less(R(N), I(2)), new IrReturn(Listed(4))), new IrReturn(Listed(2)))], new IrDeclare(X, Make(R(N))), Write(I(index))), Is.EqualTo(appends));

  [Test]
  public void AReturnInAClosure_IsNoneOfTheFunction() {
    var closure = L("g", IrType.Function(Ints));
    var make = Making([], new IrDeclare(closure, new IrLambda(closure.Type, [], [], [], Block(new IrReturn(Listed(1))))), new IrReturn(Listed(4)));
    Assert.That(Appends([make], new IrDeclare(X, Make()), Write(I(3))), Is.False);
  }

  /// <summary>Test design of #4218, 3: an array that goes through a function that gives it back.</summary>
  [Test]
  public void AnArrayThatIsGivenBack_KeepsItsLength() {
    var (row, same) = (L("row", Row), Function("same", Row, [A], new IrReturn(R(A))));
    IrExpr Same(IrExpr array) => Op(IrCollectionOp.ListFromArray, Ints, new IrCall("same", Row, [array]));
    Assert.Multiple(() => {
      Assert.That(Appends([same], new IrDeclare(X, Same(new IrNewArray(Row, I(4)))), Write(I(3))), Is.False);
      Assert.That(Appends([same], new IrDeclare(X, Same(new IrNewArray(Row, R(N)))), If(Less(R(K), R(N)), Write(R(K)))), Is.False);
      Assert.That(Appends([same], new IrDeclare(X, Same(R(A))), If(Less(R(K), new IrArrayLength(R(A))), Write(R(K)))), Is.False);
      Assert.That(Appends([same], new IrDeclare(row, new IrNewArray(Row, I(4))), new IrDeclare(X, Same(R(row))), Write(I(3))), Is.False);
      Assert.That(Appends([same], new IrDeclare(row, new IrNewArray(Row, R(N))), new IrDeclare(X, Same(R(row))), If(Less(R(K), R(N)), Write(R(K)))), Is.False);
      Assert.That(Appends([same], new IrDeclare(X, Same(R(A))), Write(I(0))), Is.True);
      Assert.That(Appends([same], new IrDeclare(X, Same(new IrConditional(Less(R(K), I(1)), R(A), new IrNewArray(Row, I(4))))), Write(I(0))), Is.True);
    });
  }

  // ---- appends ----

  /// <summary>Test design of #4218, 2: appends one by one, and in a loop to a constant.</summary>
  [TestCase(3, false)]
  [TestCase(4, true)]
  public void Appends_CountOneByOne(int index, bool appends) => Assert.Multiple(() => {
    Assert.That(Appends([], New(X), Add(X), Add(X), Add(X), Do(IrCollectionOp.ListInsert, R(X), I(0), I(1)), Write(I(index))), Is.EqualTo(appends));
    Assert.That(Appends([], [New(X), .. Count(I0, I(2), Add(X), Add(X)), Write(I(index))]), Is.EqualTo(appends));
    Assert.That(Appends([], [New(X), Add(X), .. Count(I0, I(3), Add(X)), Write(I(index))]), Is.EqualTo(appends));
  });

  /// <summary>Test design of #4218, 5: the loops that may end sooner or append to another list.</summary>
  [Test]
  public void ALoop_CountsWhereEveryPassAppends() {
    bool Behind(params IrStmt[] loop) => Appends([], [New(X), .. loop, If(Less(R(K), R(N)), Write(R(K)))]);
    IrStmt[] Loop(IrExpr first, IrExpr condition, IrExpr next, params IrStmt[] body) => [new IrDeclare(I0, first), new IrFor(condition, Block(body), Block(new IrAssign(I0, next)))];
    var (below, step) = (Less(R(I0), R(N)), Plus(R(I0), 1));
    Assert.Multiple(() => {
      Assert.That(Behind(Loop(I(0), below, step, Add(X))), Is.False);
      Assert.That(Behind(Loop(I(0), below, step, new IrDeclare(J, I(1)), Add(X), If(Less(R(J), I(1)), Add(X)))), Is.False);
      Assert.That(Behind(new IrDeclare(I0, I(0)), new IrWhile(below, Block(Add(X), new IrAssign(I0, step)))), Is.False);
      Assert.That(Behind(new IrDeclare(V, F64(0)), new IrFor(Less(R(V), To(IrType.F64, R(N))), Block(Add(X)), Block(new IrAssign(V, Bin(IrBinaryOp.Add, R(V), F64(1)))))), Is.False);
      Assert.That(Behind(Loop(I(1), below, step, Add(X))), Is.True, "from one");
      Assert.That(Behind(Loop(I(0), below, Plus(R(I0), 2), Add(X))), Is.True, "every second one");
      Assert.That(Behind(Loop(I(0), Bin(IrBinaryOp.LessOrEqual, R(I0), R(M)), step, Add(X))), Is.True);
      Assert.That(Behind(Loop(I(0), Less(R(M), R(N)), step, Add(X))), Is.True, "another variable is compared");
      Assert.That(Behind(Loop(I(0), below, step, If(Less(R(I0), I(1)), Add(X)))), Is.True, "not in every pass");
      Assert.That(Behind(Loop(I(0), below, step, If(Less(I(1), R(I0)), new IrBreak()), Add(X))), Is.True);
      Assert.That(Behind(Loop(I(0), below, step, If(Less(I(1), R(I0)), new IrContinue()), Add(X))), Is.True);
      Assert.That(Behind(Loop(I(0), below, step, Add(X), new IrAssign(I0, step))), Is.True, "the counter is written");
      Assert.That(Behind(Loop(I(0), below, step, Add(X), new IrAssign(N, Plus(R(N), 1)))), Is.True, "the end is written");
      Assert.That(Behind(Loop(I(0), below, step, Add(X), Do(IrCollectionOp.ListRemoveAt, R(X), I(0)))), Is.True);
      Assert.That(Behind(Loop(I(0), below, step, Add(X), new IrAssign(X, Listed(1)))), Is.True);
      Assert.That(Behind(Loop(I(0), below, step, New(S), Add(S))), Is.True, "another list");
      Assert.That(Behind(Loop(I(0), Less(R(I0), new IrStep(R(N), true, false, false)), step, Add(X))), Is.True, "an end that changes itself");
    });
  }

  [TestCase(0)]
  [TestCase(-1)]
  public void ALoopWithoutAPass_AppendsNothing(int end) => Assert.Multiple(() => {
    Assert.That(Appends([], [New(X), Add(X), .. Count(I0, I(end), Add(X)), Write(I(0))]), Is.False);
    Assert.That(Appends([], [New(X), Add(X), .. Count(I0, I(end), Add(X)), Write(I(1))]), Is.True);
  });

  [Test]
  public void AVeryGreatEnd_IsNoNumberOfElements()
    => Assert.That(Appends([], [New(X), Add(X), .. Count(I0, I(int.MaxValue), Add(X)), Write(I(1))]), Is.True);

  // ---- numbers that are tested, and their conversions ----

  private static IrFunction Whole(IrType type, params IrStmt[] body) => Function("whole", type, [type == IrType.F64 ? V : N], body);

  private static IrStmt Throwing(IrExpr condition) => If(condition, new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("no whole number")])));

  /// <summary>Test design of #4218, 6: a floating-point length needs the test that it is a whole number.</summary>
  [Test]
  public void ATestedNumber_IsTheNumber() {
    var tested = Bin(IrBinaryOp.NotEqual, Truncated(R(V)), R(V));
    IrExpr Truncated(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [value]);
    IrExpr Floor(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [value]);
    IrExpr Length(IrExpr value) => To(IrType.U32, new IrCall("whole", IrType.F64, [value]), IrConversion.Trap);
    bool Below(IrFunction whole) => Appends([whole], new IrDeclare(X, Zeros(Length(R(D)))), If(Less(To(IrType.F64, R(K)), R(D)), Write(R(K))));
    Assert.Multiple(() => {
      Assert.That(Below(Whole(IrType.F64, Throwing(tested), new IrReturn(R(V)))), Is.False);
      Assert.That(Below(Whole(IrType.F64, new IrReturn(R(V)))), Is.True, "2.5 gives two elements and three passes");
      Assert.That(Below(Whole(IrType.F64, Throwing(tested), new IrReturn(Bin(IrBinaryOp.Add, R(V), F64(1))))), Is.True);
      Assert.That(Below(Whole(IrType.F64, Throwing(tested), new IrAssign(V, F64(1)), new IrReturn(R(V)))), Is.True);
      Assert.That(Below(Whole(IrType.F64, Throwing(tested), If(Less(R(V), F64(1)), new IrReturn(F64(7))), new IrReturn(R(V)))), Is.True);
      foreach (var other in new[] {
        Less(R(V), F64(0)), Bin(IrBinaryOp.NotEqual, R(V), F64(3)), Bin(IrBinaryOp.NotEqual, Floor(R(V)), R(V)), Bin(IrBinaryOp.Equal, Truncated(R(V)), R(V)),
        Bin(IrBinaryOp.NotEqual, Truncated(F64(3)), R(V)), Bin(IrBinaryOp.NotEqual, Truncated(R(V)), F64(3)), new IrConst(IrType.Bool, 0)
      })
        Assert.That(Below(Whole(IrType.F64, Throwing(other), new IrReturn(R(V)))), Is.True, "a test, but not for a whole number");
      Assert.That(Below(Whole(IrType.F64, Throwing(Less(R(V), F64(0))), Throwing(tested), new IrReturn(R(V)))), Is.False);
      Assert.That(Below(Whole(IrType.F64, Throwing(tested), new IrDeclare(D, F64(4)), new IrReturn(R(D)))), Is.True, "a variable of the function");
      Assert.That(Below(Whole(IrType.F64, new IrIf(tested, Block(new IrReturn(F64(1))), Block(new IrReturn(R(V)))))), Is.True, "the last statement is no return");
      Assert.That(Appends([Whole(IrType.F64, Throwing(tested), new IrReturn(R(V)))], new IrDeclare(X, Zeros(Length(R(D)))),
        If(Less(To(IrType.F64, R(W)), R(D)), Write(To(IrType.I32, R(W), IrConversion.Trap)))), Is.False, "a counter of 64 bits that was found to fit");
      Assert.That(Appends([Whole(IrType.I32, new IrReturn(I(4)))], new IrDeclare(X, Zeros(To(IrType.U32, new IrCall("whole", IrType.I32, [R(K)])))), Write(I(3))), Is.False);
    });
  }

  /// <summary>Test design of #4218, 6: the conversions a length goes through.</summary>
  [Test]
  public void AConversion_IsLeftOutWhereNoNumberGetsSmaller() {
    bool Below(IrExpr length) => Appends([], new IrDeclare(X, Zeros(length)), If(Less(R(K), R(N)), Write(R(K))));
    Assert.Multiple(() => {
      Assert.That(Below(To(IrType.U32, R(N))), Is.False);
      Assert.That(Below(To(IrType.I32, To(IrType.U32, R(N), IrConversion.Trap))), Is.False);
      Assert.That(Below(To(IrType.I32, To(IrType.U32, R(W), IrConversion.Trap))), Is.True, "2^31 is a number below zero");
      Assert.That(Below(To(IrType.U32, To(IrType.U8, R(N)))), Is.True);
    });
  }

  private static CppLengthTerm? Term(IrExpr value) => CppLengthTerm.Of(value, reference => reference, new HashSet<string>());

  [Test]
  public void AWholeConstantOfDouble_IsItsNumber() => Assert.Multiple(() => {
    Assert.That(Term(F64(8)), Is.EqualTo(Term(I(8))));
    Assert.That(Term(F64(8.5)), Is.Null);
    Assert.That(Term(F64(1e300)), Is.Null);
    Assert.That(Term(F64(double.NaN)), Is.Null);
    Assert.That(Term(new IrCall("any", IrType.I32, [])), Is.Null);
  });

  /// <summary>Test design of #4218, 1, 3, 4 and 5: functions node ran.</summary>
  private const string Program = """
    using System.Collections.Generic;
    public static class Made {
      private static List<int> Create(int length, int value) { var r = new List<int>(); for (var i = 0; i < length; ++i) r.Add(value); return r; }
      private static List<int> Pick(int k) { if (k > 3) return new List<int> { 1, 2, 3, 4, 5 }; return new List<int> { 9, 8, 7 }; }
      private static List<int> Cut(int n) { var r = Create(n, 3); r.RemoveAt(r.Count - 1); return r; }
      private static void Put(List<int> x, int i, int v) { if (i == x.Count) x.Add(v); else x[i] = v; }
      public static int Constant(int n) { var x = Create(8, 1); for (var i = 0; i < 8; ++i) if (i == x.Count) x.Add(i); else x[i] = i * n; return x.Count * 1000 + x[7]; }
      public static int Computed(int n) { var x = Create(n + 2, 1); for (var i = 0; i < n + 2; ++i) if (i == x.Count) x.Add(i); else x[i] = i; return x.Count * 1000 + x[n + 1]; }
      public static int Longer(int n) { var x = Create(n, 1); for (var i = 0; i < n + 2; ++i) if (i == x.Count) x.Add(i); else x[i] = i; return x.Count * 1000 + x[n + 1]; }
      public static int Shorter(int n) { var x = Cut(n + 1); for (var i = 0; i < n + 1; ++i) if (i == x.Count) x.Add(i); else x[i] = i; return x.Count * 1000 + x[n]; }
      public static int Several(int n) { var x = Pick(n); if (2 == x.Count) x.Add(6); else x[2] = 6; if (3 == x.Count) x.Add(4); else x[3] = 4; Put(x, 1, n); return x.Count * 1000 + x[2] * 10 + x[3] + x[1]; }
    }
    """;

  private const string DotNet = """
    Constant: 8000 8007 8014 8021 8035
    Computed: 2001 3002 4003 5004 7006
    Longer: 2001 3002 4003 5004 7006
    Shorter: 1000 2001 3002 4003 6005
    Several: 4064 4065 4066 4067 5069
    """;

  [Test, Category("Slow")]
  public void ListsOfFunctions_GiveTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "made", DotNet, [0, 1, 2, 3, 5], standard);

}
