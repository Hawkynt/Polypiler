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
using Polypiler.Core.Types.Decimal;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Types;

/// <summary>
/// The .NET decimal <c>netdec</c> (#897) against the .NET runtime: the hand-picked and listed cases of
/// tests/fixtures/types/netdecimal/vectors.tsv, which Vectors.cs recorded, and its 100 000 cases drawn
/// from the seed 211, compared both with System.Decimal of the runtime the tests run on and with the
/// recorded digest. System.Decimal appears only here, as the oracle; the format computes on integers.
/// </summary>
[TestFixture]
public sealed class NetDecimalTests {

  private const ulong Seed = 211;
  private const int Count = 100_000;

  private static readonly NetDecimalFormat Format = NetDecimalFormat.Instance;
  private static readonly FloatContext Even = new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee);

  private static string VectorsPath => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "netdecimal", "vectors.tsv");

  private static UInt128 Bits(decimal value) {
    var words = decimal.GetBits(value);
    return ((UInt128)(uint)words[3] << 96) | ((UInt128)(uint)words[2] << 64) | ((UInt128)(uint)words[1] << 32) | (uint)words[0];
  }

  private static UInt128 Hex(string text) => UInt128.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static string Text(FloatResult result) => result.Trapped ? result.Trap! : $"{result.Bits:X32}";

  private static string Text(FloatOutcome outcome, string format) => outcome.Trap ?? ((ulong)outcome.Value.Bits).ToString(format, CultureInfo.InvariantCulture);

  private static FloatOutcome Run(string operation, string type, UInt128 bits) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), [new FloatValue(type, bits)]);

  /// <summary>Polypiler's result of a case of the vector file, in the file's spelling.</summary>
  private static string Actual(string op, string[] operands) {
    var a = Hex(operands[0]);
    switch (op) {
      case "add":
        return Text(Format.Add(a, Hex(operands[1]), Even));
      case "sub":
        return Text(Format.Subtract(a, Hex(operands[1]), Even));
      case "mul":
        return Text(Format.Multiply(a, Hex(operands[1]), Even));
      case "div":
        return Text(Format.Divide(a, Hex(operands[1]), Even));
      case "rem":
        return Text(Format.Remainder(a, Hex(operands[1]), Even));
      case "neg":
        return $"{Format.Negate(a):X32}";
      case "cmp":
        return Format.Compare(a, Hex(operands[1]), out _) switch { FloatOrdering.Less => "-1", FloatOrdering.Greater => "1", _ => "0" };
      case "to-i32":
        return Text(Run("FloatToInt.i32[rtz, trap Overflow]", "netdec", a), "X8");
      case "to-i64":
        return Text(Run("FloatToInt.i64[rtz, trap Overflow]", "netdec", a), "X16");
      case "to-u64":
        return Text(Run("FloatToInt.u64[rtz, trap Overflow]", "netdec", a), "X16");
      case "from-i32" or "from-i64" or "from-u64":
        return $"{Run("IntToFloat.netdec[rne]", op[5..], a).Value.Bits:X32}";
      case "to-f32":
        return Text(Run("FloatConvert.f32[rne]", "netdec", a), "X8");
      case "to-f64":
        return Text(Run("FloatConvert.f64[rne]", "netdec", a), "X16");
      case "from-f32":
        return Run("FloatConvert.netdec[rne]", "f32", a) is var single && single.Trap is { } trap ? trap : $"{single.Value.Bits:X32}";
      default:
        return Run("FloatConvert.netdec[rne]", "f64", a) is var wide && wide.Trap is { } failure ? failure : $"{wide.Value.Bits:X32}";
    }
  }

  private static IEnumerable<string[]> Rows() => File.ReadLines(VectorsPath).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  [Test]
  public void TheRecordedCases_Agree() {
    var rows = Rows().Where(row => row[0] != "digest").ToList();
    var mismatches = rows.Where(row => Actual(row[0], row[1..^1]) != row[^1]).Select(row => $"{string.Join(" ", row)} but {Actual(row[0], row[1..^1])}").ToList();
    Assert.That(rows, Has.Count.EqualTo(400 + 256));
    Assert.That(mismatches, Is.Empty);
  }

  // The cases of Vectors.cs, drawn the same way; the oracle half runs System.Decimal here.
  private static readonly string[] _operations = ["add", "sub", "mul", "div", "rem", "neg", "cmp", "to-i32", "to-i64", "to-u64", "from-i32", "from-i64", "from-u64", "to-f32", "to-f64", "from-f32", "from-f64"];

  private static decimal DrawDecimal(SeededRandom random) {
    var width = (int)(random.NextUInt64() % 97);
    var coefficient = width == 0 ? UInt128.Zero : (((UInt128)random.NextUInt64() << 64) | random.NextUInt64()) >> (128 - width);
    var scale = (byte)(random.NextUInt64() % 29);
    var negative = (random.NextUInt64() & 1) != 0;
    return new decimal((int)(uint)coefficient, (int)(uint)(coefficient >> 32), (int)(uint)(coefficient >> 64), negative, scale);
  }

  private static double DrawDouble(SeededRandom random) {
    var draw = random.NextUInt64();
    if (draw % 32 == 0)
      return ((draw >> 8) % 5) switch { 0 => double.NaN, 1 => double.PositiveInfinity, 2 => -0.0, 3 => double.Epsilon * (draw >> 20), _ => 0.0 };
    var exponent = (int)((draw >> 8) % 221) - 110;
    return BitConverter.UInt64BitsToDouble((draw & 0x8000000000000000UL) | ((ulong)(exponent + 1023) << 52) | (random.NextUInt64() >> 12));
  }

  private static float DrawSingle(SeededRandom random) {
    var draw = random.NextUInt64();
    if (draw % 32 == 0)
      return ((draw >> 8) % 4) switch { 0 => float.NaN, 1 => float.NegativeInfinity, 2 => -0.0f, _ => float.Epsilon * ((draw >> 20) % 1000) };
    var exponent = (int)((draw >> 8) % 211) - 110;
    return BitConverter.UInt32BitsToSingle((uint)(draw >> 63 << 31) | ((uint)(exponent + 127) << 23) | (uint)(random.NextUInt64() >> 41));
  }

  private static string Hex(decimal value) => $"{Bits(value):X32}";

  private static string Guard(Func<string> body) {
    try {
      return body();
    } catch (OverflowException) {
      return "Overflow";
    } catch (DivideByZeroException) {
      return "DivideByZero";
    }
  }

  /// <summary>One case: its operation and operands as the file spells them, and the runtime's result.</summary>
  private static (string Op, string[] Operands, string Expected) Draw(SeededRandom random) {
    var op = _operations[random.NextUInt64() % (ulong)_operations.Length];
    switch (op) {
      case "add" or "sub" or "mul" or "div" or "rem": {
        var (a, b) = (DrawDecimal(random), DrawDecimal(random));
        return (op, [Hex(a), Hex(b)], Guard(() => Hex(op switch { "add" => a + b, "sub" => a - b, "mul" => a * b, "div" => a / b, _ => a % b })));
      }
      case "neg": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], Hex(-a));
      }
      case "cmp": {
        var a = DrawDecimal(random);
        var b = (random.NextUInt64() & 1) == 0 ? DrawDecimal(random) : decimal.Round(a, (int)(random.NextUInt64() % 29));
        return (op, [Hex(a), Hex(b)], a.CompareTo(b).ToString(CultureInfo.InvariantCulture));
      }
      case "to-i32": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], Guard(() => ((uint)(int)a).ToString("X8", CultureInfo.InvariantCulture)));
      }
      case "to-i64": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], Guard(() => ((ulong)(long)a).ToString("X16", CultureInfo.InvariantCulture)));
      }
      case "to-u64": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], Guard(() => ((ulong)a).ToString("X16", CultureInfo.InvariantCulture)));
      }
      case "from-i32": {
        var v = (int)(uint)random.NextUInt64();
        return (op, [$"{(uint)v:X8}"], Hex(v));
      }
      case "from-i64": {
        var v = (long)random.NextUInt64();
        return (op, [$"{(ulong)v:X16}"], Hex(v));
      }
      case "from-u64": {
        var v = random.NextUInt64();
        return (op, [$"{v:X16}"], Hex(v));
      }
      case "to-f32": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], $"{BitConverter.SingleToUInt32Bits((float)a):X8}");
      }
      case "to-f64": {
        var a = DrawDecimal(random);
        return (op, [Hex(a)], $"{BitConverter.DoubleToUInt64Bits((double)a):X16}");
      }
      case "from-f32": {
        var v = DrawSingle(random);
        return (op, [$"{BitConverter.SingleToUInt32Bits(v):X8}"], Guard(() => Hex((decimal)v)));
      }
      default: {
        var v = DrawDouble(random);
        return (op, [$"{BitConverter.DoubleToUInt64Bits(v):X16}"], Guard(() => Hex((decimal)v)));
      }
    }
  }

  [Test, Category("Slow")]
  public void HundredThousandSeededCases_AgreeWithTheRuntime_AndTheRecording() {
    var random = new SeededRandom(Seed);
    var expected = new StringBuilder();
    var mismatches = new List<string>();
    var operations = new Dictionary<string, int>();
    var perOperation = new SortedDictionary<string, StringBuilder>(StringComparer.Ordinal);
    for (var i = 0; i < Count; ++i) {
      var (op, operands, result) = Draw(random);
      var actual = Actual(op, operands);
      var line = $"{op}\t{string.Join("\t", operands)}\t{result}";
      expected.Append(line).Append('\n');
      operations[op] = operations.GetValueOrDefault(op) + 1;
      if (!perOperation.TryGetValue(op, out var lines))
        perOperation[op] = lines = new StringBuilder();
      lines.Append(line).Append('\n');
      if (actual != result && mismatches.Count < 20)
        mismatches.Add($"{line.Replace('\t', ' ')} but {actual}");
    }

    // The digest of each operation's lines names which one a machine computes differently.
    var byOperation = string.Join(" ", perOperation.Select(pair => $"{pair.Key}={Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(pair.Value.ToString())))[..12]}"));
    TestContext.Out.WriteLine(byOperation);
    var digest = Rows().Single(row => row[0] == "digest");
    Assert.Multiple(() => {
      Assert.That(mismatches, Is.Empty);
      Assert.That(operations.Keys, Is.EquivalentTo(_operations), "every operation is drawn");
      Assert.That(int.Parse(digest[1], CultureInfo.InvariantCulture), Is.EqualTo(Count));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(expected.ToString()))), Is.EqualTo(digest[2]), $"the runtime here computes what the recorded one did; per operation: {byOperation}");
    });
  }

  private static UInt128 D(string text) => Format.Parse(text);

  [TestCase("FAdd", "0.1", "0.2", "0.3", 1)]
  [TestCase("FAdd", "1.10", "1.90", "3.00", 2)]
  [TestCase("FMul", "1.5", "1.5", "2.25", 2)]
  [TestCase("FDiv", "1", "8", "0.125", 3)]
  [TestCase("FDiv", "1", "3", "0.3333333333333333333333333333", 28)]
  [TestCase("FSub", "1.00", "1.0", "0.00", 2)]
  [TestCase("FRem", "7.5", "2", "1.5", 1)]
  public void Arithmetic_KeepsTheDotNetScale(string op, string a, string b, string result, int scale) {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"{op}.netdec[rne]"), [new FloatValue("netdec", D(a)), new FloatValue("netdec", D(b))]);
    Assert.That(NetDecimalFormat.Format(outcome.Value.Bits), Is.EqualTo(result));
    Assert.That(NetDecimalFormat.Unpack(outcome.Value.Bits).Scale, Is.EqualTo(scale));
  }

  [Test]
  public void Boundaries_OfTheCoefficient() {
    var max = Bits(decimal.MaxValue);
    Assert.Multiple(() => {
      Assert.That(Format.Add(max, D("1"), Even).Trap, Is.EqualTo("Overflow"));
      Assert.That(Format.Add(max, D("0.4"), Even).Bits, Is.EqualTo(max));
      Assert.That(Format.Add(max, D("0.5"), Even).Trap, Is.EqualTo("Overflow"));
      Assert.That(Format.Add(max, D("1"), new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.TrapWith("Boom"))).Trap, Is.EqualTo("Boom"));
      Assert.That(Format.Add(max, D("1"), new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Saturate)).Bits, Is.EqualTo(max));
    });
  }

  [Test]
  public void NegativeZero_IsAValue_EqualToZero() {
    var negativeZero = Bits(-0.0m);
    var sum = Format.Add(negativeZero, D("0"), Even).Bits;
    Assert.Multiple(() => {
      Assert.That(sum, Is.EqualTo(Bits(-0.0m + 0m)));
      Assert.That(Format.Compare(sum, D("0"), out _), Is.EqualTo(FloatOrdering.Equal));
      Assert.That(Format.ValueEquals(Format.Negate(D("0")), D("0")), Is.True);
      Assert.That(NetDecimalFormat.Format(Format.Negate(D("0.00"))), Is.EqualTo("0.00"));
      Assert.That(Format.Abs(Bits(-1.5m)), Is.EqualTo(Bits(1.5m)));
    });
  }

  [Test]
  public void DivisionByZero_Traps() {
    Assert.Multiple(() => {
      Assert.That(Format.Divide(D("1"), D("0"), Even).Trap, Is.EqualTo("DivideByZero"));
      Assert.That(Format.Remainder(D("1"), D("0.00"), Even).Trap, Is.EqualTo("DivideByZero"));
      Assert.That(FloatEvaluator.Evaluate(FloatOperation.Parse("FDiv.netdec[rne, trap DivideByZero]"), [new FloatValue("netdec", D("1")), new FloatValue("netdec", D("0"))]).Trap, Is.EqualTo("DivideByZero"));
    });
  }

  [TestCase(0u, null)]
  [TestCase(28u, null)]
  [TestCase(29u, "netdec constant has scale 29, allowed 0..28")]
  public void ScaleOfAConstant(uint scale, string? message) {
    var constant = new FloatValue("netdec", ((UInt128)(scale << 16) << 96) | 1);
    var diagnostic = FloatEvaluator.VerifyConstant(constant);
    Assert.That(diagnostic?.Message, Is.EqualTo(message));
    Assert.That(diagnostic?.Code, Is.EqualTo(message is null ? null : "PLY0211"));
  }

  [Test]
  public void ReservedFlagBits_AreRefused_AndTrapAtRunTime() {
    var constant = (UInt128)0x00000001u << 96;
    Assert.Multiple(() => {
      Assert.That(FloatEvaluator.VerifyConstant(new FloatValue("netdec", constant))?.Message, Is.EqualTo("reserved flag bits are set in netdec constant 0x00000001000000000000000000000000"));
      Assert.That(Run("FloatConvert.f64[rne]", "netdec", constant).Trap, Is.EqualTo("InvalidOperation"));
    });
  }

  [TestCase("1e30")]
  [TestCase("nan")]
  [TestCase("inf")]
  public void FloatValuesOutOfRange_TrapOverflow(string value) {
    var bits = FloatLiteral.Encode(value, FloatFormats.Require("f64"));
    Assert.That(Run("FloatConvert.netdec[rne, trap Overflow]", "f64", bits).Trap, Is.EqualTo("Overflow"));
  }

  [Test]
  public void TheLow64BitsConvert_CorrectlyRounded_OnEveryMachine() {
    // 2^63 + 1025 lies above the midpoint of 2^63 and 2^63 + 2048; converting it through a signed
    // long and adding 2^64, as x64 code without AVX-512 does, rounds twice and gives 2^63.
    var value = new NetDecimalFormat.Parts(false, (BigInteger)0x8000000000000401UL, 0);
    Assert.That(NetDecimalConversions.ToDouble(value), Is.EqualTo(9223372036854777856.0));
  }

  [Test]
  public void TheFifteenDigitRule_OfTheRuntime() {
    // 0.1 is not 0.1000000000000000055511151231257827 but 0.1: 15 significant digits, trailing zeros removed.
    // Convert.ToDecimal runs the runtime's conversion; a cast of a literal is folded by the compiler,
    // whose own conversion differs between SDKs.
    Assert.Multiple(() => {
      Assert.That(Run("FloatConvert.netdec[rne]", "f64", BitConverter.DoubleToUInt64Bits(0.1)).Value.Bits, Is.EqualTo(Bits(Convert.ToDecimal(0.1))));
      Assert.That(Run("FloatConvert.netdec[rne]", "f32", BitConverter.SingleToUInt32Bits(0.1f)).Value.Bits, Is.EqualTo(Bits(Convert.ToDecimal(0.1f))));
      Assert.That(Run("FloatConvert.f64[rne]", "netdec", D("0.1")).Value.Bits, Is.EqualTo((UInt128)BitConverter.DoubleToUInt64Bits(0.1)));
    });
  }

  [Test]
  public void OtherDecimalSources_KeepTheirScale_AndBinaryOnesTakeTheSmallestExactScale() {
    Assert.Multiple(() => {
      Assert.That(NetDecimalFormat.Format(D("1.10")), Is.EqualTo("1.10"));
      Assert.That(NetDecimalFormat.Format(D("1e2")), Is.EqualTo("100"));
      Assert.That(NetDecimalFormat.Format(Format.Encode(ExactFloat.Of(false, 3, -3), Even).Bits), Is.EqualTo("0.375"));
      Assert.That(NetDecimalFormat.Format(D("0.00000000000000000000000000001")), Is.EqualTo("0.0000000000000000000000000000"), "beyond scale 28 rounds");
      Assert.That(Format.Encode(FloatLiteral.Parse("1e29"), Even).Trap, Is.EqualTo("Overflow"));
      Assert.That(Format.Decode(D("-1.25")), Is.EqualTo(ExactFloat.Of(true, 125, -2, 10)));
    });
  }

  [Test]
  public void TheRegistry_ResolvesNetdec_WithItsAliases() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.Require("netdec").Family, Is.EqualTo(TypeFamily.DecimalFloat));
      Assert.That(registry.Require("netdec").Compute, Is.EqualTo(ComputeClass.Arithmetic));
      Assert.That(registry.ResolveAlias("csharp", "decimal")?.Id.Spelling, Is.EqualTo("netdec"));
      Assert.That(registry.ResolveAlias("vb", "Decimal")?.Id.Spelling, Is.EqualTo("netdec"));
      Assert.That(registry.RequireConversion(new("f64"), new("netdec")).Exactness, Is.EqualTo(Exactness.Partial));
    });
  }

}
