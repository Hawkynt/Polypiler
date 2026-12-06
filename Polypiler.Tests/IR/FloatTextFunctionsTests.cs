using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The text of a double at a precision that the frontends share (<see cref="FloatTextFunctions"/>): C's
/// <c>%e %f %g</c> of the exact binary value, a tie rounded to the even digit. The expected texts are
/// what C's <c>printf</c> (glibc) and CPython write.
/// </summary>
[TestFixture]
public sealed class FloatTextFunctionsTests {

  private static readonly IrModuleInstance _instance = IrInterpreter.Instantiate(new IrModule("m", [.. FloatTextFunctions.Build("Px")]));

  /// <summary>A double at a code and a precision gives C's text.</summary>
  [TestCase(0.125, 'f', 2, false, "0.12", TestName = "A tie of two places goes to the even digit")]
  [TestCase(0.375, 'f', 2, false, "0.38", TestName = "A tie of two places goes up to the even digit")]
  [TestCase(2.5, 'f', 0, false, "2", TestName = "2.5 at no places")]
  [TestCase(0.5, 'f', 0, false, "0", TestName = "0.5 at no places")]
  [TestCase(-0.5, 'f', 0, false, "-0", TestName = "-0.5 keeps its sign")]
  [TestCase(1e22, 'f', 6, false, "10000000000000000000000.000000", TestName = "1e22 is exact")]
  [TestCase(1e23, 'f', 0, false, "99999999999999991611392", TestName = "1e23 as its binary value")]
  [TestCase(2.675, 'f', 2, false, "2.67", TestName = "2.675 lies below the tie")]
  [TestCase(2.5, 'e', 0, false, "2e+00", TestName = "A tie of significant digits")]
  [TestCase(5e-324, 'e', 20, false, "4.94065645841246544177e-324", TestName = "The smallest subnormal")]
  [TestCase(5e-324, 'g', 6, false, "4.94066e-324", TestName = "The smallest subnormal in general")]
  [TestCase(2.2250738585072014e-308, 'g', 17, false, "2.2250738585072014e-308", TestName = "The smallest normal")]
  [TestCase(1e-10, 'G', 6, false, "1E-10", TestName = "A capital code")]
  [TestCase(1.0, 'g', 3, true, "1.00", TestName = "The alternate form keeps the zeros")]
  [TestCase(1.0, 'f', 0, true, "1.", TestName = "The alternate form keeps the point")]
  [TestCase(double.PositiveInfinity, 'F', 6, false, "INF", TestName = "An infinity")]
  [TestCase(double.NaN, 'e', 6, false, "nan", TestName = "A NaN")]
  public void ADouble_GivesCsText(double x, char code, int precision, bool alternate, string expected)
    => Assert.That(_instance.Call("PxDoubleText", x, (int)code, precision, alternate, false, false), Is.EqualTo(expected));

  /// <summary>The functions are named by a prefix, which must not be empty.</summary>
  [Test]
  public void TheFunctions_AreNamedByAPrefix() {
    Assert.That(FloatTextFunctions.Build("Px").Select(function => function.Name),
      Is.EqualTo(new[] { "PxDoubleText", "PxIntText", "PxRepeated", "PxPow10", "PxScaled", "PxDecimalExponent" }));
    Assert.That((FloatTextFunctions.DoubleText("Px"), FloatTextFunctions.IntText("Px"), FloatTextFunctions.Repeated("Px")),
      Is.EqualTo(("PxDoubleText", "PxIntText", "PxRepeated")));
    Assert.That(() => FloatTextFunctions.Build(""), Throws.ArgumentException);
    Assert.That(() => FloatTextFunctions.DoubleText(null!), Throws.ArgumentNullException);
  }

}
