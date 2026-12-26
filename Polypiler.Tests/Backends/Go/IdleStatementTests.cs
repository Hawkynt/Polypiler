using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Statements that do nothing (#3493), which <c>go vet</c> rejects: a variable assigned to itself once its
/// value is written, and a <c>return</c> behind a statement that never ends.
/// </summary>
[TestFixture]
public sealed class IdleStatementTests {

  private static readonly IrLocal _c = L("c", IrType.Bool);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _w = L("w", IrType.U16);
  private static readonly IrLocal _x = L("x", IrType.I32);

  private static IrFunction Next { get; } = Function("Next", IrType.I32, [], new IrReturn(I(7)));

  private static IrCall Called { get; } = new("Next", IrType.I32, []);

  private static IrStmt Forever(params IrStmt[] body) => new IrWhile(C(IrType.Bool, 1), Block(body));

  private static IrStmt Leaves(IrStmt way) => new IrIf(R(_c), Block(way), null);

  /// <summary><c>F</c>, which gives a number, with the statements as its body.</summary>
  private static string Written(params IrStmt[] body) => Written(IrType.I32, body);

  private static string Written(IrType result, params IrStmt[] body) {
    var module = new IrModule("M", [Next, Function("F", result, [_c, _n, _w], body)]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = Emit(module);
    return text[text.IndexOf("func F(", System.StringComparison.Ordinal)..];
  }

  [Test]
  public void AConversionThatFallsAway_LeavesNoAssignment()
    => Assert.That(Written(new IrAssign(_w, new IrConvert(IrType.U16, new IrConvert(IrType.I32, R(_w)))), new IrReturn(new IrConvert(IrType.I32, R(_w)))),
      Does.Contain("{\n\treturn int32(w)\n}"));

  [Test]
  public void AVariableItself_LeavesNoAssignment()
    => Assert.That(Written(new IrAssign(_n, R(_n)), new IrReturn(R(_n))), Does.Contain("{\n\treturn n\n}"));

  [Test]
  public void AGlobalItself_LeavesNoAssignment() {
    var size = new IrGlobal("size", IrType.I32, I(5));
    var f = Function("f", IrType.I32, [_n], new IrGlobalAssign(size, new IrGlobalRef(size)), new IrGlobalAssign(size, Bin(IrBinaryOp.Add, new IrGlobalRef(size), R(_n))), new IrReturn(new IrGlobalRef(size)));
    var text = Emit(new IrModule("M", [f]) { Globals = [size] });
    Assert.That(text, Does.Contain("size = size + n\n").And.Not.Contain("size = size\n"));
  }

  [Test]
  public void AConversionThatIsWritten_KeepsTheAssignment()
    => Assert.That(Written(new IrAssign(_n, new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_n)))), new IrReturn(R(_n))), Does.Contain("\tn = int32(uint8(n))\n"));

  /// <summary>To Go the assignment was a use of the variable, and one without a use does not compile.</summary>
  [Test]
  public void ALocalNothingElseReads_IsStillUsed() {
    Assert.That(Written(new IrDeclare(_x, Called), new IrAssign(_x, R(_x)), new IrReturn(I(1))), Does.Contain("\tx := Next()\n\t_ = x\n\treturn 1\n"));
    Assert.That(Written(new IrDeclare(_x, Called), new IrAssign(_x, R(_x)), new IrReturn(R(_x))), Does.Contain("\tx := Next()\n\treturn x\n"));
  }

  [Test]
  public void AChoiceThatKeepsALocalNothingElseReads_UsesIt() {
    var kept = Written(new IrDeclare(_x, Called), new IrAssign(_x, new IrConditional(R(_c), I(1), R(_x))), new IrReturn(I(1)));
    Assert.That(kept, Does.Contain("\tif c {\n\t\tx = 1\n\t}\n\t_ = x\n"));
    var other = Written(new IrDeclare(_x, Called), new IrAssign(_x, new IrConditional(R(_c), R(_x), I(1))), new IrReturn(I(1)));
    Assert.That(other, Does.Contain("\tif !c {\n\t\tx = 1\n\t}\n\t_ = x\n"));
    var read = Written(new IrDeclare(_x, Called), new IrAssign(_x, new IrConditional(R(_c), I(1), R(_x))), new IrReturn(R(_x)));
    Assert.That(read, Does.Contain("\tif c {\n\t\tx = 1\n\t}\n\treturn x\n"));
  }

  [Test]
  public void AParameterNothingElseReads_NeedsNoUse() {
    Assert.That(Written(new IrAssign(_n, R(_n)), new IrReturn(I(1))), Does.Contain("{\n\treturn 1\n}"));
    var own = L("own", IrType.I32);
    var act = L("act", IrType.Function(IrType.Void, IrType.I32));
    var lambda = new IrLambda(act.Type, [], [own], [], Block(new IrAssign(own, R(own))));
    Assert.That(Written(new IrDeclare(act, lambda), new IrExprStmt(new IrInvoke(IrType.Void, R(act), [I(1)])), new IrReturn(I(1))), Does.Contain("act := func(own int32) {\n\t}\n"));
  }

  [Test]
  public void AChoiceWhoseConditionReadsTheLocal_IsAUse()
    => Assert.That(Written(new IrDeclare(_x, Called), new IrAssign(_x, new IrConditional(Bin(IrBinaryOp.Less, R(_x), I(3)), I(1), R(_x))), new IrReturn(I(1))), Does.Contain("x < 3 {\n\t\tx = 1\n\t}\n\treturn 1\n"));

  [Test]
  public void ACounterThatStartsAsItself_HasNoInitClause()
    => Assert.That(Written(new IrAssign(_n, R(_n)), new IrFor(Bin(IrBinaryOp.Less, R(_n), I(9)), Block(new IrExprStmt(Called)), Block(new IrAssign(_n, Bin(IrBinaryOp.Add, R(_n), I(1))))), new IrReturn(R(_n))),
      Does.Contain("{\n\tfor ; n < 9; n++ {\n"));

  [Test]
  public void AClosureThatAssignsItsVariableToItself_CountsAsTheOnlyUse() {
    var act = L("act", IrType.Function(IrType.Void));
    var lambda = new IrLambda(act.Type, [_x], [], [], Block(new IrAssign(_x, R(_x))));
    Assert.That(Written(new IrDeclare(_x, Called), new IrDeclare(act, lambda), new IrExprStmt(new IrInvoke(IrType.Void, R(act), [])), new IrReturn(I(1))), Does.Contain("_ = x\n"));
  }

  [Test]
  public void AReturnBehindALoopThatNeverEnds_IsNotWritten() {
    var loop = Forever(Leaves(new IrReturn(R(_n))));
    Assert.That(Written(loop, new IrReturn(I(0))), Does.EndWith("\t\t\treturn n\n\t\t}\n\t}\n}\n"));
    Assert.That(Written(IrType.Void, Forever(Leaves(new IrReturn(null))), new IrReturn(null)), Does.EndWith("\t\t\treturn\n\t\t}\n\t}\n}\n"));
    var list = IrType.List(IrType.I32);
    Assert.That(Written(list, Forever(Leaves(new IrReturn(new IrNull(list)))), new IrReturn(new IrNull(list))), Does.EndWith("\t\t\treturn nil\n\t\t}\n\t}\n}\n"));
    Assert.That(Written(IrType.String, Forever(Leaves(new IrReturn(new IrStrConst("a")))), new IrReturn(new IrStrConst("b"))), Does.Not.Contain("\"b\""));
  }

  [Test]
  public void AReturnBehindALoopThatABreakLeaves_Stays()
    => Assert.That(Written(Forever(Leaves(new IrBreak())), new IrReturn(I(0))), Does.EndWith("\t}\n\treturn 0\n}\n"));

  [Test]
  public void ABreakOfAnInnerLoop_LeavesNotTheOuter()
    => Assert.That(Written(Forever(Forever(Leaves(new IrBreak())), Leaves(new IrReturn(I(3)))), new IrReturn(I(0))), Does.Not.Contain("return 0"));

  [Test]
  public void AReturnBehindArmsThatBothReturn_IsNotWritten() {
    var both = new IrIf(R(_c), Block(new IrReturn(I(1))), Block(new IrReturn(I(2))));
    Assert.That(Written(both, new IrReturn(I(0))), Does.Not.Contain("return 0"));
    Assert.That(Written(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(4)), Block(both, new IrReturn(I(0))), null), new IrReturn(I(5))), Does.Contain("return 5").And.Not.Contain("return 0"));
  }

  [Test]
  public void AReturnThatReadsAVariable_Stays() {
    // Without it the variable would have no use, which Go refuses.
    var text = Written(new IrDeclare(_x, Called), Forever(Leaves(new IrReturn(I(1)))), new IrReturn(R(_x)));
    Assert.That(text, Does.EndWith("\treturn x\n}\n"));
  }

  [Test]
  public void AReturnInsideATry_Stays() {
    var attempt = new IrTry(Block(Forever(Leaves(new IrReturn(I(1)))), new IrReturn(I(0))), [], Block(new IrAssign(_n, Called)));
    Assert.That(Written(attempt, new IrReturn(R(_n))), Does.Contain(" = 0\n"));
  }

}
