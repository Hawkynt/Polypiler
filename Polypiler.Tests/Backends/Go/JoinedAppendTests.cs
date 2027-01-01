using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Appends directly behind each other on one variable are one append (#3107) where nobody can see the
/// difference: the list is reachable by that variable alone, or the values neither call, read nor panic.
/// </summary>
[TestFixture]
public sealed class JoinedAppendTests {

  private static readonly IrType Buffer = IrType.List(IrType.U8);

  private static readonly IrLocal D = L("d", IrType.Array(IrType.U8));

  private static readonly IrLocal P = L("p", Buffer);

  private static readonly IrLocal X = L("x", IrType.U8);

  private static readonly IrLocal Own = L("own", Buffer);

  private static readonly IrLocal Other = L("other", Buffer);

  private static readonly IrLocal Lists = L("lists", IrType.List(Buffer));

  private static readonly IrGlobal Log = new("Log", Buffer, new IrCollection(IrCollectionOp.ListNew, Buffer, []));

  private static readonly IrDeclare New = new(Own, new IrCollection(IrCollectionOp.ListNew, Buffer, []));

  private const string One = "own = append(own, d[0], d[1])";

  private static IrStmt Add(IrLocal list, IrExpr value) => Add(R(list), value);

  private static IrStmt Add(IrExpr list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [list, value]));

  private static IrExpr At(int index) => new IrArrayLoad(R(D), I(index));

  private static IrConst Byte(long value) => C(IrType.U8, value);

  private static IrConvert Word(IrExpr value) => new(IrType.I32, value);

  private static IrCall Call(IrExpr argument) => new("g", IrType.U8, [argument]);

  private static IrStmt Pass(IrLocal list) => new IrExprStmt(new IrCall("h", IrType.Void, [R(list)]));

  private static IrStmt While(params IrStmt[] body) => new IrWhile(Bin(IrBinaryOp.Greater, Word(R(X)), I(1)), Block(body));

  private static string Text(params IrStmt[] body) {
    var h = L("l", Buffer);
    var g = L("v", IrType.U8);
    var text = Emit(new IrModule("M", [
      Function("f", IrType.Void, [D, P, X], body), Function("g", IrType.U8, [g], new IrReturn(R(g))), Function("h", IrType.Void, [h], Add(h, Byte(1)), new IrGlobalAssign(Log, R(h))),
      Function("k", IrType.U8, [h], Add(h, Byte(1)), new IrReturn(Byte(3)))
    ]) { Globals = [Log] });
    var start = text.IndexOf("func F(", StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)];
  }

  private static int Appends(string text) => text.Split("append(").Length - 1;

  [Test]
  public void AppendsToAPrivateList_AreOne() => Assert.Multiple(() => {
    Assert.That(Text(New, Add(Own, At(0)), Add(Own, At(1))), Does.Contain(One));
    Assert.That(Text(New, Add(Own, At(0)), Add(Own, At(1)), Add(Own, R(X)), Add(Own, Byte(7))), Does.Contain("append(own, d[0], d[1], x, 7)"));
    Assert.That(Text(New, While(Add(Own, At(0)), Add(Own, At(1)))), Does.Contain(One), "in a loop behind the declaration");
    Assert.That(Text(New, Add(Own, Call(R(X))), Add(Own, Call(At(0)))), Does.Contain("append(own, G(x), G(d[0]))"));
    Assert.That(Text(New, Add(Own, At(0)), Add(Own, At(1)), Pass(Own)), Does.Contain(One), "what happens afterwards does not matter");
    Assert.That(Text(New, new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(Own), I(0), R(X)])), Add(Own, At(0)), Add(Own, At(1))), Does.Contain(One));
  });

  [Test]
  public void OtherStatements_KeepTheAppendsApart() => Assert.Multiple(() => {
    Assert.That(Appends(Text(New, Add(Own, At(0)))), Is.EqualTo(1));
    Assert.That(Appends(Text(New, Add(Own, At(0)), new IrAssign(X, Byte(1)), Add(Own, At(1)))), Is.EqualTo(2));
    Assert.That(Appends(Text(New, Add(Own, R(X)), Add(P, R(X)), Add(Own, R(X)))), Is.EqualTo(3));
  });

  [Test]
  public void AListOthersMayReach_TakesPlainValuesOnly() => Assert.Multiple(() => {
    var sum = new IrConvert(IrType.U8, Bin(IrBinaryOp.Add, new IrConvert(IrType.I32, R(X)), I(1)));
    Assert.That(Text(Add(P, At(0)), Add(P, R(X)), Add(P, sum)), Does.Contain("append(*p, d[0], x, x+1)"));
    Assert.That(Appends(Text(Add(P, At(0)), Add(P, At(1)))), Is.EqualTo(2), "d[1] may panic when d[0] is in the list");
    Assert.That(Appends(Text(Add(P, R(X)), Add(P, Call(R(X))))), Is.EqualTo(2));
    Assert.That(Appends(Text(Add(P, R(X)), Add(P, new IrConvert(IrType.U8, Bin(IrBinaryOp.Divide, I(9), Word(R(X))))))), Is.EqualTo(2));
    Assert.That(Appends(Text(Add(P, R(X)), Add(P, new IrConvert(IrType.U8, Bin(IrBinaryOp.AddChecked, I(9), Word(R(X))))))), Is.EqualTo(2));
    Assert.That(Appends(Text(Add(P, R(X)), Add(P, new IrConvert(IrType.U8, new IrConvert(IrType.I32, R(X)), IrConversion.Trap)))), Is.EqualTo(2));
    Assert.That(Appends(Text(Add(new IrGlobalRef(Log), R(X)), Add(new IrGlobalRef(Log), R(X)))), Is.EqualTo(2), "a global is no variable");
    // The call may add to the list, so the slice is read behind it.
    Assert.That(Text(Add(P, new IrCall("k", IrType.U8, [R(P)])), Add(P, Byte(2))), Does.Match(@"(\w+) := K\(p\)\n\t\*p = append\(\*p, \1, 2\)"));
  });

  [Test]
  public void AValueThatReadsTheList_WaitsForTheAppendBeforeIt() {
    var count = new IrConvert(IrType.U8, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(Own)]));
    var first = new IrCollection(IrCollectionOp.ListGet, IrType.U8, [R(Own), I(0)]);
    Assert.Multiple(() => {
      Assert.That(Appends(Text(New, Add(Own, R(X)), Add(Own, count))), Is.EqualTo(2));
      Assert.That(Appends(Text(New, Add(Own, R(X)), Add(Own, first))), Is.EqualTo(2));
      Assert.That(Appends(Text(New, Add(Own, count), Add(Own, At(0)))), Is.EqualTo(1), "the first value is read before in any case");
    });
  }

  [Test]
  public void AListThatWasSeen_IsNoLongerPrivate() => Assert.Multiple(() => {
    Assert.That(Appends(Text(New, Pass(Own), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2), "passed on before");
    Assert.That(Appends(Text(New, While(Add(Own, At(0)), Add(Own, At(1)), Pass(Own)))), Is.EqualTo(2), "passed on by the pass before");
    Assert.That(Appends(Text(New, new IrDeclare(Other, R(Own)), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2), "has another name");
    Assert.That(Appends(Text(New, new IrDeclare(Lists, new IrCollection(IrCollectionOp.ListOf, Lists.Type, [R(Own)])), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2), "is an element of a list");
    Assert.That(Appends(Text(New, new IrAssign(Own, R(P)), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2), "is another list");
    Assert.That(Appends(Text(new IrDeclare(Own, R(P)), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2), "was never made here");
  });

  [Test]
  public void AClosure_SeesTheList() {
    var run = L("run", IrType.Function(IrType.U8));
    var closure = new IrLambda(run.Type, [Own], [], [], Block(new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.U8, [R(Own), I(0)]))));
    Assert.That(Appends(Text(New, new IrDeclare(run, closure), Add(Own, At(0)), Add(Own, At(1)))), Is.EqualTo(2));
  }

  [Test]
  public void ATry_ReadsWhatAPanicLeft() {
    IrStmt Try(params IrStmt[] body) => new IrTry(Block(body), [new IrCatch(IrExceptionClass.Exception, null, null, Block(new IrAssign(X, Byte(1))))], null);
    Assert.Multiple(() => {
      Assert.That(Appends(Text(New, Try(Add(Own, At(0)), Add(Own, At(1))))), Is.EqualTo(2));
      Assert.That(Text(Try(New, Add(Own, At(0)), Add(Own, At(1)))), Does.Contain(One), "the list ends with the block");
    });
  }

}
