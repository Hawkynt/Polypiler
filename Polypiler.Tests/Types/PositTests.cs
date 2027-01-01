using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.Posit;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Types;

/// <summary>
/// Posits (#898): FrameworkExtensions' pinned decode and encode tables (tests/fixtures/types/posit/*.tsv,
/// from its from-spec oracle) and SoftPosit's arithmetic and f64 conversions (arith.tsv.gz, written by
/// generate_arith.py), with the saturation, NaR, negation and parameter rules of the issue.
/// </summary>
[TestFixture]
public sealed class PositTests {

  private static readonly FloatContext Even = new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee);

  private static string Fixture(string name) => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "posit", name);

  private static PositFormat Width(int bits) => bits switch { 8 => PositFamily.Posit8, 16 => PositFamily.Posit16, _ => PositFamily.Posit32 };

  private static UInt128 Hex(string text) => UInt128.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static FloatOutcome Run(string operation, params FloatValue[] operands) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), operands);

  private static double ToDouble(string type, UInt128 bits) => BitConverter.UInt64BitsToDouble((ulong)Run("FloatConvert.f64[rne]", new FloatValue(type, bits)).Value.Bits);

  private static UInt128 FromDouble(string type, double value) => Run($"FloatConvert.{type}[rne]", new FloatValue("f64", BitConverter.DoubleToUInt64Bits(value))).Value.Bits;

  private static IEnumerable<string[]> Table(string name)
    => File.ReadLines(Fixture(name)).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  [TestCase("posit8", 256)]
  [TestCase("posit16", 4096)]
  [TestCase("posit32", 4096)]
  public void TheGoldenDecodeTable_DecodesExactly(string type, int rows) {
    var table = Table($"{type}.decode.tsv").ToList();
    var mismatches = table.Where(row => !ToDouble(type, Hex(row[0])).Equals(double.Parse(row[1], CultureInfo.InvariantCulture))).Select(row => string.Join(" ", row)).ToList();
    Assert.That(table, Has.Count.EqualTo(rows));
    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>
  /// The table rounds by value, so its points a quarter of the way from 0 to minpos become 0; #898 rounds
  /// a non-zero value never to zero, so those rows expect minpos of their sign instead.
  /// </summary>
  [TestCase("posit8", 765, 2)]
  [TestCase("posit16", 4097, 0)]
  [TestCase("posit32", 4097, 0)]
  public void TheGoldenEncodeTable_EncodesBitIdentically(string type, int rows, int underflowRows) {
    var format = (PositFormat)FloatFormats.Require(type);
    var negativeMinPos = (UInt128.One << format.Bits) - 1;
    var table = Table($"{type}.encode.tsv").ToList();
    var underflows = 0;
    var mismatches = new List<string>();
    foreach (var row in table) {
      var value = double.Parse(row[0], CultureInfo.InvariantCulture);
      var expected = Hex(row[1]);
      if (expected == UInt128.Zero && value != 0) {
        ++underflows;
        expected = value < 0 ? negativeMinPos : PositFormat.MinPos;
      }

      if (FromDouble(type, value) != expected)
        mismatches.Add(string.Join(" ", row));
    }

    Assert.That(table, Has.Count.EqualTo(rows));
    Assert.That(underflows, Is.EqualTo(underflowRows));
    Assert.That(mismatches, Is.Empty);
  }

  private static List<string[]> Arithmetic() {
    using var stream = new GZipStream(File.OpenRead(Fixture("arith.tsv.gz")), CompressionMode.Decompress);
    using var reader = new StreamReader(stream);
    var rows = new List<string[]>();
    while (reader.ReadLine() is { } line)
      if (line.Length > 0 && line[0] != '#')
        rows.Add(line.Split('\t'));
    return rows;
  }

  private static UInt128 Actual(string[] row) {
    var format = Width(int.Parse(row[1], CultureInfo.InvariantCulture));
    return row[0] switch {
      "add" => format.Add(Hex(row[2]), Hex(row[3]), Even).Bits,
      "sub" => format.Subtract(Hex(row[2]), Hex(row[3]), Even).Bits,
      "mul" => format.Multiply(Hex(row[2]), Hex(row[3]), Even).Bits,
      "div" => format.Divide(Hex(row[2]), Hex(row[3]), Even).Bits,
      _ => FloatConversions.Convert(FloatFormats.Require("f64"), Hex(row[2]), format, Even).Bits
    };
  }

  /// <summary>
  /// SoftPosit's conversion of a double to posit16 gives 0 for magnitudes from about 1.5·2^-28 up to
  /// 2^-26, though it saturates below them; #898 rounds a non-zero value never to zero, so such a row
  /// expects the nearest posit, here between minpos and 4·minpos of the sign.
  /// </summary>
  private static bool IsSoftPositUnderflow(string[] row)
    => row[0] == "from-f64" && Hex(row[^1]) == UInt128.Zero && (Hex(row[2]) & ~(UInt128.One << 63)) != UInt128.Zero;

  private static bool Agrees(string[] row) {
    if (!IsSoftPositUnderflow(row))
      return Actual(row) == Hex(row[^1]);

    var type = $"posit{row[1]}";
    var input = BitConverter.UInt64BitsToDouble((ulong)Hex(row[2]));
    var actual = ToDouble(type, Actual(row));
    var minpos = ToDouble(type, PositFormat.MinPos);
    return Math.Sign(actual) == Math.Sign(input) && Math.Abs(actual) >= minpos && Math.Abs(actual) <= 4 * minpos;
  }

  private static void AgreeWithSoftPosit(Func<int, bool> sampled, int? underflowRows) {
    var rows = Arithmetic();
    var mismatches = rows.Where((row, index) => sampled(index) && !Agrees(row)).Take(20).Select(row => $"{string.Join(" ", row)} but {Actual(row):X}").ToList();
    Assert.That(rows, Has.Count.EqualTo(3 * 5 * 10_000));
    if (underflowRows is { } count)
      Assert.That(rows.Count(IsSoftPositUnderflow), Is.EqualTo(count));
    Assert.That(mismatches, Is.Empty);
  }

  [Test]
  public void EveryFiftiethSoftPositCase_Agrees() => AgreeWithSoftPosit(index => index % 50 == 0, null);

  [Test, Category("Slow")]
  public void EverySoftPositCase_Agrees() => AgreeWithSoftPosit(_ => true, 68);

  [TestCase("posit8", 0x40u, 1.0)]
  [TestCase("posit8", 0x60u, 2.0)]
  [TestCase("posit8", 0x7Fu, 64.0)]
  [TestCase("posit8", 0x01u, 0.015625)]
  [TestCase("posit16", 0x4000u, 1.0)]
  [TestCase("posit16", 0x5000u, 2.0)]
  [TestCase("posit16", 0x3000u, 0.5)]
  [TestCase("posit16", 0x7FFFu, 268435456.0)]
  [TestCase("posit16", 0x0001u, 3.725290298461914e-09)]
  [TestCase("posit32", 0x40000000u, 1.0)]
  [TestCase("posit16", 0xC000u, -1.0)]
  public void ReferenceEncodings(string type, uint bits, double value) => Assert.That(ToDouble(type, bits), Is.EqualTo(value));

  [Test]
  public void Results_SaturateAtMaxposAndMinpos() {
    var p = PositFamily.Posit16;
    Assert.Multiple(() => {
      Assert.That(p.Multiply(0x7FFF, 0x7FFF, Even).Bits, Is.EqualTo((UInt128)0x7FFF));
      Assert.That(p.Multiply(0x0001, 0x0001, Even).Bits, Is.EqualTo((UInt128)0x0001), "never zero");
      Assert.That(p.Multiply(0xFFFF, 0x0001, Even).Bits, Is.EqualTo((UInt128)0xFFFF), "-minpos");
      Assert.That(FromDouble("posit16", 1e300), Is.EqualTo((UInt128)0x7FFF));
      Assert.That(FromDouble("posit16", -1e-300), Is.EqualTo((UInt128)0xFFFF));
      Assert.That(p.Subtract(0x4000, 0x4000, Even).Bits, Is.EqualTo(UInt128.Zero), "an exact zero is zero");
    });
  }

  [Test]
  public void NaR_IsTheOnlyExceptionalValue() {
    var p = PositFamily.Posit16;
    Assert.Multiple(() => {
      Assert.That(p.Divide(0x4000, 0x0000, Even).Bits, Is.EqualTo((UInt128)0x8000));
      Assert.That(p.Add(0x8000, 0x4000, Even).Bits, Is.EqualTo((UInt128)0x8000));
      Assert.That(p.Divide(0x0000, 0x0000, Even).Bits, Is.EqualTo((UInt128)0x8000));
      Assert.That(double.IsNaN(ToDouble("posit16", 0x8000)), Is.True);
      Assert.That(FromDouble("posit16", double.NaN), Is.EqualTo((UInt128)0x8000));
      Assert.That(FromDouble("posit16", double.PositiveInfinity), Is.EqualTo((UInt128)0x8000));
      Assert.That(FromDouble("posit16", -0.0), Is.EqualTo(UInt128.Zero), "one zero");
      Assert.That(Run("FCmp.oeq.posit16", new FloatValue("posit16", 0x8000), new FloatValue("posit16", 0x8000)).Value.Bits, Is.EqualTo(UInt128.One));
      Assert.That(Run("FCmp.olt.posit16", new FloatValue("posit16", 0x8000), new FloatValue("posit16", 0xFFFF)).Value.Bits, Is.EqualTo(UInt128.One), "NaR is below every value");
      Assert.That(Run("FCmp.olt.posit16", new FloatValue("posit16", 0xC000), new FloatValue("posit16", 0x3000)).Value.Bits, Is.EqualTo(UInt128.One));
    });
  }

  [Test]
  public void Negation_IsTwosComplement() {
    var p = PositFamily.Posit16;
    Assert.Multiple(() => {
      Assert.That(Run("FNeg.posit16", new FloatValue("posit16", 0x5000)).Value.Bits, Is.EqualTo((UInt128)0xB000));
      Assert.That(p.Negate(0x0000), Is.EqualTo(UInt128.Zero));
      Assert.That(p.Negate(0x8000), Is.EqualTo((UInt128)0x8000));
      Assert.That(p.Abs(0xB000), Is.EqualTo((UInt128)0x5000));
      Assert.That(p.Abs(0x8000), Is.EqualTo((UInt128)0x8000));
    });
  }

  [TestCase("posit<1,0>", 1, 0)]
  [TestCase("posit<65,2>", 65, 2)]
  [TestCase("posit<8,5>", 8, 5)]
  public void InvalidParameters_AreRejected(string spelling, int n, int es) {
    var failure = Assert.Throws<TypeRegistryException>(() => TypeRegistry.CreateDefault().Require(spelling))!;
    Assert.That(failure.Diagnostic.Code, Is.EqualTo("PLY0214"));
    Assert.That(failure.Diagnostic.Message, Is.EqualTo($"invalid posit parameters n={n}, es={es}"));
  }

  [Test]
  public void ParametricPosits_Resolve_AndComputeLikeTheNamedOnes() {
    var registry = TypeRegistry.CreateDefault();
    var p = (PositFormat)FloatFormats.Require("posit<16,1>");
    Assert.Multiple(() => {
      Assert.That(registry.Require("posit<16,1>").Family, Is.EqualTo(TypeFamily.Posit));
      Assert.That(registry.Require("posit<8,2>").StorageBits, Is.EqualTo(8));
      Assert.That(registry.Require("posit<64,3>").AlignmentBits, Is.EqualTo(64));
      Assert.That(p.Add(0x4000, 0x3000, Even), Is.EqualTo(PositFamily.Posit16.Add(0x4000, 0x3000, Even)));
      Assert.That(BitConverter.UInt64BitsToDouble((ulong)FloatConversions.Convert(FloatFormats.Require("posit<2,0>"), 1, FloatFormats.Require("f64"), Even).Bits), Is.EqualTo(1.0));
      Assert.That(FloatFormats.Find("posit<08,1>"), Is.Null, "not canonical");
    });
  }

  [Test]
  public void TheRegistry_NamesTheBitBenchPosits_AndTheirContracts() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      foreach (var (name, bits) in new[] { ("posit8", 8), ("posit16", 16), ("posit32", 32) }) {
        Assert.That(registry.ResolveAlias("bitbench", name)?.Id.Spelling, Is.EqualTo(name));
        Assert.That(registry.Require(name).StorageBits, Is.EqualTo(bits));
        Assert.That(registry.RequireConversion(new(name), new("f64")).Exactness, Is.EqualTo(Exactness.Exact));
      }
    });
  }

  [Test]
  public void Integers_ConvertWithOneRounding() {
    Assert.Multiple(() => {
      Assert.That(Run("IntToFloat.posit32[rne]", FloatValue.OfInteger("i32", 3)).Value.Bits, Is.EqualTo(FromDouble("posit32", 3.0)));
      Assert.That(Run("FloatToInt.i32[rtz, trap Overflow]", new FloatValue("posit32", FromDouble("posit32", -7.75))).Value.Integer(), Is.EqualTo((System.Numerics.BigInteger)(-7)));
      Assert.That(Run("FloatToInt.i32[rtz, trap Overflow]", new FloatValue("posit32", 0x80000000)).Trap, Is.EqualTo("Overflow"));
    });
  }

}
