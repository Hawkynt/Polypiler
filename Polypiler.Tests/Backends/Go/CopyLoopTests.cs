using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A loop that appends consecutive elements of an array or a list, also behind a place (#4492), is one append of the range, and a loop that
/// fills a new array with the elements of the source it has the length of is one <c>copy</c> (#3378); any other loop stays.
/// </summary>
[TestFixture]
public sealed class CopyLoopTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly IrType Buffer = IrType.List(IrType.U8);

  private static readonly IrLocal D = L("d", Bytes);

  private static readonly IrLocal E = L("e", Bytes);

  private static readonly IrLocal S = L("s", Buffer);

  private static readonly IrLocal Shared = L("o", Buffer);

  private static readonly IrLocal A = L("a", IrType.I32);

  private static readonly IrLocal B = L("b", IrType.I32);

  private static readonly IrLocal List = L("l", Buffer);

  private static readonly IrLocal I = L("i", IrType.I32);

  private static readonly IrLocal T = L("r", Bytes);

  private static readonly IrLocal Element = L("x", IrType.U8);

  private static readonly IrStmt Made = new IrDeclare(List, new IrCollection(IrCollectionOp.ListNew, Buffer, []));

  private static IrStmt Add(IrLocal list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), value]));

  private static IrExpr Get(IrLocal list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, IrType.U8, [R(list), index]);

  private static IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);

  private static IrExpr Length(IrLocal array) => new IrArrayLength(R(array));

  private static IrExpr At(IrLocal array) => new IrArrayLoad(R(array), R(I));

  private static IrStmt Next(int by = 1) => new IrAssign(I, Bin(IrBinaryOp.Add, R(I), GoIr.I(by)));

  private static IrFor Passes(IrExpr limit, IrBinaryOp op, IrStmt step, params IrStmt[] body) => new(Bin(op, R(I), limit), Block(body), Block(step));

  /// <summary>The declaration of the counter and the loop.</summary>
  private static IrStmt[] Loop(IrExpr first, IrExpr limit, params IrStmt[] body) => [new IrDeclare(I, first), Passes(limit, IrBinaryOp.Less, Next(), body)];

  private static IrStmt Part => Add(List, At(D));

  /// <summary>The Go of the statements of a function of the arrays, lists and numbers above.</summary>
  private static string Text(params IrStmt[] body) {
    var text = Emit(new("M", [Function("f", IrType.Void, [D, E, S, Shared, A, B], body)]));
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string After(params IrStmt[] loop) {
    var text = Text([Made, .. loop]);
    return text[(text.IndexOf('\n', StringComparison.Ordinal) + 1)..];
  }

  private static void Stays(string text, string? why = null) => Assert.That(text, Does.Contain("for ").And.Not.Contain("...").And.Not.Contain("copy("), why);

  private static string CSharp(string body) => Emit(PrototypeFixture.Import("S.cs", "public static class S { static byte[] Make(int n) { if (n == 0) return null; return new byte[n]; } " + body + " }"));

  [Test]
  public void ARangeOfAnArrayOrAList_IsOneAppend() => Assert.Multiple(() => {
    Assert.That(After(Loop(R(A), R(B), Part)), Is.EqualTo("if a < b {\n\tl = append(l, d[a:b:len(d)]...)\n}"));
    Assert.That(After(Loop(R(A), R(B), Add(List, Get(S, R(I))))), Is.EqualTo("if a < b {\n\tl = append(l, (*s)[a:b:len(*s)]...)\n}"));
    Assert.That(After(Loop(GoIr.I(0), R(B), Part)), Is.EqualTo("if b > 0 {\n\tl = append(l, d[:b:len(d)]...)\n}"));
    Assert.That(After(Loop(GoIr.I(2), Length(E), Part)), Is.EqualTo("if len(e) > 2 {\n\tl = append(l, d[2:len(e):len(d)]...)\n}"));
    Assert.That(After(Loop(R(A), Length(D), Part)), Is.EqualTo("if a < int32(len(d)) {\n\tl = append(l, d[a:]...)\n}"));
    Assert.That(After(Loop(R(A), R(B), new IrDeclare(Element, At(D)), Add(List, R(Element)))), Does.Contain("d[a:b:len(d)]..."));
  });

  [Test]
  public void ALimitThatIsTheLength_CannotPanic() => Assert.Multiple(() => {
    Assert.That(Text(Loop(GoIr.I(1), Length(D), Add(Shared, At(D)))), Is.EqualTo("if len(d) > 1 {\n\t*o = append(*o, d[1:]...)\n}"));
    Assert.That(Text(Loop(GoIr.I(1), Count(S), Add(Shared, Get(S, R(I))))), Is.EqualTo("if len(*s) > 1 {\n\t*o = append(*o, (*s)[1:]...)\n}"));
    Stays(Text(Loop(R(A), Length(D), Add(Shared, At(D)))), "the start may be negative");
  });

  [Test]
  public void ConstantBounds_AreComparedHere() => Assert.Multiple(() => {
    Assert.That(After(Loop(GoIr.I(0), GoIr.I(4), Part)), Is.EqualTo("l = append(l, d[:4:len(d)]...)"));
    Assert.That(After(Loop(GoIr.I(3), GoIr.I(4), Part)), Is.EqualTo("l = append(l, d[3:4:len(d)]...)"));
    Stays(After(Loop(GoIr.I(4), GoIr.I(4), Part)));
    Stays(After(Loop(GoIr.I(-1), GoIr.I(4), Part)));
    Stays(After(Loop(GoIr.I(-1), Length(D), Part)));
  });

  [Test]
  public void ARangeOfAView_EndsWithIt() {
    string Of(bool isReadOnly, IrLocal target, IrExpr first, Func<IrLocal, IrLocal, IrExpr> limit) {
      var (view, other) = (L("v", isReadOnly ? IrType.ReadOnlySpan(IrType.U8) : IrType.Span(IrType.U8)), L("w", IrType.ReadOnlySpan(IrType.U8)));
      return Emit(new("M", [Function("f", IrType.I32, [view, other, Shared, A, B], [Made, .. Loop(first, limit(view, other), Add(target, new IrArrayLoad(R(view), R(I)))), new IrReturn(Count(List))])]));
    }

    IrExpr Whole(IrLocal view, IrLocal other) => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]);
    IrExpr Other(IrLocal view, IrLocal other) => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(other)]);
    Assert.Multiple(() => {
      Assert.That(Of(true, List, GoIr.I(1), Whole), Does.Contain("if len(v) > 1 {\n\t\tl = append(l, v[1:]...)\n\t}"));
      Assert.That(Of(false, List, GoIr.I(1), Whole), Does.Contain("l = append(l, v[1:]...)"));
      Assert.That(Of(true, Shared, GoIr.I(2), Whole), Does.Contain("*o = append(*o, v[2:]...)"), "it cannot panic");
      Assert.That(Of(true, List, R(A), Whole), Does.Contain("l = append(l, v[a:]...)"));
      Assert.That(Of(true, List, GoIr.I(1), Other), Does.Contain("if len(w) > 1 {\n\t\tl = append(l, v[1:len(w):len(v)]...)\n\t}"), "another view");
      Assert.That(Of(true, Shared, R(A), Whole), Does.Not.Contain("...)"), "the start may be negative");
    });
  }

  /// <summary>The element of <c>d</c> behind a place.</summary>
  private static IrStmt Behind(IrExpr place) => Add(List, new IrArrayLoad(R(D), place));

  private static IrExpr Sum(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  [Test]
  public void ElementsBehindAPlace_AreOneAppend() {
    var view = L("d", IrType.ReadOnlySpan(IrType.U8));
    var viewed = Emit(new("M", [Function("f", IrType.I32, [view, A, B], [Made, .. Loop(GoIr.I(0), R(B), Add(List, new IrArrayLoad(R(view), Sum(R(A), R(I))))), new IrReturn(Count(List))])]));
    Assert.Multiple(() => {
      Assert.That(After(Loop(GoIr.I(0), R(B), Behind(Sum(R(A), R(I))))), Is.EqualTo("if b > 0 {\n\tl = append(l, d[a:a+b:len(d)]...)\n}"));
      Assert.That(After(Loop(GoIr.I(0), R(B), Behind(Sum(R(I), R(A))))), Is.EqualTo("if b > 0 {\n\tl = append(l, d[a:a+b:len(d)]...)\n}"));
      Assert.That(After(Loop(GoIr.I(0), R(B), Behind(Sum(Sum(R(A), GoIr.I(2)), R(I))))), Does.Contain("d[a+2:a+2+b:len(d)]..."));
      Assert.That(After(Loop(GoIr.I(0), GoIr.I(8), Behind(Sum(R(A), R(I))))), Is.EqualTo("l = append(l, d[a:a+8:len(d)]...)"));
      Assert.That(After(Loop(GoIr.I(0), Length(E), Behind(Sum(R(A), R(I))))), Does.Contain("d[a:a+int32(len(e)):len(d)]..."));
      Assert.That(After(Loop(GoIr.I(0), Length(D), Behind(Sum(R(A), R(I))))), Does.Contain("d[a:a+int32(len(d)):len(d)]..."), "it panics unless a is 0");
      Assert.That(After(Loop(R(A), R(B), Behind(Sum(R(I), R(A))))), Is.EqualTo("if a < b {\n\tl = append(l, d[a+a:a+b:len(d)]...)\n}"));
      Assert.That(After(Loop(R(A), R(B), Behind(Sum(R(I), GoIr.I(1))))), Is.EqualTo("if a < b {\n\tl = append(l, d[a+1:b+1:len(d)]...)\n}"));
      Assert.That(viewed, Does.Contain("l = append(l, d[a:a+b:len(d)]...)"));
    });
  }

  [Test]
  public void ASumOfTwoInt32InAnInt64_IsAPlaceAsWell() {
    IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value);
    IrExpr Index(IrExpr left, IrExpr right) => new IrConvert(IrType.I32, Sum(left, right));
    IrExpr Long(long value) => new IrConst(IrType.I64, value);
    string At8(IrExpr index) => After(Loop(GoIr.I(0), GoIr.I(8), Behind(index)));
    Assert.Multiple(() => {
      Assert.That(At8(Index(Long(16), Wide(R(I)))), Is.EqualTo("l = append(l, d[16:24:len(d)]...)"));
      Assert.That(At8(Index(Wide(R(I)), Long(16))), Is.EqualTo("l = append(l, d[16:24:len(d)]...)"));
      Assert.That(At8(Index(Wide(R(A)), Wide(R(I)))), Is.EqualTo("l = append(l, d[a:a+8:len(d)]...)"));
      Stays(At8(Index(Long(1L << 31), Wide(R(I)))), "no int32");
      Stays(At8(Index(Long(-1), Wide(R(I)))), "a negative literal");
      Stays(At8(Index(Wide(R(I)), Wide(R(I)))), "every second element");
      Stays(At8(Index(Bin(IrBinaryOp.Multiply, Wide(R(A)), Long(2)), Wide(R(I)))), "it may leave the int32 by more than one turn");
      Stays(At8(new IrConvert(IrType.I32, Bin(IrBinaryOp.Subtract, Wide(R(A)), Wide(R(I))))));
    });
  }

  [Test]
  public void ElementsBehindALiteral_HaveLiteralBounds() => Assert.Multiple(() => {
    Assert.That(After(Loop(GoIr.I(0), GoIr.I(8), Behind(Sum(R(I), GoIr.I(16))))), Is.EqualTo("l = append(l, d[16:24:len(d)]...)"));
    Assert.That(After(Loop(GoIr.I(0), GoIr.I(8), Behind(Sum(R(I), GoIr.I(0))))), Is.EqualTo("l = append(l, d[:8:len(d)]...)"));
    Assert.That(After(Loop(GoIr.I(0), GoIr.I(1), Behind(Sum(R(I), GoIr.I(int.MaxValue - 1))))), Does.Contain("d[2147483646:2147483647:len(d)]..."));
    Stays(After(Loop(GoIr.I(0), GoIr.I(2), Behind(Sum(R(I), GoIr.I(int.MaxValue - 1))))), "the end leaves the int32");
    Stays(After(Loop(GoIr.I(0), GoIr.I(8), Behind(Sum(R(I), GoIr.I(-1))))), "Go refuses a negative literal as an index");
  });

  [Test]
  public void ElementsAtAnyOtherPlace_KeepTheLoop() {
    var single = L("y", IrType.F64);
    Assert.Multiple(() => {
      Stays(After(Loop(GoIr.I(0), R(B), Behind(Sum(R(I), R(I))))), "every second element");
      Stays(After(Loop(GoIr.I(0), R(B), Behind(Bin(IrBinaryOp.Multiply, R(A), R(I))))));
      Stays(After(Loop(GoIr.I(0), R(B), Behind(Bin(IrBinaryOp.Subtract, R(A), R(I))))), "backwards");
      Stays(After(Loop(GoIr.I(0), R(B), Behind(Sum(R(A), GoIr.I(1))))), "the same element");
      Stays(After(Loop(GoIr.I(0), R(B), Behind(Sum(Bin(IrBinaryOp.Divide, R(A), R(B)), R(I))))), "a division by zero panics with a pass alone");
      Stays(After(new IrDeclare(single, new IrConvert(IrType.F64, R(A))), new IrDeclare(I, GoIr.I(0)), Passes(R(B), IrBinaryOp.Less, Next(),
        Behind(new IrConvert(IrType.I32, Sum(R(single), new IrConvert(IrType.F64, R(I))), IrConversion.Trap)))), "a sum of floats need not be whole");
      Stays(After(Loop(GoIr.I(0), R(B), Add(List, Get(List, Sum(R(A), R(I)))))), "it reads what it appends");
      Stays(Text(Loop(GoIr.I(0), R(B), Add(Shared, new IrArrayLoad(R(D), Sum(R(A), R(I)))))), "others hold the list");
    });
  }

  [Test]
  public void ACounterFromBefore_IsOneAppendWhereNothingReadsItAgain() {
    IrStmt[] start = [Made, new IrDeclare(I, GoIr.I(0)), new IrIf(Bin(IrBinaryOp.Greater, R(A), GoIr.I(0)), Block(new IrAssign(I, R(A))), null)];
    var loop = Passes(R(B), IrBinaryOp.Less, Next(), Part);
    var other = new IrWhile(Bin(IrBinaryOp.Less, R(I), R(B)), Block(Part, new IrExprStmt(new IrStep(R(I), true, true, false))));
    const string One = "if i < b {\n\tl = append(l, d[i:b:len(d)]...)\n}";
    Assert.Multiple(() => {
      Assert.That(Text([.. start, loop]), Does.EndWith(One));
      Assert.That(Text([.. start, other]), Does.EndWith(One));
      Assert.That(Text([.. start, new IrAssign(I, R(A)), loop]), Does.EndWith("i = a\n" + One));
      Stays(Text([.. start, loop, new IrStore(R(E), R(I), C(IrType.U8, 1))]), "the counter is read behind the loop");
      Stays(Text([.. start, new IrWhile(Bin(IrBinaryOp.Less, Count(List), GoIr.I(9)), Block(loop))]), "the next pass of the outer loop starts where this one ended");
      Stays(Text([.. start, new IrWhile(Bin(IrBinaryOp.Less, R(I), R(B)), Block(Part))]), "no step");
      Stays(Text([.. start, new IrWhile(new IrConst(IrType.Bool, 1), Block(Part, Next()))]), "no limit");
      Stays(Text([.. start, new IrFor(Bin(IrBinaryOp.Less, R(I), R(B)), Block(Part), Block(Next(), new IrAssign(B, R(A))))]), "two steps");
    });
  }

  [Test]
  public void ACounterAClosureOrAnInitializerHolds_KeepsTheLoop() {
    var closure = L("c", IrType.Function(IrType.I32));
    var lambda = new IrLambda(closure.Type, [I], [], [], Block(new IrReturn(R(I))));
    Stays(Text(Made, new IrDeclare(I, R(A)), new IrDeclare(closure, lambda), Passes(R(B), IrBinaryOp.Less, Next(), Part), new IrExprStmt(new IrInvoke(IrType.I32, R(closure), []))));
  }

  [Test]
  public void AListOthersCanReach_KeepsTheLoop() => Assert.Multiple(() => {
    Stays(Text(Loop(R(A), R(B), Add(Shared, At(D)))), "the elements in front of a panic are seen");
    Stays(Text(Made, new IrTry(Block(Loop(R(A), R(B), Part)), [new IrCatch(IrExceptionClass.Exception, null, null, Block())], null)), "a handler may read the list");
  });

  [Test]
  public void AnyOtherPass_KeepsTheLoop() {
    var wide = L("w", IrType.List(IrType.I32));
    var single = L("y", IrType.F64);
    Assert.Multiple(() => {
      Stays(After(new IrDeclare(I, R(A)), Passes(R(B), IrBinaryOp.LessOrEqual, Next(), Part)));
      Stays(After(new IrDeclare(I, R(A)), Passes(R(B), IrBinaryOp.Less, Next(2), Part)));
      Stays(After(Loop(R(A), R(B), Add(List, new IrArrayLoad(R(D), R(A))))));
      Stays(After(Loop(R(A), R(B), Add(List, C(IrType.U8, 1)))));
      Stays(After(Loop(R(A), R(B), Part, new IrStore(R(E), R(I), C(IrType.U8, 1)))));
      Stays(After(Loop(R(A), R(B), Add(List, Get(List, R(I))))), "the list itself");
      Stays(After(Loop(R(A), Bin(IrBinaryOp.Add, R(B), GoIr.I(1)), Part)), "a computed limit");
      Stays(After(Loop(Bin(IrBinaryOp.Add, R(A), GoIr.I(1)), R(B), Part)), "a computed start");
      Stays(Text(new IrDeclare(wide, new IrCollection(IrCollectionOp.ListNew, wide.Type, [])), new IrDeclare(I, R(A)), Passes(R(B), IrBinaryOp.Less, Next(), Add(wide, new IrConvert(IrType.I32, At(D))))));
      Stays(After(new IrDeclare(single, F64(1)), new IrFor(Bin(IrBinaryOp.Less, R(single), F64(3)),
        Block(Add(List, new IrArrayLoad(R(D), new IrConvert(IrType.I32, R(single), IrConversion.Trap)))), Block(new IrAssign(single, Bin(IrBinaryOp.Add, R(single), F64(1)))))), "a counter that need not be whole");
    });
  }

  [Test]
  public void AnArrayThatMayBeNull_KeepsTheLoop()
    => Stays(CSharp("public static int F(int n, int a) { var d = Make(n); var l = new System.Collections.Generic.List<byte>(); for (var i = a; i < n; i++) l.Add(d[i]); return l.Count; }"));

  private static IrStmt New(IrExpr length) => new IrDeclare(T, new IrNewArray(Bytes, length));

  private static IrStmt Put(IrExpr value, IrExpr? index = null) => new IrStore(R(T), index ?? R(I), value);

  [Test]
  public void ANewArrayFilledFromItsSource_IsCopied() => Assert.Multiple(() => {
    Assert.That(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), Put(At(D)))]), Is.EqualTo("r := make([]uint8, len(d))\ncopy(r, d)"));
    Assert.That(Text([New(Count(S)), .. Loop(GoIr.I(0), Count(S), Put(Get(S, R(I))))]), Is.EqualTo("r := make([]uint8, len(*s))\ncopy(r, *s)"));
    Assert.That(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), new IrDeclare(Element, At(D)), Put(R(Element)))]), Does.EndWith("copy(r, d)"));
    Assert.That(Text(New(Length(D)), Block(Loop(GoIr.I(0), Length(D), Put(At(D))))), Is.EqualTo("r := make([]uint8, len(d))\ncopy(r, d)"), "a loop in a block of its own");
  });

  [Test]
  public void AnyOtherFill_KeepsTheLoop() {
    var words = L("w", IrType.Array(IrType.I32));
    Assert.Multiple(() => {
      Stays(Text([New(Length(E)), .. Loop(GoIr.I(0), Length(D), Put(At(D)))]), "another length");
      Stays(Text([New(GoIr.I(4)), .. Loop(GoIr.I(0), Length(D), Put(At(D)))]), "a length of its own");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(1), Length(D), Put(At(D)))]), "not from the start");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), GoIr.I(4), Put(At(D)))]), "not to the end");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), Put(At(E)))]), "another source");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), Put(At(D), GoIr.I(0)))]), "another place");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), Put(new IrArrayLoad(R(D), GoIr.I(0))))]), "another element");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), Put(C(IrType.U8, 1)))]), "no element");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), new IrStore(R(E), R(I), At(D)))]), "another array");
      Stays(Text([New(Length(D)), .. Loop(GoIr.I(0), Length(D), new IrDeclare(Element, At(D)), Put(At(D)), Put(R(Element)))]), "two stores");
      Stays(Text([New(Length(D)), new IrStore(R(E), GoIr.I(0), C(IrType.U8, 1)), .. Loop(GoIr.I(0), Length(D), Put(At(D)))]), "not directly behind it");
      Stays(Text(New(Length(D)), new IrIf(Bin(IrBinaryOp.Greater, R(A), GoIr.I(0)), Block(Loop(GoIr.I(0), Length(D), Put(At(D)))), null)), "only on one way");
      Stays(Text(Loop(GoIr.I(0), Length(D), new IrStore(R(E), R(I), At(D)))), "an array from outside");
      Stays(Text([new IrDeclare(words, new IrNewArray(words.Type, Length(D))), .. Loop(GoIr.I(0), Length(D), new IrStore(R(words), R(I), new IrConvert(IrType.I32, At(D))))]), "converted elements");
    });
  }

  [Test]
  public void ASourceThatMayBeNull_TrapsAtItsLength()
    => Assert.That(CSharp("public static int F(int n) { var d = Make(n); var t = new byte[d.Length]; for (var i = 0; i < d.Length; i++) t[i] = d[i]; return t.Length; }"),
      Does.Contain("t := make([]uint8, len(plyNotNilUint8s(d)))\n\tcopy(t, d)"));

}
