using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// #3623: the ECMA text of a double that is an integer by its form is the text of that integer. Test design
/// 1: an <c>i32</c> index made a double plus one is a <c>QUAD</c>, for it may pass a <c>LONG</c>;
/// 2: a product past a <c>LONG</c> is a <c>QUAD</c>, a short less three a <c>LONG</c> whose text is <c>STR$</c>
/// without the double helpers; 3: 2^53 is on the edge and is an integer, 2^53 + 2 and
/// 1.5 and NaN are not, a <c>LONG</c> ends at int.MaxValue in magnitude, and a step outside +-2^53 keeps the double
/// even where the whole comes back; 4: an <c>i64</c> or <c>u64</c> made a double, a double local, and a module without
/// a text stay.
/// </summary>
[TestFixture]
public sealed class PowerBasicIntegerTextsTests {

  private static IrConst Double(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrExpr Text(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [value]);

  private static IrModule Returning(IrLocal parameter, IrExpr value)
    => new("M", [new IrFunction("F", true, IrType.String, [parameter], [], new IrBlock([new IrReturn(value)]))]);

  private static IrExpr Argument(IrModule module) => ((IrIntrinsic)((IrReturn)module.Functions.Single().Body.Statements.Single()).Value!).Arguments.Single();

  [Test]
  public void IndexPlusOne_IsAQuad_ForItMayPassALong() {
    var index = new IrLocal("index", IrType.I32);
    var module = Returning(index, Text(new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.F64, new IrLocalRef(index)), Double(1))));
    var argument = Argument(PowerBasicIntegerTexts.Run(module));
    Assert.That(argument, Is.EqualTo(new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, new IrLocalRef(index)), new IrConst(IrType.I64, 1))));
  }

  [Test]
  public void StepsBeyondALong_AreAQuad() {
    var a = new IrLocal("a", IrType.U32);
    var module = Returning(a, Text(new IrUnary(IrUnaryOp.Negate, new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.F64, new IrLocalRef(a)), Double(2097152)))));
    var argument = Argument(PowerBasicIntegerTexts.Run(module));
    Assert.That(argument.Type, Is.EqualTo(IrType.I64));
    Assert.That(argument, Is.EqualTo(new IrUnary(IrUnaryOp.Negate, new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.I64, new IrLocalRef(a)), new IrConst(IrType.I64, 2097152)))));
  }

  [TestCase(9007199254740992.0, true)]
  [TestCase(-9007199254740992.0, true)]
  [TestCase(9007199254740994.0, false)]
  [TestCase(1.5, false)]
  [TestCase(double.NaN, false)]
  [TestCase(double.PositiveInfinity, false)]
  [TestCase(-0.0, true)]
  public void ConstantOnAndBeyondTheEdge_IsAnIntegerOnlyWithin(double value, bool integral) {
    var a = new IrLocal("a", IrType.U8);
    var module = Returning(a, Text(Double(value)));
    var run = PowerBasicIntegerTexts.Run(module);
    Assert.That(run, integral ? Is.Not.SameAs(module) : Is.SameAs(module));
    if (integral)
      Assert.That(Argument(run).Type, Is.EqualTo(value == 0 ? IrType.I32 : IrType.I64));
  }

  [TestCase(2147483646.0, true)]
  [TestCase(2147483647.0, true)]
  [TestCase(2147483648.0, false)]
  [TestCase(-2147483647.0, true)]
  [TestCase(-2147483648.0, false)]
  public void MagnitudeOnAndBeyondALong_ChoosesTheType(double value, bool fits) {
    var module = Returning(new IrLocal("a", IrType.U8), Text(Double(value)));
    Assert.That(Argument(PowerBasicIntegerTexts.Run(module)), Is.EqualTo(new IrConst(fits ? IrType.I32 : IrType.I64, (long)value)));
  }

  [TestCase(4194304.0, true)]
  [TestCase(-4194304.0, true)]
  [TestCase(4194305.0, false)]
  public void ProductOfAnIndex_OnAndBeyondTheEdge_IsAnIntegerOnlyWithin(double factor, bool integral) {
    var index = new IrLocal("index", IrType.I32);
    var module = Returning(index, Text(new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.F64, new IrLocalRef(index)), Double(factor))));
    Assert.That(PowerBasicIntegerTexts.Run(module), integral ? Is.Not.SameAs(module) : Is.SameAs(module));
  }

  [Test]
  public void StepOutsideTheEdge_WhoseWholeComesBack_Stays() {
    var a = new IrLocal("a", IrType.U8);
    var outside = new IrBinary(IrBinaryOp.Add, Double(9007199254740992), new IrConvert(IrType.F64, new IrLocalRef(a)));
    var module = Returning(a, Text(new IrBinary(IrBinaryOp.Subtract, outside, Double(1000))));
    Assert.That(PowerBasicIntegerTexts.Run(module), Is.SameAs(module));
  }

  [Test]
  public void WideIntegersAndDoubleLocals_Stay() {
    foreach (var type in new[] { IrType.I64, IrType.U64 }) {
      var wide = new IrLocal("a", type);
      var module = Returning(wide, Text(new IrConvert(IrType.F64, new IrLocalRef(wide))));
      Assert.That(PowerBasicIntegerTexts.Run(module), Is.SameAs(module));
    }

    var d = new IrLocal("d", IrType.F64);
    var local = Returning(d, Text(new IrBinary(IrBinaryOp.Add, new IrLocalRef(d), Double(1))));
    Assert.That(PowerBasicIntegerTexts.Run(local), Is.SameAs(local));
    var right = Returning(d, Text(new IrBinary(IrBinaryOp.Add, Double(1), new IrLocalRef(d))));
    Assert.That(PowerBasicIntegerTexts.Run(right), Is.SameAs(right));
    var negated = Returning(d, Text(new IrUnary(IrUnaryOp.Negate, new IrLocalRef(d))));
    Assert.That(PowerBasicIntegerTexts.Run(negated), Is.SameAs(negated));
    var integer = new IrLocal("i", IrType.I32);
    var none = Returning(integer, Text(new IrLocalRef(integer)));
    Assert.That(PowerBasicIntegerTexts.Run(none), Is.SameAs(none));
    Assert.That(() => PowerBasicIntegerTexts.Run(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void TextInANestedBlock_OfAShortLessThree_IsALong() {
    var index = new IrLocal("index", IrType.I16);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [index], [], new IrBlock([
      new IrBlock([new IrWriteLine(Text(new IrBinary(IrBinaryOp.Subtract, new IrConvert(IrType.F64, new IrLocalRef(index)), Double(3))))])]))]);
    var run = PowerBasicIntegerTexts.Run(module);
    var line = (IrWriteLine)((IrBlock)run.Functions.Single().Body.Statements.Single()).Statements.Single();
    Assert.That(((IrIntrinsic)line.Value).Arguments.Single(), Is.EqualTo(new IrBinary(IrBinaryOp.Subtract, new IrConvert(IrType.I32, new IrLocalRef(index)), new IrConst(IrType.I32, 3))));
    var text = PowerBasicEmitter.Emit(run, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
    Assert.That(text, Does.Contain("STR$(").And.Not.Contain("PlyFmtD$"));
  }

}
