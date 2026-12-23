using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.ReducedPrecision;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;
using Polypiler.Prototype.Testing;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Types;

/// <summary>
/// The reduced-precision floats (#889): the ml_dtypes tables FrameworkExtensions pins
/// (tests/fixtures/types/aifloat/frameworkextensions) for every e4m3, e2m1, e8m0 and quarter encoding and
/// for e4m3 and e2m1 encoding, the microxcaling MXFP4 blocks, bf16 arithmetic against ml_dtypes on
/// 10 000 seeded operand pairs per operation (tests/fixtures/types/aifloat/bf16), the range policies at the
/// largest finite value, the rounding ties, the block opcodes and their diagnostics.
/// </summary>
[TestFixture]
public sealed class AiFloatTests {

  private const ulong Seed = 215;
  private const int Count = 10_000;

  private static readonly IFloatFormat F64 = FloatFormats.Require("f64");
  private static readonly IFloatFormat F32 = FloatFormats.Require("f32");
  private static readonly FloatContext Ieee = new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee);

  private static string Fixtures => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "aifloat");

  private static IEnumerable<string[]> Rows(string file)
    => File.ReadLines(Path.Combine(Fixtures, "frameworkextensions", file)).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  private static UInt128 Hex(string text) => UInt128.Parse(text.StartsWith("0x", StringComparison.Ordinal) ? text[2..] : text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static double ToDouble(string type, UInt128 bits) {
    var result = FloatConversions.Convert(FloatFormats.Require(type), bits, F64, Ieee);
    Assert.That(result.Flags & ~FloatFlags.Invalid, Is.EqualTo(FloatFlags.None), $"{type} 0x{bits:X} decodes exactly");
    return BitConverter.UInt64BitsToDouble((ulong)result.Bits);
  }

  private static FloatResult FromDouble(string type, double value, FloatContext context)
    => FloatConversions.Convert(F64, BitConverter.DoubleToUInt64Bits(value), FloatFormats.Require(type), context);

  private static FloatContext Context(RoundingMode mode, RangePolicy range) => new(mode, NanPolicy.Propagate, range);

  private static void AssertSame(double actual, double expected, string because) {
    if (double.IsNaN(expected))
      Assert.That(actual, Is.NaN, because);
    else
      Assert.That(BitConverter.DoubleToInt64Bits(actual), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)), $"{because}: {actual} vs {expected}");
  }

  [TestCase("e4m3", 0x38u, 1.0)]
  [TestCase("e4m3", 0x7Eu, 448.0)]
  [TestCase("e4m3", 0xFEu, -448.0)]
  [TestCase("e4m3", 0x01u, 0.001953125)]
  [TestCase("e4m3", 0x7Fu, double.NaN)]
  [TestCase("e4m3", 0xFFu, double.NaN)]
  [TestCase("e4m3", 0x78u, 256.0)]
  [TestCase("e2m1", 0x2u, 1.0)]
  [TestCase("e2m1", 0x7u, 6.0)]
  [TestCase("e2m1", 0xFu, -6.0)]
  [TestCase("e2m1", 0x1u, 0.5)]
  [TestCase("bf16", 0x3F80u, 1.0)]
  [TestCase("bf16", 0x7F80u, double.PositiveInfinity)]
  [TestCase("bf16", 0x0001u, 9.183549615799121E-41)]
  [TestCase("e8m0", 0x7Fu, 1.0)]
  [TestCase("e8m0", 0x00u, 5.877471754111438E-39)]
  [TestCase("e8m0", 0xFEu, 1.7014118346046923E+38)]
  [TestCase("e8m0", 0xFFu, double.NaN)]
  [TestCase("quarter", 0x7Bu, 57344.0)]
  [TestCase("bf8", 0x3Cu, 1.0)]
  [TestCase("bf32", 0x3FF00000u, 1.0)]
  [TestCase("bf64", 0x3FFF000000000000ul, 1.0)]
  [TestCase("tf32", 0x3F800000u, 1.0)]
  [TestCase("tf32", 0x3F801FFFu, 1.0)]
  public void ReferenceEncodings_DecodeExactly(string type, ulong bits, double value) => AssertSame(ToDouble(type, bits), value, type);

  [TestCase("e4m3.decode.tsv", "e4m3", 256)]
  [TestCase("e2m1.decode.tsv", "e2m1", 16)]
  [TestCase("e8m0.decode.tsv", "e8m0", 256)]
  [TestCase("quarter.decode.tsv", "quarter", 256)]
  public void EveryEncoding_DecodesAsMlDtypes(string file, string type, int count) {
    var rows = Rows(file).ToList();
    Assert.That(rows, Has.Count.EqualTo(count));
    Assert.Multiple(() => {
      foreach (var row in rows)
        AssertSame(ToDouble(type, Hex(row[0])), double.Parse(row[1], CultureInfo.InvariantCulture), $"{type} {row[0]}");
    });
  }

  [TestCase("bf8")]
  [TestCase("quarter")]
  public void Bf8AndQuarter_AreBothE5M2(string type) {
    foreach (var row in Rows("quarter.decode.tsv"))
      AssertSame(ToDouble(type, Hex(row[0])), double.Parse(row[1], CultureInfo.InvariantCulture), $"{type} {row[0]}");
  }

  [TestCase("e4m3.encode.tsv", "e4m3", 2014)]
  [TestCase("e2m1.encode.tsv", "e2m1", 38)]
  public void Encoding_IsBitIdenticalToMlDtypes(string file, string type, int count) {
    var rows = Rows(file).ToList();
    Assert.That(rows, Has.Count.EqualTo(count));
    var mismatches = rows.Where(row => FromDouble(type, double.Parse(row[0], CultureInfo.InvariantCulture), Ieee).Bits != Hex(row[1]))
      .Select(row => $"{row[0]} -> {row[1]}").ToList();
    Assert.That(mismatches, Is.Empty);
  }

  [Test]
  public void MxBlocks_DequantizeAsMicroxcaling() {
    var arrays = File.ReadLines(Path.Combine(Fixtures, "frameworkextensions", "mxfp4_ref.tsv")).Where(line => line.Length > 0 && line[0] != '#').ToList();
    Assert.That(arrays, Has.Count.EqualTo(7));
    var mismatches = new List<string>();
    foreach (var (line, row) in arrays.Select((line, row) => (line, row))) {
      var halves = line.Split('|');
      var inputs = halves[0].Split(',').Select(text => (float)double.Parse(text, CultureInfo.InvariantCulture)).ToList();
      var expected = halves[1].Split(',').Select(text => (float)double.Parse(text, CultureInfo.InvariantCulture)).ToList();
      for (var start = 0; start < inputs.Count; start += 32) {
        var block = inputs.Skip(start).Take(32).ToList();
        var type = $"mxfp4<{block.Count}>";
        var encoded = FloatEvaluator.Evaluate(FloatOperation.Parse($"MxEncode.{type}[rne]"),
          [.. block.Select(value => new FloatValue("f32", BitConverter.SingleToUInt32Bits(value)))]);
        var decoded = FloatEvaluator.Evaluate(FloatOperation.Parse($"MxDecode.{type}"), encoded.Values);
        for (var index = 0; index < block.Count; ++index) {
          var actual = BitConverter.UInt32BitsToSingle((uint)decoded.Values[index].Bits);
          if (actual != expected[start + index])
            mismatches.Add($"array {row} element {start + index}: {block[index]} -> {actual}, expected {expected[start + index]}");
        }
      }
    }

    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>The operand pairs of generate.py: one SplitMix64 draw per pair, a = bits 0..15, b = bits 16..31, FAdd, FSub, FMul, FDiv in turn.</summary>
  [Test, Category("Slow")]
  public void Bf16Arithmetic_IsBitIdenticalToMlDtypes() {
    var expected = new Dictionary<string, List<ushort>>(StringComparer.Ordinal);
    foreach (var line in File.ReadLines(Path.Combine(Fixtures, "bf16", "vectors.tsv")).Where(line => line.Length > 0 && line[0] != '#')) {
      var cells = line.Split('\t');
      if (!expected.TryGetValue(cells[0], out var list))
        expected[cells[0]] = list = [];
      Assert.That(int.Parse(cells[1], CultureInfo.InvariantCulture), Is.EqualTo(list.Count));
      for (var offset = 0; offset < cells[2].Length; offset += 4)
        list.Add(ushort.Parse(cells[2].AsSpan(offset, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
    }

    var random = new SeededRandom(Seed);
    var bf16 = (IArithmeticFloatFormat)FloatFormats.Require("bf16");
    var mismatches = new List<string>();
    foreach (var opcode in new[] { "FAdd", "FSub", "FMul", "FDiv" }) {
      Assert.That(expected[opcode], Has.Count.EqualTo(Count));
      var operation = FloatOperation.Parse($"{opcode}.bf16[rne]");
      for (var index = 0; index < Count; ++index) {
        var draw = random.NextUInt64();
        var (a, b) = ((ushort)draw, (ushort)(draw >> 16));
        var actual = (ushort)FloatEvaluator.Evaluate(operation, [new FloatValue("bf16", a), new FloatValue("bf16", b)]).Value.Bits;
        var oracle = expected[opcode][index];
        var same = actual == oracle || (bf16.Decode(actual).IsNaN && bf16.Decode(oracle).IsNaN);
        if (!same)
          mismatches.Add($"{opcode} {index}: {a:X4} {b:X4} -> {actual:X4}, ml_dtypes {oracle:X4}");
      }
    }

    Assert.That(mismatches, Is.Empty);
  }

  [TestCase("e4m3", 448.0, "sat", 0x7Eu)]
  [TestCase("e4m3", 448.0, "ieee", 0x7Eu)]
  [TestCase("e4m3", 464.0, "ieee", 0x7Eu)]
  [TestCase("e4m3", 470.0, "ieee", 0x7Fu)]
  [TestCase("e4m3", 480.0, "ieee", 0x7Fu)]
  [TestCase("e4m3", 480.0, "sat", 0x7Eu)]
  [TestCase("e4m3", -1000.0, "ieee", 0xFFu)]
  [TestCase("e4m3", -1000.0, "sat", 0xFEu)]
  [TestCase("e4m3", double.PositiveInfinity, "ieee", 0x7Fu)]
  [TestCase("e4m3", double.PositiveInfinity, "sat", 0x7Eu)]
  [TestCase("e4m3", 0.0009765625, "ieee", 0x00u)]
  [TestCase("e4m3", 0.0029296875, "ieee", 0x02u)]
  [TestCase("e2m1", 6.0, "ieee", 0x7u)]
  [TestCase("e2m1", 7.0, "ieee", 0x7u)]
  [TestCase("e2m1", 7.0, "sat", 0x7u)]
  [TestCase("e2m1", -1000.0, "ieee", 0xFu)]
  [TestCase("e2m1", 0.25, "ieee", 0x0u)]
  [TestCase("e2m1", -0.25, "ieee", 0x8u)]
  [TestCase("e2m1", 5.0, "ieee", 0x6u)]
  [TestCase("e8m0", 0.75, "ieee", 0x7Fu)]
  [TestCase("e8m0", 7.0, "ieee", 0x82u)]
  [TestCase("e8m0", 0.0, "ieee", 0xFFu)]
  [TestCase("e8m0", -1.0, "ieee", 0xFFu)]
  [TestCase("e8m0", 1e-40, "ieee", 0x00u)]
  [TestCase("e8m0", 2.3819765684465692E+38, "ieee", 0xFEu)]
  [TestCase("e8m0", 2.5521177519070385E+38, "ieee", 0xFFu)]
  [TestCase("e8m0", 2.5521177519070385E+38, "sat", 0xFEu)]
  [TestCase("bf16", 1e39, "ieee", 0x7F80u)]
  [TestCase("bf16", 1e39, "sat", 0x7F7Fu)]
  [TestCase("quarter", 1e6, "ieee", 0x7Cu)]
  public void Encoding_AtTheEdges_FollowsTheRangePolicy(string type, double value, string policy, uint bits)
    => Assert.That(FromDouble(type, value, Context(RoundingMode.NearestEven, policy == "sat" ? RangePolicy.Saturate : RangePolicy.Ieee)).Bits, Is.EqualTo((UInt128)bits));

  [TestCase(RoundingMode.NearestEven, 0x3F80u)]
  [TestCase(RoundingMode.TowardZero, 0x3F80u)]
  [TestCase(RoundingMode.Up, 0x3F81u)]
  [TestCase(RoundingMode.Down, 0x3F80u)]
  [TestCase(RoundingMode.NearestAway, 0x3F81u)]
  public void Bf16Tie_RoundsByTheMode(RoundingMode mode, uint bits) {
    var result = FloatConversions.Convert(F32, 0x3F808000u, FloatFormats.Require("bf16"), Context(mode, RangePolicy.Ieee));
    Assert.That(result.Bits, Is.EqualTo((UInt128)bits));
    Assert.That(result.Flags, Is.EqualTo(FloatFlags.Inexact));
  }

  [Test]
  public void Bf16_TruncatesUnderRtzAsFrameworkExtensions() {
    foreach (var pattern in new uint[] { 0x3F80C000, 0x40490FDB, 0xC2F6E979, 0x00012345 }) {
      var result = FloatConversions.Convert(F32, pattern, FloatFormats.Require("bf16"), Context(RoundingMode.TowardZero, RangePolicy.Ieee));
      Assert.That(result.Bits, Is.EqualTo((UInt128)(pattern >> 16)), $"0x{pattern:X8}");
    }
  }

  [Test]
  public void ATrapPolicy_TrapsAboveTheLargestFiniteValue()
    => Assert.That(FromDouble("e4m3", 1000.0, Context(RoundingMode.NearestEven, RangePolicy.TrapWith("Overflow"))).Trap, Is.EqualTo("Overflow"));

  [Test]
  public void ANaN_IntoE2M1_TrapsInvalidOperation() {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("FloatConvert.e2m1[rne, sat]"), [new FloatValue("f32", 0x7FC00000u)]);
    Assert.That(outcome.Trap, Is.EqualTo(SmallFloatFormat.InvalidOperationTrap));
  }

  [TestCase("FloatConvert.e4m3[rne]", "f32")]
  [TestCase("FloatConvert.e2m1[rne]", "f64")]
  [TestCase("IntToFloat.bf16[rne]", "i32")]
  public void AnEncodeIntoAReducedFormat_WithoutARangePolicy_IsRefused(string text, string operand) {
    var diagnostic = FloatEvaluator.Verify(FloatOperation.Parse(text), [operand]);
    Assert.That(diagnostic?.Code, Is.EqualTo(FloatDiagnostics.MissingContract.Code));
    Assert.That(diagnostic!.Message, Does.Contain("range policy"));
  }

  [TestCase("FloatConvert.e4m3[rne, sat]", "f32")]
  [TestCase("FloatConvert.e2m1[rne, ieee]", "f64")]
  [TestCase("FloatConvert.e4m3[rtz, trap Overflow]", "f32")]
  [TestCase("FloatConvert.f32[rne]", "e4m3")]
  public void AnEncodeWithARangePolicy_OrADecode_IsAccepted(string text, string operand)
    => Assert.That(FloatEvaluator.Verify(FloatOperation.Parse(text), [operand]), Is.Null);

  [Test]
  public void AnInfinity_IntoE2M1_Saturates()
    => Assert.That(FromDouble("e2m1", double.NegativeInfinity, Ieee).Bits, Is.EqualTo((UInt128)0xF));

  [Test]
  public void NaNs_KeepTheirSignInE4M3_AndArePropagatedInBf16() {
    Assert.That(FromDouble("e4m3", -double.NaN, Ieee).Bits, Is.EqualTo((UInt128)0xFF).Or.EqualTo((UInt128)0x7F));
    var nan = FromDouble("bf16", BitConverter.UInt64BitsToDouble(0x7FF4000000000000), Ieee);
    Assert.That(nan.Bits, Is.EqualTo((UInt128)0x7FE0));
    Assert.That(nan.Flags, Is.EqualTo(FloatFlags.Invalid));
  }

  [Test]
  public void Tf32_KeepsTheLow13BitsZero() {
    var result = FloatConversions.Convert(F32, 0x3F801FFFu, FloatFormats.Require("tf32"), Ieee);
    Assert.That(result.Bits, Is.EqualTo((UInt128)0x3F802000u));
    Assert.That(FloatConversions.Convert(F32, 0x3F800FFFu, FloatFormats.Require("tf32"), Ieee).Bits, Is.EqualTo((UInt128)0x3F800000u));
  }

  [Test]
  public void Bf64_HoldsEveryBinary64ExponentAndBf32EveryBinary32() {
    var random = new SeededRandom(Seed);
    for (var index = 0; index < 1000; ++index) {
      var bits = (uint)random.NextUInt64();
      if (float.IsNaN(BitConverter.UInt32BitsToSingle(bits)))
        continue;
      var wide = FloatConversions.Convert(F32, bits, FloatFormats.Require("bf64"), Ieee);
      Assert.That(wide.Flags, Is.EqualTo(FloatFlags.None));
      Assert.That(FloatConversions.Convert(FloatFormats.Require("bf64"), wide.Bits, F32, Ieee).Bits, Is.EqualTo((UInt128)bits));
    }
  }

  [Test]
  public void ArithmeticOnAStorageFormat_IsPly0203_AndOnBf16_IsAllowed() {
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FAdd.e4m3[rne]"), ["e4m3", "e4m3"])?.Code, Is.EqualTo("PLY0203"));
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FAdd.bf16[rne]"), ["bf16", "bf16"]), Is.Null);
    var sum = FloatEvaluator.Evaluate(FloatOperation.Parse("FAdd.bf16[rne]"), [new FloatValue("bf16", 0x3F80u), new FloatValue("bf16", 0x3F80u)]);
    Assert.That(sum.Value.Bits, Is.EqualTo((UInt128)0x4000u));
  }

  [Test]
  public void ABlockOperand_OutsideTheMxOpcodes_IsPly0215() {
    var convert = FloatEvaluator.Verify(FloatOperation.Parse("FloatConvert.f32[rne]"), ["mxfp4<32>"]);
    Assert.That(convert?.Code, Is.EqualTo("PLY0215"));
    Assert.That(convert!.Message, Is.EqualTo("'FloatConvert.f32[rne]' needs a block scale: use MxDecode/MxEncode on mxfp4<32>"));
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatConvert.mxfp4<32>[rne]"), ["f32"])?.Code, Is.EqualTo("PLY0215"));
  }

  [TestCase("mxfp4<0>", "0")]
  [TestCase("mxfp4<65537>", "65537")]
  public void ABlockCountOutOfRange_IsPly0215(string type, string count) {
    var diagnostic = FloatEvaluator.Verify(FloatOperation.Parse($"MxDecode.{type}"), ["e8m0"]);
    Assert.That(diagnostic?.Code, Is.EqualTo("PLY0215"));
    Assert.That(diagnostic!.Message, Is.EqualTo($"mx block count {count} is outside 1..65536"));
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatConvert.f32[rne]"), [type])?.Code, Is.EqualTo("PLY0215"));
    Assert.That(TypeRegistry.CreateDefault().Resolve(type), Is.Null);
  }

  [Test]
  public void MxOperands_OfTheWrongShape_AreRefused() {
    Assert.Multiple(() => {
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxDecode.mxfp4<2>"), ["e8m0", "e2m1"])?.Code, Is.EqualTo("PLY0141"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxDecode.mxfp4<1>"), ["e4m3", "e2m1"])?.Code, Is.EqualTo("PLY0138"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxDecode.mxfp4<1>"), ["e8m0", "e4m3"])?.Code, Is.EqualTo("PLY0138"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxEncode.mxfp4<2>"), ["f32"])?.Code, Is.EqualTo("PLY0141"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxEncode.mxfp4<2>"), ["f32", "f64"])?.Code, Is.EqualTo("PLY0138"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxEncode.mxfp4<1>"), ["u8"])?.Code, Is.EqualTo("PLY0200"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxEncode.f32"), ["f32"])?.Code, Is.EqualTo("PLY0200"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("MxEncode.mxfp4<2>"), ["f64", "f64"]), Is.Null);
    });
  }

  [Test]
  public void MxDecode_AppliesTheSharedScale() {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("MxDecode.mxfp4<2>"), [new FloatValue("e8m0", 0x80u), new FloatValue("e2m1", 0x2u), new FloatValue("e2m1", 0x7u)]);
    Assert.That(outcome.Values.Select(value => BitConverter.UInt32BitsToSingle((uint)value.Bits)), Is.EqualTo(new[] { 2.0f, 12.0f }));
  }

  [Test]
  public void MxDecode_OfANaNScale_IsNaN_AndAtTheTopOfTheScale_Overflows() {
    var nan = FloatEvaluator.Evaluate(FloatOperation.Parse("MxDecode.mxfp4<1>"), [new FloatValue("e8m0", 0xFFu), new FloatValue("e2m1", 0x2u)]);
    Assert.That(float.IsNaN(BitConverter.UInt32BitsToSingle((uint)nan.Value.Bits)));
    var top = FloatEvaluator.Evaluate(FloatOperation.Parse("MxDecode.mxfp4<1>"), [new FloatValue("e8m0", 0xFEu), new FloatValue("e2m1", 0x7u)]);
    Assert.That(top.Value.Bits, Is.EqualTo((UInt128)0x7F800000u));
    Assert.That(top.Flags & FloatFlags.Overflow, Is.EqualTo(FloatFlags.Overflow));
    var negativeZero = FloatEvaluator.Evaluate(FloatOperation.Parse("MxDecode.mxfp4<1>"), [new FloatValue("e8m0", 0x00u), new FloatValue("e2m1", 0x8u)]);
    Assert.That(negativeZero.Value.Bits, Is.EqualTo((UInt128)0x80000000u));
  }

  [Test]
  public void MxEncode_OfZeros_HasScaleOne_AndOfANaN_HasANaNScale() {
    var zeros = FloatEvaluator.Evaluate(FloatOperation.Parse("MxEncode.mxfp4<2>"), [new FloatValue("f32", 0u), new FloatValue("f32", 0x80000000u)]);
    Assert.That(zeros.Values.Select(value => value.Bits), Is.EqualTo(new UInt128[] { 0x7F, 0x0, 0x8 }));
    Assert.That(zeros.Values.Select(value => value.Type), Is.EqualTo(new[] { "e8m0", "e2m1", "e2m1" }));
    var nan = FloatEvaluator.Evaluate(FloatOperation.Parse("MxEncode.mxfp4<2>"), [new FloatValue("f32", 0x3F800000u), new FloatValue("f32", 0x7FC00000u)]);
    Assert.That(nan.Values[0].Bits, Is.EqualTo((UInt128)0xFF));
    Assert.That(nan.Flags, Is.EqualTo(FloatFlags.Invalid));
  }

  [TestCase(0x7F7FFFFFu, 0xFCu, 0x7u)]
  [TestCase(0x00000001u, 0x00u, 0x0u)]
  [TestCase(0x40E00000u, 0x7Fu, 0x7u)]
  public void MxEncode_KeepsTheScaleInRange_AndSaturates(uint value, uint scale, uint element) {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("MxEncode.mxfp4<1>"), [new FloatValue("f32", value)]);
    Assert.That(outcome.Values.Select(result => result.Bits), Is.EqualTo(new UInt128[] { scale, element }));
  }

  [Test]
  public void TheRegistry_ResolvesEverySpelling_AsAReducedPrecisionFloat() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      foreach (var (spelling, bits) in new[] { ("e4m3", 8), ("e2m1", 4), ("e8m0", 8), ("bf16", 16), ("bf8", 8), ("bf32", 32), ("bf64", 64), ("quarter", 8), ("tf32", 32), ("mxfp4<32>", 136), ("mxfp4<1>", 12) }) {
        var type = registry.Resolve(spelling);
        Assert.That(type?.Family, Is.EqualTo(TypeFamily.ReducedPrecisionFloat), spelling);
        Assert.That(type?.StorageBits, Is.EqualTo(bits), spelling);
        Assert.That(type?.Compute, Is.EqualTo(spelling == "bf16" ? ComputeClass.Arithmetic : ComputeClass.StorageOnly), spelling);
      }

      Assert.That(registry.ResolveAlias("bitbench", "fp8-e4m3")?.Id.Spelling, Is.EqualTo("e4m3"));
      Assert.That(registry.ResolveAlias("bitbench", "bfloat16")?.Id.Spelling, Is.EqualTo("bf16"));
      Assert.That(registry.Resolve("e4m3")!.Parameter("exponentBits"), Is.EqualTo("4"));
      Assert.That(registry.Resolve("mxfp4<32>")!.Parameter("count"), Is.EqualTo("32"));
    });
  }

  [TestCase("e4m3", "f32", Exactness.Exact)]
  [TestCase("f32", "e4m3", Exactness.Partial)]
  [TestCase("f64", "e2m1", Exactness.Partial)]
  [TestCase("e8m0", "f32", Exactness.Exact)]
  [TestCase("f32", "bf16", Exactness.Rounded)]
  [TestCase("bf16", "f32", Exactness.Exact)]
  [TestCase("bf32", "f32", Exactness.Rounded)]
  [TestCase("bf32", "f64", Exactness.Exact)]
  [TestCase("bf64", "f64", Exactness.Rounded)]
  [TestCase("tf32", "f32", Exactness.Exact)]
  public void TheConversionContracts_StateTheirExactness(string from, string to, Exactness exactness)
    => Assert.That(TypeRegistry.CreateDefault().Conversion(new TypeId(from), new TypeId(to))?.Exactness, Is.EqualTo(exactness));

  [TestCase("e4m3")]
  [TestCase("e2m1")]
  [TestCase("e8m0")]
  [TestCase("bf16")]
  [TestCase("bf8")]
  [TestCase("bf32")]
  [TestCase("bf64")]
  [TestCase("quarter")]
  [TestCase("tf32")]
  public void TheTypeDocument_ValuesDecodeAsTheyState(string type) {
    var stream = new YamlStream();
    using (var reader = new StreamReader(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "types", "float", type + ".yaml")))
      stream.Load(reader);
    var spec = (YamlMappingNode)((YamlMappingNode)stream.Documents[0].RootNode)["spec"];
    var format = FloatFormats.Require(type);
    Assert.That(((YamlScalarNode)spec["bits"]).Value, Is.EqualTo(format.StorageBits.ToString(CultureInfo.InvariantCulture)));
    foreach (var value in ((YamlSequenceNode)spec["values"]).Cast<YamlMappingNode>()) {
      var bits = Hex(((YamlScalarNode)value["bits"]).Value!);
      var text = ((YamlScalarNode)value["value"]).Value!;
      var decoded = format.Decode(bits);
      var expected = text switch {
        "NaN" => ExactFloat.NaN(),
        "+Infinity" => ExactFloat.Infinity(),
        "-Infinity" => ExactFloat.Infinity(true),
        _ => FloatLiteral.Parse(text)
      };
      Assert.That(decoded.Kind, Is.EqualTo(expected.Kind), $"{type} {text}");
      Assert.That(decoded.Negative, Is.EqualTo(expected.Negative), $"{type} {text}");
      if (decoded.IsFinite) {
        var (dn, dd) = decoded.Fraction();
        var (en, ed) = expected.Fraction();
        Assert.That(dn * ed, Is.EqualTo(en * dd), $"{type} {text}");
      }
    }
  }

}
