using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// The arrays a function returns: its SUB fills one more array parameter, which a call gives the
/// variable it assigns or a temporary; a local array returned is copied, nothing else.
/// </summary>
[TestFixture]
public sealed class PowerBasicArrayResultTests {

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst Int(long value) => new(IrType.I32, value);

  /// <summary><c>int[] Make(int n) { int[] made = new int[n]; made[0] = n; return made; }</c></summary>
  private static IrFunction Make() {
    var (n, made) = (new IrLocal("n", IrType.I32), new IrLocal("made", Ints));
    return new IrFunction("Make", true, Ints, [n], [made], new IrBlock([
      new IrDeclare(made, new IrNewArray(Ints, Ref(n))),
      new IrStore(Ref(made), Int(0), Ref(n)),
      new IrReturn(Ref(made))
    ]));
  }

  private static IrFunction Caller(IrType returns, IReadOnlyList<IrLocal> locals, params IrStmt[] body)
    => new("Use", true, returns, [], locals, new IrBlock(body));

  private static string Emitted(params IrFunction[] functions) {
    var module = new IrModule("M", functions);
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)), Is.EqualTo(text));
    return text;
  }

  private static string Problems(params IrFunction[] functions)
    => string.Join("\n", PowerBasicEmitter.Check(new IrModule("M", functions), PowerBasicProfile.Default).Select(problem => problem.ToString()));

  [Test]
  public void AFunctionReturningAnArray_IsASubThatFillsItsResult() {
    var text = Emitted(Make());
    Assert.That(text, Does.Contain("DECLARE SUB Make(BYVAL n AS LONG, result() AS LONG)"));
    Assert.That(text, Does.Contain("  IF n < 0 THEN\n    ERROR 6\n  END IF\n  REDIM made(0 TO n - 1)\n"));
    Assert.That(text, Does.Contain("""
        bound = UBOUND(made)
        REDIM result(0 TO bound)
        index = 0
        DO WHILE index <= bound
          result(index) = made(index)
          index = index + 1
        LOOP
      END SUB
      """.Replace("\r", "")));
  }

  [Test]
  public void ANewArrayReturned_IsDimensionedInTheResult() {
    var a = new IrLocal("a", IrType.I32);
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, Ints, [Ref(a), Int(2)]);
    var text = Emitted(new IrFunction("Pair", true, Ints, [a], [], new IrBlock([new IrReturn(made)])));
    Assert.That(text, Does.Contain("SUB Pair(BYVAL a AS LONG, result() AS LONG)\n  LOCAL bound AS LONG\n  bound = UBOUND(result)\n  REDIM result(0 TO 1)\n  result(0) = a\n  result(1) = 2\nEND SUB"));
  }

  [Test]
  public void ANewArrayOfAComputedLength_IsCheckedOnce_AndOneOfAConstantLengthNot() {
    var n = new IrLocal("n", IrType.I32);
    var computed = new IrFunction("Computed", true, Ints, [n], [], new IrBlock([new IrReturn(new IrNewArray(Ints, new IrBinary(IrBinaryOp.Add, Ref(n), Int(1))))]));
    Assert.That(Emitted(computed), Does.Contain("  length = PlyWrap32&(n + 1)\n  IF length < 0 THEN\n    ERROR 6\n  END IF\n  REDIM result(0 TO length - 1)\n"));
    var constant = new IrFunction("Constant", true, Ints, [], [], new IrBlock([new IrReturn(new IrNewArray(Ints, Int(3)))]));
    Assert.That(Emitted(constant), Does.Contain("REDIM result(0 TO 2)").And.Not.Contain("ERROR 6"));
  }

  [Test]
  public void AnEarlyReturn_LeavesTheSub() {
    var (a, made) = (new IrLocal("a", IrType.I32), new IrLocal("made", Ints));
    var function = new IrFunction("Early", true, Ints, [a], [made], new IrBlock([
      new IrDeclare(made, new IrNewArray(Ints, Int(1))),
      new IrIf(new IrBinary(IrBinaryOp.Greater, Ref(a), Int(0)), new IrBlock([new IrReturn(Ref(made))]), null),
      new IrReturn(new IrNewArray(Ints, Int(0)))
    ]));
    Assert.That(Emitted(function), Does.Contain("  EXIT SUB\n").And.Contain("REDIM result(0 TO -1)"));
  }

  [Test]
  public void AResultParameter_TakesAFreeName() {
    var (result, made) = (new IrLocal("result", IrType.I32), new IrLocal("made", Ints));
    var function = new IrFunction("Named", true, Ints, [result], [made], new IrBlock([new IrDeclare(made, new IrNewArray(Ints, Ref(result))), new IrReturn(Ref(made))]));
    Assert.That(Emitted(function), Does.Contain("SUB Named(BYVAL result AS LONG, result2() AS LONG)"));
  }

  [Test]
  public void ACallAssigned_FillsTheVariable() {
    var held = new IrLocal("held", Ints);
    var text = Emitted(Make(), Caller(IrType.I32, [held],
      new IrDeclare(held, new IrCall("Make", Ints, [Int(3)])),
      new IrReturn(new IrArrayLoad(Ref(held), Int(0)))));
    Assert.That(text, Does.Contain("  REDIM held(0 TO 0)\n  CALL Make(3, held())\n  Use& = held(0)\n"));
  }

  [Test]
  public void ACallThatReadsTheArrayItAssigns_GoesThroughATemporary() {
    var held = new IrLocal("held", Ints);
    var twice = new IrFunction("Twice", true, Ints, [held], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.ArrayOf, Ints, [new IrArrayLoad(Ref(held), Int(0))]))]));
    var data = new IrLocal("data", Ints);
    var text = Emitted(twice, new IrFunction("Use", true, IrType.I32, [], [data], new IrBlock([
      new IrDeclare(data, new IrNewArray(Ints, Int(1))),
      new IrAssign(data, new IrCall("Twice", Ints, [Ref(data)])),
      new IrReturn(new IrArrayLength(Ref(data)))
    ])));
    Assert.That(text, Does.Contain("  REDIM made(0 TO 0)\n  CALL Twice(data_(), made())\n  bound = UBOUND(made)\n  REDIM data_(0 TO bound)\n"));
  }

  [Test]
  public void ACallAsAValueOrAStatement_FillsATemporary() {
    var text = Emitted(Make(), Caller(IrType.I32, [],
      new IrExprStmt(new IrCall("Make", Ints, [Int(1)])),
      new IrReturn(new IrArrayLength(new IrCall("Make", Ints, [Int(2)])))));
    Assert.That(text, Does.Contain("  REDIM unused(0 TO 0)\n  CALL Make(1, unused())\n  REDIM made(0 TO 0)\n  CALL Make(2, made())\n  Use& = UBOUND(made) + 1\n"));
    Assert.That(text, Does.Contain("LOCAL unused() AS LONG, made() AS LONG"));
  }

  [Test]
  public void AParameterReturned_IsRefused_ForTheCallerWouldShareIt() {
    var data = new IrLocal("data", Ints);
    var same = new IrFunction("Same", true, Ints, [data], [], new IrBlock([new IrReturn(Ref(data))]));
    Assert.That(Problems(same), Does.Contain("an array of type 'i32[]' assigned from another array"));
  }

  [Test]
  public void AnArrayAssignedFromAnother_IsStillRefused() {
    var (a, b) = (new IrLocal("a", Ints), new IrLocal("b", Ints));
    var function = new IrFunction("Alias", true, IrType.I32, [a], [b], new IrBlock([new IrDeclare(b, Ref(a)), new IrReturn(new IrArrayLength(Ref(b)))]));
    Assert.That(Problems(function), Does.Contain("an array of type 'i32[]' assigned from another array"));
  }

}
