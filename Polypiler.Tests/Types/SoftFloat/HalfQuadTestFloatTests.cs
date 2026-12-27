using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Polypiler.Tests.Types.SoftFloat;

/// <summary>
/// binary16 and binary128 against Berkeley TestFloat 3e (#384): every operation and every conversion
/// with binary32, binary64 and the 32- and 64-bit integers, in all five rounding modes, tininess
/// detected after rounding. The fast tier checks a fixed slice of every file, the slow tier all of it.
/// </summary>
[TestFixture]
public sealed class HalfQuadTestFloatTests {

  private static readonly string[] _expected = [
    "f128_add", "f128_div", "f128_eq", "f128_le", "f128_lt", "f128_mul", "f128_mulAdd", "f128_rem", "f128_sqrt", "f128_sub",
    "f128_to_f16", "f128_to_f32", "f128_to_f64", "f128_to_i32", "f128_to_i64", "f128_to_ui32", "f128_to_ui64",
    "f16_add", "f16_div", "f16_eq", "f16_le", "f16_lt", "f16_mul", "f16_mulAdd", "f16_rem", "f16_sqrt", "f16_sub",
    "f16_to_f128", "f16_to_f32", "f16_to_f64", "f16_to_i32", "f16_to_i64", "f16_to_ui32", "f16_to_ui64",
    "f32_to_f128", "f32_to_f16", "f64_to_f128", "f64_to_f16",
    "i32_to_f128", "i32_to_f16", "i64_to_f128", "i64_to_f16", "ui32_to_f128", "ui32_to_f16", "ui64_to_f128", "ui64_to_f16"
  ];

  private static IEnumerable<string> Functions() => _expected;

  [Test]
  public void TheVectors_CoverEveryFunction() => Assert.That(TestFloatVectors.Functions, Is.EqualTo(_expected));

  [Test]
  public void EveryRoundedFunction_HasAllFiveModes() {
    Assert.Multiple(() => {
      foreach (var function in _expected.Where(name => !name.EndsWith("_eq") && !name.EndsWith("_le") && !name.EndsWith("_lt") && name is not ("f16_to_f32" or "f16_to_f64" or "f16_to_f128" or "f32_to_f128" or "f64_to_f128")))
        Assert.That(TestFloatVectors.Lines(function).Select(line => line[..line.IndexOf(' ')]).Distinct(), Is.EquivalentTo(new[] { "rnear_even", "rminMag", "rmin", "rmax", "rnear_maxMag" }), function);
    });
  }

  [TestCaseSource(nameof(Functions))]
  public void ASliceOfTheVectors_Agrees(string function) => Run(function, 251);

  [TestCaseSource(nameof(Functions)), Category("Slow")]
  public void EveryVector_Agrees(string function) => Run(function, 1);

  private static void Run(string function, int stride) {
    var failures = new List<string>();
    var count = 0;
    foreach (var line in TestFloatVectors.Lines(function).Where((_, index) => index % stride == 0)) {
      ++count;
      if (TestFloatVectors.Check(function, line) is { } failure)
        failures.Add(failure);
    }

    Assert.That(count, Is.GreaterThan(0));
    Assert.That(failures, Is.Empty, $"{failures.Count} of {count} lines differ");
  }

}
