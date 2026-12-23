using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// <c>DOUBLE</c> arithmetic the facts prove exact (#2547): a sum or a difference of integers within 2^52,
/// a product of integers within 2^53, is never rounded, so the plain operator gives IEEE 754's result and
/// the round-once helper of #2466 is not needed. Anything not proven keeps the helper.
/// </summary>
[TestFixture]
public sealed class PowerBasicExactDoubleTests {

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst F64(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrConvert ToDouble(IrExpr value) => new(IrType.F64, value);

  private static string Emit(IrFunction function) {
    var module = new IrModule("M", [function]);
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
  }

  /// <summary>A function of two parameters of a type that returns one double operation of their conversions, or of the expressions given.</summary>
  private static string Returned(IrType type, IrBinaryOp op, IrExpr? left = null, IrExpr? right = null) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var value = new IrBinary(op, left ?? ToDouble(Ref(a)), right ?? ToDouble(Ref(b)));
    return Emit(new IrFunction("F", true, IrType.F64, [a, b], [], new IrBlock([new IrReturn(value)])));
  }

  private static readonly string[] Helpers = ["PlyAddD#", "PlySubD#", "PlyMulD#", "PlyDivD#"];

  private static void IsPlain(string text, string expected) {
    Assert.That(text, Does.Contain(expected));
    Assert.That(Helpers.Where(text.Contains), Is.Empty);
  }

  [TestCase(IrBinaryOp.Add, "+")]
  [TestCase(IrBinaryOp.Subtract, "-")]
  [TestCase(IrBinaryOp.Multiply, "*")]
  public void ConvertedIntegers_StayAPlainOperator(IrBinaryOp op, string symbol)
    => IsPlain(Returned(IrType.I16, op), $" {symbol} ");

  [Test]
  public void AQuotientOfConvertedIntegers_KeepsItsHelper()
    => Assert.That(Returned(IrType.I32, IrBinaryOp.Divide), Does.Contain("PlyDivD#("));

  private static readonly IrType[] Narrower = [IrType.U8, IrType.I16, IrType.U32];

  [TestCaseSource(nameof(Narrower))]
  public void ASumOfEveryNarrowerInteger_StaysPlain(IrType type)
    => IsPlain(Returned(type, IrBinaryOp.Add), " + ");

  [Test]
  public void AProductOfTwoConvertedInts_KeepsItsHelper_ForItReachesPast2To53()
    => Assert.That(Returned(IrType.I32, IrBinaryOp.Multiply), Does.Contain("PlyMulD#("));

  [TestCase(4503599627370496.0, true)]
  [TestCase(4503599627370495.0, true)]
  [TestCase(4503599627370498.0, false)]
  public void ASumWithAConstant_IsPlainUpTo2To52(double constant, bool plain) {
    var text = Returned(IrType.I8, IrBinaryOp.Add, right: F64(constant));
    if (plain)
      IsPlain(text, " + ");
    else
      Assert.That(text, Does.Contain("PlyAddD#("));
  }

  // 2^31 (the magnitude of an int's minimum) times the constant: 2^53 - 2^31 is within 2^53, 2^53 + 2^31 past it.
  [TestCase(4194303.0, true)]
  [TestCase(4194305.0, false)]
  public void AProductWithAConstant_IsPlainUpTo2To53(double constant, bool plain) {
    var text = Returned(IrType.I32, IrBinaryOp.Multiply, right: F64(constant));
    if (plain)
      IsPlain(text, " * ");
    else
      Assert.That(text, Does.Contain("PlyMulD#("));
  }

  [Test]
  public void AFraction_KeepsItsHelper()
    => Assert.That(Returned(IrType.I8, IrBinaryOp.Add, right: F64(0.5)), Does.Contain("PlyAddD#("));

