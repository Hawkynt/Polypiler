using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// <c>DOUBLE</c> arithmetic rounded once (#2466): the x87 rounds to its 64-bit significand and then to
/// the double, so a sum, difference, product or quotient of doubles is a helper that decides the tie
/// the first rounding may land on, unless the operation is exact in 64 bits.
/// </summary>
[TestFixture]
public sealed class PowerBasicDoubleRoundingTests {

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst F64(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static string Emitted(IrType type, IrBinaryOp op, IrExpr? left = null, IrExpr? right = null) {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var body = new IrBinary(op, left ?? Ref(a), right ?? Ref(b));
    var module = new IrModule("M", [new IrFunction("F", true, type, [a, b], [], new IrBlock([new IrReturn(body)]))]);
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
  }

  [TestCase(IrBinaryOp.Add, "F# = PlyAddD#(a, b)")]
  [TestCase(IrBinaryOp.Subtract, "F# = PlySubD#(a, b)")]
  [TestCase(IrBinaryOp.Multiply, "F# = PlyMulD#(a, b)")]
  [TestCase(IrBinaryOp.Divide, "F# = PlyDivD#(a, b)")]
  public void AnOperationOfDoubles_IsItsHelper(IrBinaryOp op, string expected)
    => Assert.That(Emitted(IrType.F64, op), Does.Contain(expected));

  [TestCase(IrBinaryOp.Add, "F! = a + b")]
  [TestCase(IrBinaryOp.Multiply, "F! = a * b")]
  [TestCase(IrBinaryOp.Divide, "F! = a / b")]
  public void AnOperationOfSingles_StaysAnOperator(IrBinaryOp op, string expected) {
    var text = Emitted(IrType.F32, op);
    Assert.That(text, Does.Contain(expected).And.Not.Contain("PlyHalf%"));
  }

  [Test]
  public void ASum_CarriesTheTieTest_AndNotTheResidual() {
    var text = Emitted(IrType.F64, IrBinaryOp.Add);
    Assert.That(text, Does.Contain("FUNCTION PlyHalf%").And.Contain("FUNCTION PlySide#").And.Contain("FUNCTION PlyIsInf%").And.Contain("FUNCTION PlyIsNaN%")
      .And.Not.Contain("FUNCTION PlyRest%").And.Not.Contain("FUNCTION PlyMulD#"));
  }

  [Test]
  public void ADifference_IsTheSumOfTheNegatedSubtrahend()
    => Assert.That(Emitted(IrType.F64, IrBinaryOp.Subtract), Does.Contain("FUNCTION PlySubD#").And.Contain("PlySubD# = PlyAddD#(a, -b)").And.Contain("FUNCTION PlyAddD#"));

  [TestCase(IrBinaryOp.Multiply)]
  [TestCase(IrBinaryOp.Divide)]
  public void AProductOrQuotient_CarriesTheResidual(IrBinaryOp op)
    => Assert.That(Emitted(IrType.F64, op), Does.Contain("FUNCTION PlyRest%").And.Contain("FUNCTION PlyHalf%").And.Not.Contain("FUNCTION PlyAddD#"));

  [Test]
  public void TheHelpers_ReadWhatTheSourceSays() {
    Assert.Multiple(() => {
      foreach (var name in new[] { PowerBasicHelpers.HalfwayDouble, PowerBasicHelpers.ResidualSign, PowerBasicHelpers.SideDouble, PowerBasicHelpers.AddDouble, PowerBasicHelpers.SubtractDouble, PowerBasicHelpers.MultiplyDouble, PowerBasicHelpers.DivideDouble })
        Assert.That(PowerBasicHelpers.Declaration(name).Name, Is.EqualTo(name));
    });
  }

  [Test]
  public void TheTieTestAndTheResidual_TakeTheirExtendedValuesByReference() {
    var text = Emitted(IrType.F64, IrBinaryOp.Divide);
    Assert.That(text, Does.Contain("FUNCTION PlyHalf%(v AS EXT, od AS DOUBLE)").And.Contain("FUNCTION PlyRest%(c AS EXT, x AS EXT, y AS EXT)")
      .And.Contain("PlyRest%(x, e, y) * SGN(b)"));
  }

  [TestCase(2.0, true)]
  [TestCase(0.5, true)]
  [TestCase(-4.0, true)]
  [TestCase(1.0, true)]
  [TestCase(8.98846567431158E+307, true)]
  [TestCase(2.2250738585072014E-308, true)]
  [TestCase(4.9406564584124654E-324, false)]
  [TestCase(3.0, false)]
  [TestCase(1.5, false)]
  [TestCase(0.0, false)]
  [TestCase(double.PositiveInfinity, false)]
  [TestCase(double.NaN, false)]
  public void AProductWithAPowerOfTwo_IsExact_AndStaysAnOperator(double factor, bool exact) {
    var (right, left) = (Emitted(IrType.F64, IrBinaryOp.Multiply, right: F64(factor)), Emitted(IrType.F64, IrBinaryOp.Multiply, left: F64(factor)));
    Assert.Multiple(() => {
      Assert.That(right, exact ? Does.Contain("F# = a * ").And.Not.Contain("PlyMulD#") : Does.Contain("F# = PlyMulD#(a, "));
      Assert.That(left, exact ? Does.Match(@"F# = \S+ \* b").And.Not.Contain("PlyMulD#") : Does.Contain("F# = PlyMulD#(").And.Contain(", b)"));
    });
  }

  [TestCase(2.0, true)]
  [TestCase(-0.25, true)]
  [TestCase(3.0, false)]
  [TestCase(4.9406564584124654E-324, false)]
  public void AQuotientByAPowerOfTwo_IsExact_AndStaysAnOperator(double divisor, bool exact) {
    var text = Emitted(IrType.F64, IrBinaryOp.Divide, right: F64(divisor));
    Assert.That(text, exact ? Does.Contain("F# = a / ").And.Not.Contain("PlyDivD#") : Does.Contain("F# = PlyDivD#(a, "));
  }

  [Test]
  public void APowerOfTwoDividedByAValue_IsItsHelper()
    => Assert.That(Emitted(IrType.F64, IrBinaryOp.Divide, left: F64(2)), Does.Contain("F# = PlyDivD#(2#, b)"));

  [Test]
  public void ASumWithAPowerOfTwo_IsItsHelper()
    => Assert.That(Emitted(IrType.F64, IrBinaryOp.Add, right: F64(2)), Does.Contain("F# = PlyAddD#(a, 2#)"));

  [Test]
  public void TheHelpers_AreNamesNoModuleMayTake()
    => Assert.That(PowerBasicHelpers.Names, Is.SupersetOf(new List<string> { "PlyHalf", "PlyRest", "PlySide", "PlyAddD", "PlySubD", "PlyMulD", "PlyDivD" }));
}
