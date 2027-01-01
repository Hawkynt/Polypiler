using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.Legacy;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Types;

/// <summary>
/// IBM hexadecimal and VAX F floats (#896): the reference encodings of the IBM System/360 Principles of
/// Operation and the VAX Architecture Reference Manual, agreement with FrameworkExtensions' IbmFloat32 and
/// VaxFloat (tests/fixtures/types/legacyfloat/vectors.tsv) on 100 000 seeded inputs per type and
/// direction, the round trip through f64 and the rules for what has no value or no image.
/// </summary>
[TestFixture]
public sealed class LegacyFloatTests {

  private const ulong Seed = 208;
  private const int Count = 100_000;

  private static readonly IFloatFormat Ibm = IbmHexFloatFormat.Instance;
  private static readonly IFloatFormat Vax = VaxFFormat.Instance;
  private static readonly IFloatFormat F64 = FloatFormats.Require("f64");
  private static readonly IFloatFormat F32 = FloatFormats.Require("f32");
  private static readonly FloatContext Nearest = new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee);
  private static readonly FloatContext Clamped = new(RoundingMode.NearestEven, NanPolicy.Propagate, new(RangePolicyKind.Clamp));

  private static string VectorsPath => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "legacyfloat", "vectors.tsv");

  private static FloatOutcome Convert(string operation, string type, UInt128 bits)
    => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [new FloatValue(type, bits)]);

  private static double ToDouble(IFloatFormat format, uint bits) {
    var result = FloatConversions.Convert(format, bits, F64, Nearest);
    Assert.That(result.Flags & ~FloatFlags.Inexact, Is.EqualTo(FloatFlags.None));
    return BitConverter.UInt64BitsToDouble((ulong)result.Bits);
  }

  private static uint FromDouble(IFloatFormat format, double value, FloatContext? context = null)
    => (uint)FloatConversions.Convert(F64, BitConverter.DoubleToUInt64Bits(value), format, context ?? Clamped).Bits;

  [TestCase("ibm32", 0x41100000u, 1.0)]
  [TestCase("ibm32", 0xC276A000u, -118.625)]
  [TestCase("ibm32", 0x40280000u, 0.15625)]
  [TestCase("ibm32", 0x42010000u, 1.0)]
  [TestCase("ibm32", 0x00000000u, 0.0)]
  [TestCase("ibm32", 0x80000000u, 0.0)]
  [TestCase("vaxf", 0x00004080u, 1.0)]
  [TestCase("vaxf", 0x0000C080u, -1.0)]
  [TestCase("vaxf", 0x00000000u, 0.0)]
  [TestCase("vaxf", 0x12340000u, 0.0)]
  public void ReferenceEncodings_DecodeExactly(string type, uint bits, double value) {
    var outcome = Convert("FloatConvert.f64[rne]", type, bits);
    Assert.That(outcome.Flags, Is.EqualTo(FloatFlags.None));
    Assert.That(BitConverter.UInt64BitsToDouble((ulong)outcome.Value.Bits), Is.EqualTo(value));
    Assert.That(double.IsNegative(BitConverter.UInt64BitsToDouble((ulong)outcome.Value.Bits)), Is.EqualTo(value < 0), "neither format has -0");
  }

  [Test]
  public void ReferenceEncodings_Encode() {
    Assert.Multiple(() => {
      Assert.That(FromDouble(Ibm, 1.0), Is.EqualTo(0x41100000u));
      Assert.That(FromDouble(Ibm, -118.625), Is.EqualTo(0xC276A000u));
      Assert.That(FromDouble(Ibm, 0.15625), Is.EqualTo(0x40280000u));
      Assert.That(FromDouble(Vax, 1.0), Is.EqualTo(0x00004080u));
      Assert.That(FromDouble(Ibm, -0.0), Is.Zero, "no -0: a negative zero encodes as zero");
      Assert.That(FromDouble(Vax, -0.0), Is.Zero);
    });
  }

  [Test]
  public void VaxWordOrder_IsThatOfThePdp11() {
    // VAX Architecture Reference Manual: 1.0 is stored as the bytes 80 40 00 00.
    var bits = BitConverter.ToUInt32([0x80, 0x40, 0x00, 0x00]);
    Assert.That(BitConverter.IsLittleEndian, Is.True);
    Assert.That(ToDouble(Vax, bits), Is.EqualTo(1.0));
    Assert.That(ToDouble(Vax, 0x00014080u), Is.EqualTo(1.0 + Math.Pow(2, -23)), "the second word holds the low 16 fraction bits");
    Assert.That(ToDouble(Vax, 0x000040C0u), Is.EqualTo(1.5), "the first word holds the top 7");
  }

  [Test]
  public void UnnormalizedIbmInput_DecodesByTheFormula_AndReencodesNormalized() {
    Assert.That(ToDouble(Ibm, 0x42010000u), Is.EqualTo(1.0));
    Assert.That(FloatConversions.Convert(Ibm, 0x42010000u, Ibm, Clamped).Bits, Is.EqualTo((UInt128)0x41100000u));
    Assert.That(ToDouble(Ibm, 0x00000001u), Is.EqualTo(Math.Pow(2, -24) * Math.Pow(16, -64)), "the smallest unnormalized value");
  }

  [Test]
  public void IbmExtremes_AreExactInF64_AndFollowThePolicyIntoF32() {
    Assert.Multiple(() => {
      Assert.That(ToDouble(Ibm, 0x7FFFFFFFu), Is.EqualTo((1 - Math.Pow(2, -24)) * Math.Pow(2, 252)));
      Assert.That(ToDouble(Ibm, 0x00100000u), Is.EqualTo(Math.Pow(16, -65)));
      Assert.That(Convert("FloatConvert.f32[rne, trap Overflow]", "ibm32", 0x7FFFFFFFu).Trap, Is.EqualTo("Overflow"));
      Assert.That(Convert("FloatConvert.f32[rne, sat]", "ibm32", 0x7FFFFFFFu).Value.Bits, Is.EqualTo((UInt128)BitConverter.SingleToUInt32Bits(float.MaxValue)));
      var tiny = Convert("FloatConvert.f32[rne, trap Overflow]", "ibm32", 0x00100000u);
      Assert.That(tiny.Value.Bits, Is.EqualTo(UInt128.Zero));
      Assert.That(tiny.Flags, Is.EqualTo(FloatFlags.Underflow | FloatFlags.Inexact));
    });
  }

  [Test]
  public void IbmPrecision_Wobbles_With_TheLeadingHexDigit() {
    // A leading hex digit 1 keeps 21 significant bits, a leading F keeps 24: 1 + 2^-21 is a tie between
    // two neighbours 2^-20 apart, 15 + 2^-20 is a neighbour itself.
    Assert.Multiple(() => {
      Assert.That(FromDouble(Ibm, 1 + Math.Pow(2, -20)), Is.EqualTo(0x41100001u));
      Assert.That(FromDouble(Ibm, 1 + Math.Pow(2, -21)), Is.EqualTo(0x41100000u));
      Assert.That(FromDouble(Ibm, 1 + 3 * Math.Pow(2, -21)), Is.EqualTo(0x41100002u));
      Assert.That(FromDouble(Ibm, 15 + Math.Pow(2, -20)), Is.EqualTo(0x41F00001u));
      Assert.That(FromDouble(Ibm, 0.9999999999), Is.EqualTo(0x41100000u), "the carry out of the sixth digit renormalizes");
    });
  }

  [Test]
  public void VaxExtremes() {
    Assert.Multiple(() => {
      Assert.That(ToDouble(Vax, 0x00000080u), Is.EqualTo(Math.Pow(2, -128)));
      Assert.That(ToDouble(Vax, 0xFFFF7FFFu), Is.EqualTo((2 - Math.Pow(2, -23)) * Math.Pow(2, 126)));
      Assert.That(FromDouble(Vax, Math.Pow(2, -128)), Is.EqualTo(0x00000080u));
      Assert.That(FromDouble(Vax, double.MaxValue), Is.EqualTo(0xFFFF7FFFu), "clamp gives the largest finite value");
      Assert.That(FromDouble(Vax, -double.MaxValue), Is.EqualTo(0xFFFFFFFFu));
      var under = FloatConversions.Convert(F64, BitConverter.DoubleToUInt64Bits(Math.Pow(2, -130)), Vax, Clamped);
      Assert.That((under.Bits, under.Flags), Is.EqualTo(((UInt128)0, FloatFlags.Underflow | FloatFlags.Inexact)), "no subnormals");
    });
  }

  [Test]
  public void VaxReservedOperand_TrapsAtRunTime_AndIsRefusedAsAConstant() {
    Assert.Multiple(() => {
      Assert.That(Convert("FloatConvert.f64[rne]", "vaxf", 0x00008000u).Trap, Is.EqualTo("InvalidOperation"));
      Assert.That(Convert("FloatConvert.f32[rne]", "vaxf", 0x1234807Fu).Trap, Is.EqualTo("InvalidOperation"), "any fraction");
      Assert.That(Convert("FloatToInt.i32[rtz]", "vaxf", 0x00008000u).Trap, Is.EqualTo("InvalidOperation"));
      Assert.That(Convert("FloatBits.u32", "vaxf", 0x00008000u).Value.Bits, Is.EqualTo((UInt128)0x8000u), "moving the bits reads no value");
      var diagnostic = FloatEvaluator.VerifyConstant(new FloatValue("vaxf", 0x00008000u));
      Assert.That(diagnostic?.Code, Is.EqualTo("PLY0208"));
      Assert.That(diagnostic?.Message, Is.EqualTo("vaxf constant 0x00008000 is a reserved operand"));
      Assert.That(FloatEvaluator.VerifyConstant(new FloatValue("vaxf", 0x00004080u)), Is.Null);
      Assert.That(FloatEvaluator.VerifyConstant(new FloatValue("ibm32", 0x80000000u)), Is.Null);
      Assert.That(FloatEvaluator.VerifyConstant(new FloatValue("f64", 0)), Is.Null);
    });
  }

  [TestCase("ibm32", "nan")]
  [TestCase("ibm32", "inf")]
  [TestCase("ibm32", "-inf")]
  [TestCase("ibm32", "1e300")]
  [TestCase("vaxf", "nan")]
  [TestCase("vaxf", "-inf")]
  [TestCase("vaxf", "1e39")]
  public void ValuesWithoutAnImage_Trap(string type, string value) {
    var bits = FloatLiteral.Encode(value, F64);
    Assert.That(FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.{type}[rne, trap Overflow]"), [new FloatValue("f64", bits)]).Trap, Is.EqualTo("Overflow"));
    Assert.That(FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.{type}[rne]"), [new FloatValue("f64", bits)]).Trap, Is.EqualTo(value == "nan" ? "InvalidOperation" : "Overflow"), "with no policy written");
  }

  [Test]
  public void Clamp_GivesTheLargestFiniteValue_AndANaNStillTraps() {
    Assert.Multiple(() => {
      Assert.That(Convert("FloatConvert.ibm32[rne, clamp]", "f64", BitConverter.DoubleToUInt64Bits(double.PositiveInfinity)).Value.Bits, Is.EqualTo((UInt128)0x7FFFFFFFu));
      Assert.That(Convert("FloatConvert.ibm32[rne, clamp]", "f64", BitConverter.DoubleToUInt64Bits(-1e300)).Value.Bits, Is.EqualTo((UInt128)0xFFFFFFFFu));
      Assert.That(Convert("FloatConvert.vaxf[rtz, clamp]", "f64", BitConverter.DoubleToUInt64Bits(1e39)).Value.Bits, Is.EqualTo((UInt128)0xFFFF7FFFu));
      Assert.That(Convert("FloatConvert.ibm32[rne, clamp]", "f64", BitConverter.DoubleToUInt64Bits(double.NaN)).Trap, Is.EqualTo("InvalidOperation"));
    });
  }

  [Test]
  public void RoundingModes_AreHonoured() {
    var third = BitConverter.DoubleToUInt64Bits(1.0 / 3);
    Assert.Multiple(() => {
      Assert.That(Convert("FloatConvert.ibm32[rtz, clamp]", "f64", third).Value.Bits, Is.EqualTo((UInt128)0x40555555u));
      Assert.That(Convert("FloatConvert.ibm32[rup, clamp]", "f64", third).Value.Bits, Is.EqualTo((UInt128)0x40555556u));
      Assert.That(Convert("FloatConvert.ibm32[rne, clamp]", "f64", third).Flags, Is.EqualTo(FloatFlags.Inexact));
      Assert.That(Convert("FloatConvert.ibm32[rne, clamp]", "f64", BitConverter.DoubleToUInt64Bits(0.5)).Flags, Is.EqualTo(FloatFlags.None));
    });
  }

  [TestCase("FMul.ibm32")]
  [TestCase("FAdd.vaxf")]
  public void Arithmetic_IsRefused(string operation) {
    var type = operation[(operation.IndexOf('.') + 1)..];
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse(operation), [type, type])?.Code, Is.EqualTo("PLY0203"));
  }

  [Test]
  public void TheRegistry_ResolvesBothTypes_AndTheirContracts() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      foreach (var spelling in new[] { "ibm32", "vaxf" }) {
        var type = registry.Require(spelling);
        Assert.That((type.Family, type.StorageBits, type.Compute), Is.EqualTo((TypeFamily.LegacyFloat, 32, ComputeClass.StorageOnly)), spelling);
      }

      Assert.That(registry.ResolveAlias("bitbench", "ibm hfp")?.Id.Spelling, Is.EqualTo("ibm32"));
      Assert.That(registry.ResolveAlias("bitbench", "vax f")?.Id.Spelling, Is.EqualTo("vaxf"));
      Assert.That(registry.RequireConversion(new("ibm32"), new("f64")).Exactness, Is.EqualTo(Exactness.Exact));
      Assert.That(registry.RequireConversion(new("f64"), new("ibm32")).Exactness, Is.EqualTo(Exactness.Partial));
      Assert.That(registry.RequireConversion(new("vaxf"), new("f64")).Exactness, Is.EqualTo(Exactness.Partial), "the reserved operand has no image");
    });
  }

  private static IEnumerable<string[]> Vectors()
    => File.ReadLines(VectorsPath).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  /// <summary>Polypiler's output for one row of the oracle file, in the oracle's spelling.</summary>
  private static string Actual(string type, string direction, ulong input) {
    var legacy = type == "ibm32" ? Ibm : Vax;
    return direction switch {
      "to-f64" => ((ulong)FloatConversions.Convert(legacy, input, F64, Nearest).Bits).ToString("X16", CultureInfo.InvariantCulture),
      "to-f32" => ((uint)FloatConversions.Convert(legacy, input, F32, Nearest).Bits).ToString("X8", CultureInfo.InvariantCulture),
      "from-f64" => ((uint)FloatConversions.Convert(F64, input, legacy, Clamped).Bits).ToString("X8", CultureInfo.InvariantCulture),
      _ => ((uint)FloatConversions.Convert(F32, input, legacy, Clamped).Bits).ToString("X8", CultureInfo.InvariantCulture)
    };
  }

  [Test]
  public void TheListedOracleRows_Agree() {
    var rows = Vectors().Where(row => row[2] != "digest").ToList();
    var mismatches = rows.Where(row => Actual(row[0], row[1], ulong.Parse(row[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)) != row[3]).Select(row => string.Join(" ", row)).ToList();
    Assert.That(rows, Has.Count.EqualTo(11 + 8 * 64));
    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>The inputs of a direction, drawn as Generate.cs draws them.</summary>
  private static Func<SeededRandom, ulong> Draw(string type, string direction) => direction switch {
    "to-f64" or "to-f32" => random => DrawEncoding(random, type),
    "from-f64" => random => DrawDouble(random, type),
    _ => DrawFiniteSingle
  };

  /// <summary>An encoding of the type, never a VAX reserved operand.</summary>
  private static ulong DrawEncoding(SeededRandom random, string type) {
    while (true) {
      var bits = random.NextUInt64() >> 32;
      if (type == "ibm32" || (bits & 0xFF80) != 0x8000)
        return bits;
    }
  }

  /// <summary>An f64 whose exponent lies around the type's range.</summary>
  private static ulong DrawDouble(SeededRandom random, string type) {
    var (min, max) = type == "ibm32" ? (-260, 250) : (-128, 126);
    var draw = random.NextUInt64();
    var exponent = min + (int)((draw >> 53) % (ulong)(max - min + 1));
    return (draw & 0x8000000000000000UL) | ((ulong)(exponent + 1023) << 52) | (random.NextUInt64() >> 12);
  }

  /// <summary>A finite f32.</summary>
  private static ulong DrawFiniteSingle(SeededRandom random) {
    while (true) {
      var bits = random.NextUInt64() >> 32;
      if ((bits & 0x7F800000) != 0x7F800000)
        return bits;
    }
  }

  private static readonly string[] _directions = ["to-f64", "to-f32", "from-f64", "from-f32"];

  [Category("Slow")]
  [TestCase("ibm32")]
  [TestCase("vaxf")]
  public void HundredThousandSeededInputs_PerDirection_AgreeWithTheOracle(string type) {
    var digests = Vectors().Where(row => row[0] == type && row[2] == "digest").ToDictionary(row => row[1], row => (Count: int.Parse(row[3], CultureInfo.InvariantCulture), Sha: row[4]));
    Assert.Multiple(() => {
      foreach (var direction in _directions) {
        var stream = (ulong)(Array.IndexOf(_directions, direction) + 1 + (type == "ibm32" ? 0 : 4));
        var random = new SeededRandom(Seed * 16 + stream);
        var draw = Draw(type, direction);
        var outputs = new StringBuilder();
        for (var i = 0; i < digests[direction].Count; ++i)
          outputs.Append(Actual(type, direction, draw(random))).Append('\n');
        Assert.That(digests[direction].Count, Is.EqualTo(Count));
        Assert.That(System.Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(outputs.ToString()))), Is.EqualTo(digests[direction].Sha), $"{type} {direction}");
      }
    });
  }

  [Category("Slow")]
  [TestCase("ibm32")]
  [TestCase("vaxf")]
  public void AMillionNormalizedPatterns_RoundTripThroughF64(string type) {
    var format = type == "ibm32" ? Ibm : Vax;
    var random = new SeededRandom(Seed);
    var failures = new List<string>();
    for (var i = 0; i < 1_000_000; ++i) {
      var bits = (uint)(random.NextUInt64() >> 32);
      if (type == "ibm32" && (bits & 0x00F00000) == 0)
        bits |= 0x00100000;
      if (type == "vaxf" && (bits & 0x7F80) == 0)
        bits |= 0x0080;
      var wide = FloatConversions.Convert(format, bits, F64, Nearest);
      var back = FloatConversions.Convert(F64, wide.Bits, format, Clamped);
      if (wide.Flags != FloatFlags.None || back.Flags != FloatFlags.None || back.Bits != bits)
        failures.Add($"{bits:X8} -> {(ulong)wide.Bits:X16} -> {(uint)back.Bits:X8}");
    }

    Assert.That(failures, Is.Empty);
  }

}