  [Test]
  public void AnUnboundedDouble_KeepsItsHelper() {
    var (a, b) = (new IrLocal("a", IrType.F64), new IrLocal("b", IrType.I8));
    var text = Emit(new IrFunction("F", true, IrType.F64, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, Ref(a), ToDouble(Ref(b))))])));
    Assert.That(text, Does.Contain("PlyAddD#("));
  }

  [Test]
  public void ADoubleLocalHoldingAnInteger_StaysPlain_InALaterStatement() {
    var (a, x) = (new IrLocal("a", IrType.I16), new IrLocal("x", IrType.F64));
    var body = new IrBlock([
      new IrDeclare(x, ToDouble(Ref(a))),
      new IrReturn(new IrBinary(IrBinaryOp.Multiply, Ref(x), F64(3)))
    ]);
    IsPlain(Emit(new IrFunction("F", true, IrType.F64, [a], [x], body)), " * 3");
  }

  [Test]
  public void AnOperandTheStatementSteps_KeepsItsHelper() {
    var (a, x) = (new IrLocal("a", IrType.I16), new IrLocal("x", IrType.F64));
    var body = new IrBlock([
      new IrDeclare(x, ToDouble(Ref(a))),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrStep(Ref(x), true, true, false), Ref(x)))
    ]);
    Assert.That(Emit(new IrFunction("F", true, IrType.F64, [a], [x], body)), Does.Contain("PlyAddD#("));
  }

  [Test]
  public void ASumInALoopCondition_KeepsItsHelper_ForTheBodyChangesWhatItReads() {
    var (a, x) = (new IrLocal("a", IrType.I8), new IrLocal("x", IrType.F64));
    var body = new IrBlock([
      new IrDeclare(x, ToDouble(Ref(a))),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Add, Ref(x), F64(1)), F64(100)), new IrBlock([new IrAssign(x, F64(7))])),
      new IrReturn(Ref(x))
    ]);
    Assert.That(Emit(new IrFunction("F", true, IrType.F64, [a], [x], body)), Does.Contain("PlyAddD#("));
  }

  [Test]
  public void AnElseIfCondition_IsJudgedAtItsOwnPoint() {
    var (a, x) = (new IrLocal("a", IrType.I32), new IrLocal("x", IrType.F64));
    var test = new IrBinary(IrBinaryOp.Less, new IrBinary(IrBinaryOp.Add, ToDouble(Ref(a)), F64(1)), F64(5));
    var body = new IrBlock([
      new IrDeclare(x, F64(0)),
      new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(a), new IrConst(IrType.I32, 0)), new IrBlock([new IrAssign(x, F64(1))]),
        new IrBlock([new IrIf(test, new IrBlock([new IrAssign(x, F64(2))]), null)])),
      new IrReturn(Ref(x))
    ]);
    IsPlain(Emit(new IrFunction("F", true, IrType.F64, [a], [x], body)), " + 1");
  }

  [Test]
  public void ABlockInTwoPlaces_NamesNoPoint_AndKeepsTheHelper() {
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    var shared = new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, ToDouble(Ref(a)), ToDouble(Ref(b))))]);
    var body = new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(a), Ref(b)), shared, shared),
      new IrReturn(F64(0))
    ]);
    Assert.That(Emit(new IrFunction("F", true, IrType.F64, [a, b], [], body)), Does.Contain("PlyAddD#("));
  }

  [Test]
  public void TheModuleInitializer_HasNoFacts_AndKeepsTheHelper() {
    var count = new IrGlobal("N", IrType.I32, null);
    var global = new IrGlobal("G", IrType.F64, new IrBinary(IrBinaryOp.Add, ToDouble(new IrGlobalRef(count)), ToDouble(new IrGlobalRef(count))));
    var f = new IrFunction("F", true, IrType.F64, [], [], new IrBlock([new IrReturn(new IrGlobalRef(global))]));
    var module = new IrModule("M", [f]) { Globals = new List<IrGlobal> { count, global } };
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
    Assert.That(text, Does.Contain("PlyAddD#("));
  }
}
