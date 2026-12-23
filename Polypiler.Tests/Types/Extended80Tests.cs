using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Types;

/// <summary>
/// The x87 double-extended format (#131): Berkeley TestFloat's extF80 vectors (tests/fixtures/types/f80/testfloat),
/// the x87 itself through gcc's long double on 10 000 operations per operator and mode (x87/x87.tsv), PB-Compiler's
/// Extended80 on the value sets of its tests (pb/pb.tsv), the encoding classes and the boundaries of the issue.
/// </summary>
[TestFixture]
public sealed class Extended80Tests {

  private static readonly Extended80Format F80 = Extended80Format.Instance;
  private static readonly IFloatFormat F64 = FloatFormats.Require("f64");
  private static readonly IFloatFormat F32 = FloatFormats.Require("f32");

  private static string Fixtures => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "f80");

  private static UInt128 Hex(string text) => UInt128.Parse(text.StartsWith("0x", StringComparison.Ordinal) ? text[2..] : text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static FloatContext Context(RoundingMode mode) => new(mode, NanPolicy.Propagate, RangePolicy.Ieee);

  private static RoundingMode Mode(string spelling) => RoundingModes.TryParse(spelling, out var mode) ? mode : throw new ArgumentException(spelling);

  private static FloatOutcome Evaluate(string operation, params FloatValue[] operands) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), operands);

  private static FloatValue Value(string literal) => new("f80", FloatLiteral.Encode(literal, F80));

  [TestCase("FDiv.f80[rne]", "1.0", "3.0", "0x3FFDAAAAAAAAAAAAAAAB")]
  [TestCase("FDiv.f80[rtz]", "1.0", "3.0", "0x3FFDAAAAAAAAAAAAAAAA")]
  [TestCase("FDiv.f80[rup]", "1.0", "3.0", "0x3FFDAAAAAAAAAAAAAAAB")]
  [TestCase("FDiv.f80[rdn]", "-1.0", "3.0", "0xBFFDAAAAAAAAAAAAAAAB")]
  [TestCase("FAdd.f80[rne]", "1.0", "1.0", "0x40008000000000000000")]
  [TestCase("FAdd.f80[rne]", "1.0", "2^-60", "0x3FFF8000000000000008")]
  [TestCase("FMul.f80[rne]", "2.0", "3.0", "0x4001C000000000000000")]
  public void Arithmetic_IsCorrectlyRoundedTo64Bits(string operation, string a, string b, string bits)
    => Assert.That(Evaluate(operation, Value(a), Value(b)).Value.Bits, Is.EqualTo(Hex(bits)));

  [Test]
  public void InvalidOperations_GiveTheRealIndefinite() {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("FDiv.f80[rne]"), [Value("0.0"), Value("0.0")], NanPolicy.Canonical);
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo((Hex("0xFFFFC000000000000000"), FloatFlags.Invalid)));
    Assert.That(F80.CanonicalNaN, Is.EqualTo(Extended80Format.RealIndefinite));
    Assert.That(F80.SquareRoot(Value("-1").Bits, Context(RoundingMode.NearestEven)).Bits, Is.EqualTo(Extended80Format.RealIndefinite));
  }

  [TestCase("0x3FFF8000000000000000", EncodingClass.Normal)]
  [TestCase("0x00000000000000000001", EncodingClass.Denormal)]
  [TestCase("0x00008000000000000000", EncodingClass.PseudoDenormal)]
  [TestCase("0x80000000000000000000", EncodingClass.Zero)]
  [TestCase("0xFFFF8000000000000000", EncodingClass.Infinity)]
  [TestCase("0x7FFFC000000000000000", EncodingClass.QuietNaN)]
  [TestCase("0x7FFF8000000000000001", EncodingClass.SignallingNaN)]
  [TestCase("0x3FFF0000000000000001", EncodingClass.Unsupported)]
  [TestCase("0x7FFF0000000000000000", EncodingClass.Unsupported)]
  [TestCase("0x7FFF4000000000000000", EncodingClass.Unsupported)]
  public void Validate_GivesTheClass(string bits, EncodingClass expected) => Assert.That(Extended80Format.Validate(Hex(bits)), Is.EqualTo(expected));

  [TestCase("0x3FFF0000000000000001", "unnormal")]
  [TestCase("0x00010000000000000000", "unnormal")]
  [TestCase("0x7FFF4000000000000000", "pseudo-NaN")]
  [TestCase("0xFFFF0000000000000000", "pseudo-infinity")]
  public void UnsupportedConstants_ArePly0206_AndTrapAtRunTime(string bits, string kind) {
    var diagnostic = FloatEvaluator.VerifyConstant(new FloatValue("f80", Hex(bits)));
    Assert.That(diagnostic?.Code, Is.EqualTo("PLY0206"));
    Assert.That(diagnostic?.Message, Is.EqualTo($"f80 constant {bits} is an unsupported x87 encoding ({kind})"));
    Assert.That(Evaluate("FMul.f80[rne]", new FloatValue("f80", Hex(bits)), Value("1")).Trap, Is.EqualTo("InvalidOperation"));
    Assert.That(Evaluate("FloatConvert.f64[rne]", new FloatValue("f80", Hex(bits))).Trap, Is.EqualTo("InvalidOperation"));
    Assert.That(F80.Decode(Hex(bits)), Is.EqualTo(ExactFloat.NaN(negative: true, signaling: true)), "decoded directly, the real indefinite as a signalling operand");
    Assert.That(F80.Add(Hex(bits), Value("1").Bits, Context(RoundingMode.NearestEven)), Is.EqualTo(new FloatResult(Extended80Format.RealIndefinite, FloatFlags.Invalid)));
  }

  [Test]
  public void ValidConstants_AreAccepted() {
    foreach (var bits in new[] { "0x3FFF8000000000000000", "0x00008000000000000000", "0x7FFF8000000000000001", "0x00000000000000000001" })
      Assert.That(FloatEvaluator.VerifyConstant(new FloatValue("f80", Hex(bits))), Is.Null, bits);
  }

  [Test]
  public void APseudoDenormal_IsNormalized() {
    Assert.That(Evaluate("FMul.f80[rne]", new FloatValue("f80", Hex("0x00008000000000000000")), Value("1.0")).Value.Bits, Is.EqualTo(Hex("0x00018000000000000000")));
    Assert.That(F80.Decode(Hex("0x00008000000000000000")), Is.EqualTo(F80.Decode(Hex("0x00018000000000000000"))));
  }

  [Test]
  public void Boundaries() {
    Assert.Multiple(() => {
      Assert.That(F80.Decode(Hex("0x7FFEFFFFFFFFFFFFFFFF")), Is.EqualTo(ExactFloat.Of(false, ulong.MaxValue, 16383 - 63)));
      Assert.That(F80.Decode(Hex("0x00018000000000000000")), Is.EqualTo(ExactFloat.Of(false, BigInteger.One << 63, -16382 - 63)));
      Assert.That(F80.Decode(Hex("0x00000000000000000001")), Is.EqualTo(ExactFloat.Of(false, BigInteger.One, -16382 - 63)));
      Assert.That(F80.Add(Hex("0x7FFEFFFFFFFFFFFFFFFF"), Hex("0x7FFEFFFFFFFFFFFFFFFF"), Context(RoundingMode.NearestEven)), Is.EqualTo(new FloatResult(Hex("0x7FFF8000000000000000"), FloatFlags.Overflow | FloatFlags.Inexact)));
      Assert.That(F80.Add(Hex("0x7FFEFFFFFFFFFFFFFFFF"), Hex("0x7FFEFFFFFFFFFFFFFFFF"), Context(RoundingMode.TowardZero)).Bits, Is.EqualTo(Hex("0x7FFEFFFFFFFFFFFFFFFF")));
      Assert.That(F80.Divide(Hex("0x00000000000000000001"), Value("2").Bits, Context(RoundingMode.NearestEven)), Is.EqualTo(new FloatResult(UInt128.Zero, FloatFlags.Underflow | FloatFlags.Inexact)));
      Assert.That(F80.Subtract(Hex("0x00018000000000000000"), Hex("0x00000000000000000001"), Context(RoundingMode.NearestEven)), Is.EqualTo(new FloatResult(Hex("0x00007FFFFFFFFFFFFFFF"), FloatFlags.None)), "a denormal result keeps its integer bit clear");
    });
  }

  [Test]
  public void TheLargestU64_ConvertsExactly() {
    var outcome = Evaluate("IntToFloat.f80[rne]", FloatValue.OfInteger("u64", ulong.MaxValue));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo((Hex("0x403EFFFFFFFFFFFFFFFF"), FloatFlags.None)));
    Assert.That(Evaluate("FloatToInt.u64[rtz]", outcome.Value).Value.Integer(), Is.EqualTo((BigInteger)ulong.MaxValue));
    Assert.That(Evaluate("IntToFloat.f64[rne]", FloatValue.OfInteger("u64", ulong.MaxValue)).Flags, Is.EqualTo(FloatFlags.Inexact), "where binary64 rounds");
  }

  [Test]
  public void NarrowingToF64_RoundsOnce() {
    // 1 + 2^-53 + 2^-63: just above the half-way point between 1 and the next double. Rounding to 53 bits
    // in one step goes up; rounding to 64 bits first and then to 53 would land on the tie and go to even.
    var outcome = Evaluate("FloatConvert.f64[rne]", new FloatValue("f80", Hex("0x3FFF8000000000000401")));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo(((UInt128)0x3FF0000000000001UL, FloatFlags.Inexact)));
    Assert.That(Evaluate("FloatConvert.f64[rne]", new FloatValue("f80", Hex("0x3FFF8000000000000400"))).Value.Bits, Is.EqualTo((UInt128)0x3FF0000000000000UL), "the tie itself goes to even");
  }

  [Test]
  public void TheRegistry_ResolvesF80_ItsAliases_AndItsContracts() {
    var registry = TypeRegistry.CreateDefault();
    var f80 = registry.Require("f80");
    Assert.Multiple(() => {
      Assert.That((f80.Family, f80.StorageBits, f80.AlignmentBits, f80.Compute), Is.EqualTo((TypeFamily.BinaryFloat, 80, 16, ComputeClass.Arithmetic)));
      Assert.That(new[] { ("pb", "EXT"), ("pascal", "Extended"), ("c", "x87-long-double") }.Select(alias => registry.RequireAlias(alias.Item1, alias.Item2)), Is.All.SameAs(f80));
      Assert.That(registry.RequireConversion(new("f64"), new("f80")).Exactness, Is.EqualTo(Exactness.Exact));
      Assert.That(registry.RequireConversion(new("f80"), new("f64")).Exactness, Is.EqualTo(Exactness.Rounded));
      Assert.That(registry.RequireConversion(new("f32"), new("f80")).Exactness, Is.EqualTo(Exactness.Exact));
      Assert.That(registry.RequireConversion(new("f80"), new("f32")).Exactness, Is.EqualTo(Exactness.Rounded));
    });
  }

  // ---- Berkeley TestFloat ----

  private static IEnumerable<string[]> Manifest()
    => File.ReadLines(Path.Combine(Fixtures, "testfloat", "manifest.tsv")).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  private static bool IsNaN(IFloatFormat format, UInt128 bits) => format.Decode(bits).IsNaN;

  /// <summary>Whether Polypiler gives a TestFloat case's result and flags; a NaN matches any NaN, as testfloat_ver checks by default.</summary>
  private static bool Agrees(string function, RoundingMode mode, string[] fields) {
    var context = Context(mode);
    UInt128 A(int i) => Hex(fields[i]);
    bool Same(IFloatFormat format, FloatResult actual, string bits, string flags)
      => (IsNaN(format, Hex(bits)) ? IsNaN(format, actual.Bits) : actual.Bits == Hex(bits)) && (int)actual.Flags == int.Parse(flags, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    switch (function) {
      case "extF80_add": return Same(F80, F80.Add(A(0), A(1), context), fields[2], fields[3]);
      case "extF80_sub": return Same(F80, F80.Subtract(A(0), A(1), context), fields[2], fields[3]);
      case "extF80_mul": return Same(F80, F80.Multiply(A(0), A(1), context), fields[2], fields[3]);
      case "extF80_div": return Same(F80, F80.Divide(A(0), A(1), context), fields[2], fields[3]);
      case "extF80_rem": return Same(F80, F80.IeeeRemainder(A(0), A(1), context), fields[2], fields[3]);
      case "extF80_sqrt": return Same(F80, F80.SquareRoot(A(0), context), fields[1], fields[2]);
      case "extF80_to_f32": return Same(F32, FloatConversions.Convert(F80, A(0), F32, context), fields[1], fields[2]);
      case "extF80_to_f64": return Same(F64, FloatConversions.Convert(F80, A(0), F64, context), fields[1], fields[2]);
      case "f32_to_extF80": return Same(F80, FloatConversions.Convert(F32, A(0), F80, context), fields[1], fields[2]);
      case "f64_to_extF80": return Same(F80, FloatConversions.Convert(F64, A(0), F80, context), fields[1], fields[2]);
      case "i32_to_extF80" or "i64_to_extF80" or "ui64_to_extF80": {
        var type = function[..function.IndexOf('_')] switch { "i32" => "i32", "i64" => "i64", _ => "u64" };
        var outcome = Evaluate("IntToFloat.f80[rne]", new FloatValue(type, A(0)));
        return Same(F80, new(outcome.Value.Bits, outcome.Flags), fields[1], fields[2]);
      }
      case "extF80_to_i32" or "extF80_to_i64": {
        var type = function[^3..];
        var outcome = Evaluate($"FloatToInt.{type}[{RoundingModes.Spelling(mode)}]", new FloatValue("f80", A(0)));
        return outcome.Value.Bits == Hex(fields[1]) && (int)outcome.Flags == int.Parse(fields[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      }
      default: {
        var ordering = F80.Compare(A(0), A(1), out var flags);
        var signaling = function is "extF80_le" or "extF80_lt" or "extF80_eq_signaling";
        if (signaling && ordering == FloatOrdering.Unordered)
          flags |= FloatFlags.Invalid;
        var truth = function switch {
          "extF80_eq" or "extF80_eq_signaling" => ordering == FloatOrdering.Equal,
          "extF80_le" or "extF80_le_quiet" => ordering is FloatOrdering.Less or FloatOrdering.Equal,
          _ => ordering == FloatOrdering.Less
        };
        return (truth ? "1" : "0") == fields[2] && (int)flags == int.Parse(fields[3], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      }
    }
  }

  private static RoundingMode ModeOf(string options) => options.Split(' ')[0] switch {
    "-rminMag" => RoundingMode.TowardZero,
    "-rmin" => RoundingMode.Down,
    "-rmax" => RoundingMode.Up,
    "-rnear_maxMag" => RoundingMode.NearestAway,
    _ => RoundingMode.NearestEven
  };

  /// <summary>The cases of a file that disagree, and how many were compared; unsupported operands are counted apart (they trap).</summary>
  private static (List<string> Mismatches, int Compared, int Unsupported) Compare(string function, string options, IEnumerable<string> lines) {
    var mismatches = new List<string>();
    var (compared, unsupported) = (0, 0);
    var mode = ModeOf(options);
    foreach (var line in lines) {
      var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      if (fields.Length == 0)
        continue;
      if (fields.Any(field => field.Length == 20 && Extended80Format.Validate(Hex(field)) == EncodingClass.Unsupported) && function.StartsWith("extF80", StringComparison.Ordinal)) {
        ++unsupported;
        continue;
      }

      ++compared;
      if (!Agrees(function, mode, fields))
        mismatches.Add($"{function} {options}: {line}");
    }

    return (mismatches, compared, unsupported);
  }

  [Test]
  public void TheTestFloatVectors_AgreeBitForBit() {
    var mismatches = new List<string>();
    var compared = 0;
    foreach (var row in Manifest()) {
      var result = Compare(row[1], row[2], File.ReadLines(Path.Combine(Fixtures, "testfloat", row[0])));
      mismatches.AddRange(result.Mismatches);
      compared += result.Compared;
    }

    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {compared}");
    Assert.That(compared, Is.EqualTo(65256));
  }

  /// <summary>
  /// Every case of every row of the manifest, generated afresh: runs when POLYPILER_TESTFLOAT_GEN names a
  /// testfloat_gen binary, and is reported as ignored otherwise.
  /// </summary>
  [Test, Category("Slow")]
  public void EveryTestFloatCase_AgreesBitForBit() {
    var generator = Environment.GetEnvironmentVariable("POLYPILER_TESTFLOAT_GEN");
    if (string.IsNullOrEmpty(generator) || !File.Exists(generator))
      Assert.Ignore("POLYPILER_TESTFLOAT_GEN names no testfloat_gen binary");
    var mismatches = new List<string>();
    var (compared, unsupported) = (0, 0);
    foreach (var row in Manifest()) {
      var start = new ProcessStartInfo(generator!) { RedirectStandardOutput = true, UseShellExecute = false };
      foreach (var argument in new[] { "-level", "1", "-tininessafter" }.Concat(row[2].Split(' ')).Append(row[1]))
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start)!;
      var lines = process.StandardOutput.ReadToEnd().Split('\n');
      process.WaitForExit();
      var result = Compare(row[1], row[2], lines);
      mismatches.AddRange(result.Mismatches);
      (compared, unsupported) = (compared + result.Compared, unsupported + result.Unsupported);
    }

    TestContext.Out.WriteLine($"TestFloat extF80: {compared} cases compared, {mismatches.Count} mismatches, {unsupported} with an unsupported operand");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {compared}");
  }

  // ---- the x87 through gcc ----

  private static readonly string[] _operators = ["add", "sub", "mul", "div", "sqrt", "rem", "to-f64", "to-f32"];
  private static readonly string[] _x87Modes = ["rne", "rtz", "rup", "rdn"];

  /// <summary>An operand as generate/x87.c draws it.</summary>
  private static UInt128 Draw(SeededRandom random) {
    var significand = random.NextUInt64() | 0x8000000000000000UL;
    var r = random.NextUInt64();
    int exponent;
    if ((r & 7) == 0) {
      exponent = (int)((r >> 3) % 0x7FFF);
      if (exponent == 0)
        significand &= 0x7FFFFFFFFFFFFFFFUL;
    } else {
      exponent = 16383 - 64 + (int)((r >> 3) % 129);
    }

    return ((UInt128)((uint)exponent | (uint)((r >> 62) & 1) << 15) << 64) | significand;
  }

  private static IEnumerable<string> X87Results(string op, string mode) {
    var index = Array.IndexOf(_operators, op);
    var random = new SeededRandom(206UL * 64 + (ulong)index * 8 + (ulong)Array.IndexOf(_x87Modes, mode));
    var context = Context(Mode(mode));
    for (var i = 0; i < 10_000; ++i) {
      var a = Draw(random);
      var b = index is <= 3 or 5 ? Draw(random) : UInt128.Zero;
      yield return op switch {
        "add" => F80.Add(a, b, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "sub" => F80.Subtract(a, b, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "mul" => F80.Multiply(a, b, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "div" => F80.Divide(a, b, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "sqrt" => F80.SquareRoot(a, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "rem" => F80.Remainder(a, b, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "to-f64" => ((ulong)FloatConversions.Convert(F80, a, F64, context).Bits).ToString("X16", CultureInfo.InvariantCulture),
        _ => ((uint)FloatConversions.Convert(F80, a, F32, context).Bits).ToString("X8", CultureInfo.InvariantCulture)
      };
    }
  }

  private static IEnumerable<string[]> X87Rows()
    => File.ReadLines(Path.Combine(Fixtures, "x87", "x87.tsv")).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('\t'));

  [Test]
  public void TheListedX87Results_Agree() {
    var rows = X87Rows().Where(row => row[2] != "digest").ToList();
    var mismatches = rows.GroupBy(row => (row[0], row[1]))
      .SelectMany(group => group.Zip(X87Results(group.Key.Item1, group.Key.Item2), (row, actual) => row[3] == actual ? null : $"{string.Join(' ', row)} != {actual}"))
      .Where(mismatch => mismatch is not null).ToList();
    Assert.That(rows, Has.Count.EqualTo(8 * 4 * 32));
    Assert.That(mismatches, Is.Empty);
  }

  [Test, Category("Slow")]
  public void TenThousandOperations_PerOperatorAndMode_AgreeWithTheX87() {
    var digests = X87Rows().Where(row => row[2] == "digest").ToList();
    Assert.That(digests, Has.Count.EqualTo(32));
    Assert.Multiple(() => {
      foreach (var row in digests) {
        var text = new StringBuilder();
        foreach (var result in X87Results(row[0], row[1]))
          text.Append(result).Append('\n');
        Assert.That(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(text.ToString()))), Is.EqualTo(row[3]), $"{row[0]} {row[1]}");
      }
    });
  }

  // ---- PB-Compiler ----

  /// <summary>
  /// The rows where PB-Compiler's Extended80 departs from IEEE 754 and from TestFloat: ToSingle overflows to
  /// infinity whatever the mode, where rounding toward zero (and down for a positive, up for a negative
  /// value) gives the largest finite value (IEEE 754-2019 §7.4); and the sum of two negative zeros, or
  /// −0 − +0, is +0 there where it is −0 (§6.3). Every other row agrees.
  /// </summary>
  private static readonly HashSet<string> _pbDefects = [
    "FloatConvert.f32\trtz\t4149C311E190DD7A8AAA", "FloatConvert.f32\trtz\t43FDAAAAAAAAAAAAA555", "FloatConvert.f32\trtz\tC3FDAAAAAAAAAAAAA555",
    "FloatConvert.f32\trup\tC3FDAAAAAAAAAAAAA555", "FloatConvert.f32\trdn\t4149C311E190DD7A8AAA", "FloatConvert.f32\trdn\t43FDAAAAAAAAAAAAA555",
    "FSub.f80\trne\t80000000000000000000\t00000000000000000000", "FAdd.f80\trne\t80000000000000000000\t80000000000000000000"
  ];

  [Test]
  public void PbCompilersExtended80_Agrees_ExceptWhereItDepartsFromIeee() {
    var mismatches = new List<string>();
    var compared = 0;
    foreach (var line in File.ReadLines(Path.Combine(Fixtures, "pb", "pb.tsv")).Where(line => line.Length > 0 && line[0] != '#')) {
      var row = line.Split('\t');
      var (operation, mode) = (row[0], row[1] == "-" ? RoundingMode.NearestEven : Mode(row[1]));
      var context = Context(mode);
      var actual = operation switch {
        "FloatConvert.f80" => FloatConversions.Convert(row[2].Length == 16 ? F64 : F32, Hex(row[2]), F80, context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "IntToFloat.f80" => F80.FromInteger(BigInteger.Parse(row[2], CultureInfo.InvariantCulture), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FAdd.f80" => F80.Add(Hex(row[2]), Hex(row[3]), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FSub.f80" => F80.Subtract(Hex(row[2]), Hex(row[3]), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FMul.f80" => F80.Multiply(Hex(row[2]), Hex(row[3]), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FDiv.f80" => F80.Divide(Hex(row[2]), Hex(row[3]), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FSqrt.f80" => F80.SquareRoot(Hex(row[2]), context).Bits.ToString("X20", CultureInfo.InvariantCulture),
        "FloatConvert.f64" => ((ulong)FloatConversions.Convert(F80, Hex(row[2]), F64, context).Bits).ToString("X16", CultureInfo.InvariantCulture),
        "FloatConvert.f32" => ((uint)FloatConversions.Convert(F80, Hex(row[2]), F32, context).Bits).ToString("X8", CultureInfo.InvariantCulture),
        "FloatToInt.i64" => FloatConversions.ToInteger(F80.Decode(Hex(row[2])), mode, out _) is { } integer && integer >= long.MinValue && integer <= long.MaxValue ? integer.ToString(CultureInfo.InvariantCulture) : "-",
        _ => F80.Compare(Hex(row[2]), Hex(row[3]), out _) switch {
          FloatOrdering.Less => "-1",
          FloatOrdering.Equal => "0",
          FloatOrdering.Greater => "1",
          _ => "-"
        }
      };
      var expected = operation == "FCmp" && row[4] != "-" ? Math.Sign(int.Parse(row[4], CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture) : row[4];
      ++compared;
      if (actual != expected)
        mismatches.Add(string.Join('\t', row.Take(row[3] == "-" ? 3 : 4)));
    }

    Assert.That(mismatches, Is.EquivalentTo(_pbDefects));
    Assert.That(compared, Is.EqualTo(1118));
  }

}
