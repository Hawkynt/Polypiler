using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Operands in front of a call or of statements (#3414): read where they stand unless what comes behind them writes what
/// they read, or may panic, write or never end where they may panic themselves. The packages are built and run in
/// <c>tests/features/lang/go/be-go-list-stores.feature</c>.
/// </summary>
[TestFixture]
public sealed class EvaluationOrderTests {

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static readonly IrType Lists = IrType.List(IrType.I32);

  private static readonly IrLocal A = L("a", Ints);

  private static readonly IrLocal S = L("s", Lists);

  private static readonly IrLocal K = L("k", IrType.I32);

  private static readonly IrLocal X = L("x", IrType.I32);

  private static readonly IrGlobal G = new("held", IrType.I32, I(5));

  private static readonly IrGlobal H = new("other", IrType.I32, I(5));

  private static readonly IrGlobal B = new("buffer", Ints, new IrIntrinsic(IrIntrinsicOp.ArrayOf, Ints, [I(1), I(2)]));

  private static readonly IrLocal P = L("p", IrType.I32);

  private static IrFunction Own(string name, IrLocal[] parameters, params IrStmt[] body) => Function(name, IrType.I32, parameters, body) with { IsPublic = false };

  private static readonly IrFunction[] Callees = [
    Own("same", [P], new IrReturn(Bin(IrBinaryOp.Xor, R(P), I(3)))),
    Own("next", [P], new IrGlobalAssign(G, R(P)), new IrReturn(R(P))),
    Own("write", [P], new IrGlobalAssign(H, R(P)), new IrReturn(R(P))),
    Own("fill", [P], new IrStore(new IrGlobalRef(B), I(0), R(P)), new IrReturn(R(P))),
    Own("spin", [P], new IrWhile(Bin(IrBinaryOp.NotEqual, R(P), I(0)), Block()), new IrReturn(R(P))),
    Own("three", [P, X, K], new IrReturn(Bin(IrBinaryOp.Xor, R(P), Bin(IrBinaryOp.Multiply, R(X), R(K))))),
    Own("first", [A], new IrReturn(new IrArrayLoad(R(A), I(0))))
  ];

  private static IrExpr Call(string name, IrExpr argument) => new IrCall(name, IrType.I32, [argument]);

  private static IrExpr Held => new IrGlobalRef(G);

  private static IrExpr Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrExpr At(IrExpr index) => new IrArrayLoad(R(A), index);

  private static IrExpr Get(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(S), index]);

  private static IrExpr Choice(IrExpr whenTrue, IrExpr whenFalse) => new IrConditional(Bin(IrBinaryOp.Greater, R(X), I(0)), whenTrue, whenFalse);

  private static string BodyOf(IrModule module) {
    var text = Emit(module);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Value(IrExpr value) => BodyOf(new IrModule("M", [Function("f", IrType.I32, [A, S, K, X], new IrReturn(value)), .. Callees]) { Globals = [G, H, B] });

  /// <summary>The operands are written in one expression.</summary>
  private static void Stands(IrExpr value, string text) => Assert.That(Value(value), Is.EqualTo("return " + text));

  /// <summary>The first operand is taken into a temporary.</summary>
  private static void Waits(IrExpr value, string first) => Assert.That(Value(value), Does.StartWith("t := " + first + "\n").Or.StartWith("t2 := " + first + "\n"));

  [Test]
  public void ACallThatWritesNothingOfIt_LeavesARead() => Assert.Multiple(() => {
    Stands(Add(Held, Call("same", R(X))), "held + same(x)");
    Stands(Add(Held, Call("write", R(X))), "held + write(x)");
    Stands(Add(At(I(1)), Call("same", R(X))), "a[1] + same(x)");
    Stands(Add(Get(I(1)), Call("same", R(X))), "(*s)[1] + same(x)");
    // An element of the array is written, not its length.
    Stands(Add(new IrArrayLength(new IrGlobalRef(B)), Call("fill", R(X))), "int32(len(buffer)) + fill(x)");
  });

  [Test]
  public void ACallThatWritesIt_WaitsForTheRead() => Assert.Multiple(() => {
    Waits(Add(Held, Call("next", R(X))), "held");
    // Any array may be the one of the global.
    Waits(Add(At(I(1)), Call("fill", R(X))), "a[1]");
    Waits(Add(Get(I(1)), Call("next", R(X))), "(*s)[1]");
  });

  [Test]
  public void AReadThatMayPanic_IsInFrontOfWhatWritesPanicsOrNeverEnds() => Assert.Multiple(() => {
    Waits(Add(At(I(1)), Call("write", R(X))), "a[1]");
    Waits(Add(At(I(1)), Call("spin", R(X))), "a[1]");
    Waits(Add(At(I(1)), Bin(IrBinaryOp.Divide, I(7), R(X))), "a[1]");
    Waits(Add(Get(I(1)), Call("same", Get(I(2)))), "(*s)[1]");
    Waits(Add(At(Bin(IrBinaryOp.Divide, I(7), R(K))), Call("same", At(I(2)))), "a[plyDivInt32(7, k)]");
    // What cannot panic is read behind either.
    Stands(Add(Held, Call("spin", R(X))), "held + spin(x)");
    Stands(Add(Held, Bin(IrBinaryOp.Divide, I(7), R(X))), "held + plyDivInt32(7, x)");
  });

  [Test]
  public void OfTwoIndexesOutside_NoneIsTheFirst() => Assert.Multiple(() => {
    Stands(Add(At(I(2)), Call("same", At(I(1)))), "a[2] + same(a[1])");
    // A function that loads an element may panic for anything.
    Waits(Add(At(I(2)), Call("first", R(A))), "a[2]");
  });

  [Test]
  public void ACallInFrontOfACall_IsInOrder() => Assert.Multiple(() => {
    Stands(Add(Call("same", At(I(1))), Call("fill", R(X))), "same(a[1]) + fill(x)");
    Stands(Add(Call("next", Held), Call("next", R(X))), "next(held) + next(x)");
    Waits(Add(Add(Call("same", At(I(1))), Held), Call("next", R(X))), "same(a[1]) + held");
  });

  /// <summary>What waits for the last call in a temporary is computed behind the first one all the same.</summary>
  [Test]
  public void ACallInFrontOfAReadThatWaits_WaitsToo() => Assert.Multiple(() => {
    Assert.That(Value(new IrCall("three", IrType.I32, [Call("next", R(X)), Held, Call("next", R(K))])), Is.EqualTo("t2 := next(x)\nt := held\nreturn three(t2, t, next(k))").Or.EqualTo("t := next(x)\nt2 := held\nreturn three(t, t2, next(k))"));
    Assert.That(Value(new IrCall("three", IrType.I32, [Call("next", R(X)), At(R(K)), Call("next", R(K))])), Does.StartWith("t := next(x)\n"));
    Assert.That(Value(new IrCall("three", IrType.I32, [Call("same", R(X)), Held, Call("next", R(K))])), Is.EqualTo("t := held\nreturn three(same(x), t, next(k))"));
    Assert.That(Value(new IrCall("three", IrType.I32, [R(X), Held, Call("next", R(K))])), Is.EqualTo("t := held\nreturn three(x, t, next(k))"));
    Assert.That(Value(new IrCall("three", IrType.I32, [Call("next", R(X)), Call("next", R(K)), Held])), Is.EqualTo("return three(next(x), next(k), held)"));
  });

  [Test]
  public void AStringACallGives_IsReadBehindIt() {
    // Only a call that gives no text ends with the call itself.
    var word = L("w", IrType.String);
    var words = new IrGlobal("word", IrType.String, new IrStrConst("a"));
    var give = Function("give", IrType.String, [word], new IrGlobalAssign(words, R(word)), new IrReturn(new IrGlobalRef(words))) with { IsPublic = false };
    IrExpr Give(IrExpr argument) => new IrCall("give", IrType.String, [argument]);
    var both = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Give(new IrGlobalRef(words)), Give(R(word))]);
    Assert.That(BodyOf(new IrModule("M", [Function("f", IrType.String, [word], new IrReturn(both)), give]) { Globals = [words] }), Is.EqualTo("return give(word) + give(w)"));
  }

  [Test]
  public void StatementsBehindAnOperand_PassItWhereNeitherTells() => Assert.Multiple(() => {
    const string pure = "var t int32 = 2\nif x > 0 {\n\tt = 1\n}\nreturn ";
    Assert.That(Value(Add(Held, Choice(I(1), I(2)))), Is.EqualTo(pure + "held + t"));
    Assert.That(Value(Add(At(I(1)), Choice(I(1), I(2)))), Is.EqualTo(pure + "a[1] + t"));
    Assert.That(Value(Add(Call("next", R(X)), Choice(I(1), I(2)))), Is.EqualTo(pure + "next(x) + t"));
    Assert.That(Value(Add(At(I(1)), Choice(At(I(2)), I(2)))), Does.EndWith("return a[1] + t"));
    Waits(Add(Held, Choice(Call("next", I(1)), I(2))), "held");
    Waits(Add(At(I(1)), Choice(Bin(IrBinaryOp.Divide, I(7), R(X)), I(2))), "a[1]");
    // A call that writes must neither lose what it writes to a panic nor write what the statements read.
    Waits(Add(Call("next", R(X)), Choice(At(I(1)), I(2))), "next(x)");
    Waits(Add(Call("next", R(X)), Choice(Held, I(2))), "next(x)");
    Waits(Add(Call("spin", R(X)), Choice(At(I(1)), I(2))), "spin(x)");
  });

  [Test]
  public void AListThatIsMade_ReadsNothing() {
    var made = new IrCollection(IrCollectionOp.ListOf, Lists, [R(X)]);
    var take = Function("take", IrType.I32, [S, P], new IrGlobalAssign(G, R(P)), new IrReturn(R(P))) with { IsPublic = false };
    Assert.That(BodyOf(new IrModule("M", [Function("f", IrType.I32, [X], new IrReturn(new IrCall("take", IrType.I32, [made, Call("next", R(X))]))), take, .. Callees]) { Globals = [G, H, B] }),
      Is.EqualTo("return take([]int32{x}, next(x))"));
  }

  private const string Class = """
    public class Box {
      public int[] H = new int[4];
      public int N;
      public int Bump(int by) { this.N += by; return by; }
      public int Peek(int by) => this.N ^ by;
      BODY
    }
    public static class S {
      public static int Mix(int a, int b) => a ^ b;
      public static int Count(int a) => 7 / a;
      static int Step(ref int i) { i += 1; return i; }
      OTHER
    }
    """;

  /// <summary>The body of a method <c>Run</c> of the class, or of the function of that name beside it.</summary>
  private static string Method(string body, string other = "") {
    var text = Emit(PrototypeFixture.Import("Box.cs", Class.Replace("BODY", body, StringComparison.Ordinal).Replace("OTHER", other, StringComparison.Ordinal)));
    var start = text.IndexOf('\n', text.IndexOf(" Run(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  [Test]
  public void AFieldOfTheObjectItself_IsThere() => Assert.Multiple(() => {
    Assert.That(Method("public void Run(int x) { this.H[1] = S.Mix(this.H[1], x); }"), Is.EqualTo("b.H[1] = Mix(b.H[1], x)"));
    Assert.That(Method("public int Run(int x) => this.N + S.Count(x);"), Is.EqualTo("return b.N + Count(x)"));
    Assert.That(Method("public int Run(int x) => this.N + this.Peek(x);"), Is.EqualTo("return b.N + b.Peek(x)"));
    Assert.That(Method("public int Run(int x) => this.N + this.Bump(x);"), Is.EqualTo("t := b.N\nreturn t + b.Bump(x)"));
  });

  [Test]
  public void AnotherObject_MayBeMissing() => Assert.Multiple(() => {
    Assert.That(Method("", "public static int Run(Box o, int x) => o.N + Mix(x, 1);"), Is.EqualTo("return o.N + Mix(x, 1)"));
    Assert.That(Method("", "public static int Run(Box o, int x) => o.N + Count(x);"), Is.EqualTo("t := o.N\nreturn t + Count(x)"));
    Assert.That(Method("", "public static int Run(Box o, int[] a, int x) => a[0] + o.Peek(x);"), Does.StartWith("t := a[0]\n"));
    Assert.That(Method("", "public static int Run(int x) { var o = new Box(); return o.N + Count(x); }"), Does.EndWith("return o.N + Count(x)"));
  });

  [Test]
  public void AMethodAndAConstructorInFrontOfACall_AreInOrder() => Assert.Multiple(() => {
    Assert.That(Method("public int Run(int x) => this.Bump(this.N) + this.Bump(x);"), Is.EqualTo("return b.Bump(b.N) + b.Bump(x)"));
    const string made = "public class Pair { public int V; public Pair(int v) { this.V = v; } public virtual int Twice() => this.V * 2; } public static class T { public static int Of(Pair p, int by) => p.V + by; }";
    var text = Emit(PrototypeFixture.Import("Box.cs", made + Class.Replace("BODY", "public int Run(int x) => T.Of(new Pair(this.N), this.Bump(x));", StringComparison.Ordinal).Replace("OTHER", "", StringComparison.Ordinal)));
    Assert.That(text, Does.Contain("\treturn Of(NewPair(b.N), b.Bump(x))\n"));
  });

  [Test]
  public void StatementsAClosureAndAThrow_AreTheWorstTheyMayBe() => Assert.Multiple(() => {
    Waits(Add(Held, new IrBlockValue(Block(new IrGlobalAssign(H, I(1))), R(X))), "held");
    var closure = new IrLambda(IrType.Function(IrType.I32, IrType.I32), [], [P], [], Block(new IrReturn(R(P))));
    Waits(Add(Held, new IrInvoke(IrType.I32, closure, [R(X)])), "held");
    var no = new IrThrowExpression(IrType.I32, new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("no")]));
    Waits(Add(At(I(1)), Choice(R(X), no)), "a[1]");
    Assert.That(Value(Add(Held, Choice(R(X), no))), Does.EndWith("return held + t"));
  });

  [Test]
  public void AVariablePassedByReference_IsReadInFront()
    => Assert.That(Method("", "public static int Run(int[] a, int x) => (x + a[0]) * Step(ref x);"), Does.StartWith("t := x + a[0]\n"));

}
