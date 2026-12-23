using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>
/// binary128 against GCC's <c>__float128</c> (#384), the second opinion beside TestFloat: 10 000 seeded
/// random operations per operator through <c>tests/fixtures/types/halfquad/quad.c</c>, in the four
/// rounding modes C has. The operators of libgcc's soft-fp compare bits and flags; sqrtq, fmaq,
/// remainderq and llrintq of libquadmath compare bits only, since libquadmath does not raise every
/// flag (its sqrtq is never inexact). A NaN matches any NaN.
/// </summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("ExternalInterop"), Category("Slow"), Platform("Linux")]
[RequiresToolchain("gcc")]
public sealed class QuadGccOracleTests {

  private const int PerOperator = 10_000;

  private static readonly string[] _modes = ["rne", "rtz", "rup", "rdn"];
  private static readonly string[] _flagless = ["rem", "sqrt", "fma", "f128_to_i64"];

  private static readonly BinaryFloatFormat F128 = Binary128Format.Instance;

  private static string? _program;

  private static IEnumerable<string> Operators() => [
    "add", "sub", "mul", "div", "rem", "sqrt", "fma",
    "f128_to_f64", "f128_to_f32", "f128_to_f16", "f64_to_f128", "f32_to_f128", "f16_to_f128",
    "i64_to_f128", "u64_to_f128", "f128_to_i64"
  ];

  [OneTimeSetUp]
  public static void Compile() {
    var folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "quad-oracle");
    Directory.CreateDirectory(folder);
    _program = Path.Combine(folder, "quad");
    var source = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "halfquad", "quad.c");
    var (code, _, error) = Run("gcc", ["-O1", "-frounding-math", "-o", _program, source, "-lquadmath", "-lm"], "", folder);
    Assert.That(code, Is.Zero, error);
  }

  private static (int Code, string Output, string Error) Run(string program, IEnumerable<string> arguments, string input, string folder) {
    var start = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["TMPDIR"] = folder;
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEndAsync();
    process.StandardInput.Write(input);
    process.StandardInput.Close();
    process.WaitForExit();
    return (process.ExitCode, output.Result, error.Result);
  }

  /// <summary>A binary128 operand: mostly random bits around 1, sometimes any exponent, sometimes a special value.</summary>
  private static UInt128 Operand(SeededRandom random) {
    var fraction = new UInt128(random.NextBits(48), random.NextUInt64());
    var sign = random.NextBoolean() ? UInt128.One << 127 : UInt128.Zero;
    switch (random.NextBelow(16)) {
      case 0:
        UInt128[] special = [UInt128.Zero, new(0x7FFF000000000000, 0), new(0x7FFF800000000000, 0), new(0x7FFEFFFFFFFFFFFF, ulong.MaxValue), UInt128.One, new(0x3FFF000000000000, 0), new(0x0000FFFFFFFFFFFF, ulong.MaxValue)];
        return sign | special[random.NextBelow(special.Length)];
      case 1 or 2:
        return sign | ((UInt128)random.NextBits(15) << 112) | fraction;
      case 3:
        return sign | ((UInt128)random.NextBelow(120) << 112) | fraction;
      default:
        return sign | ((UInt128)(0x3FFF - 70 + random.NextBelow(140)) << 112) | fraction;
    }
  }

  private static (UInt128 A, UInt128 B, UInt128 C) Operands(string op, SeededRandom random) {
    var (a, b, c) = (Operand(random), Operand(random), Operand(random));
    switch (op) {
      case "add" or "sub" when random.NextBoolean():
        // Close exponents, so that the difference cancels.
        b = (b & ~(UInt128.MaxValue >> 1 & ~((UInt128.One << 112) - 1))) | (a & (UInt128.MaxValue >> 1 & ~((UInt128.One << 112) - 1)));
        break;
      case "f64_to_f128":
        a = random.NextUInt64();
        break;
      case "f32_to_f128":
        a = random.NextBits(32);
        break;
      case "f16_to_f128":
        a = random.NextBits(16);
        break;
      case "i64_to_f128" or "u64_to_f128":
        a = random.NextUInt64() >> random.NextBelow(64);
        break;
      case "f128_to_i64":
        // Within the range of i64, so that llrintq's result is defined.
        a = (a & ~(((UInt128)0x7FFF) << 112)) | ((UInt128)(0x3FFF - 8 + random.NextBelow(70)) << 112);
        break;
    }

    return (a, b, c);
  }

  private static (UInt128 Bits, FloatFlags Flags, IFloatFormat? Format) Model(string op, string mode, UInt128 a, UInt128 b, UInt128 c) {
    RoundingModes.TryParse(mode, out var rounding);
    var context = new FloatContext(rounding);
    FloatResult result;
    switch (op) {
      case "add": result = F128.Add(a, b, context); break;
      case "sub": result = F128.Subtract(a, b, context); break;
      case "mul": result = F128.Multiply(a, b, context); break;
      case "div": result = F128.Divide(a, b, context); break;
      case "rem": result = F128.IeeeRemainder(a, b, context); break;
      case "sqrt": result = F128.SquareRoot(a, context); break;
      case "fma": result = F128.MultiplyAdd(a, b, c, context); break;
      case "i64_to_f128": result = F128.FromInteger((long)(ulong)a, context); break;
      case "u64_to_f128": result = F128.FromInteger((ulong)a, context); break;
      case "f128_to_i64": {
        var integer = F128.ToInteger(a, rounding, out var flags)!.Value;
        return ((UInt128)(ulong)(long)integer, flags, null);
      }
      default: {
        var parts = op.Split("_to_");
        var (from, to) = (FloatFormats.Require(parts[0]), FloatFormats.Require(parts[1]));
        result = FloatConversions.Convert(from, a, to, context);
        return (result.Bits, result.Flags, to);
      }
    }

    return (result.Bits, result.Flags, F128);
  }

  [TestCaseSource(nameof(Operators))]
  public void TheModel_AgreesWithFloat128(string op) {
    var random = new SeededRandom(384 + (ulong)Array.IndexOf(Operators().ToArray(), op));
    var cases = new List<(string Mode, UInt128 A, UInt128 B, UInt128 C)>();
    var input = new StringBuilder();
    for (var index = 0; index < PerOperator; ++index) {
      var mode = _modes[index % _modes.Length];
      var (a, b, c) = Operands(op, random);
      cases.Add((mode, a, b, c));
      input.Append(CultureInfo.InvariantCulture, $"{op} {mode} {a:x32} {b:x32} {c:x32}\n");
    }

    var (code, output, error) = Run(_program!, [], input.ToString(), Path.GetDirectoryName(_program)!);
    Assert.That(code, Is.Zero, error);
    var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    Assert.That(lines, Has.Length.EqualTo(PerOperator));

    var failures = new List<string>();
    var compareFlags = !_flagless.Contains(op);
    for (var index = 0; index < PerOperator; ++index) {
      var (mode, a, b, c) = cases[index];
      var fields = lines[index].Split(' ');
      var gccBits = UInt128.Parse(fields[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      var gccFlags = (FloatFlags)int.Parse(fields[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      var (bits, flags, format) = Model(op, mode, a, b, c);
      var same = bits == gccBits || (format is not null && format.Decode(bits).IsNaN && format.Decode(gccBits).IsNaN);
      if (!same || (compareFlags && flags != gccFlags))
        failures.Add($"{op} {mode} {a:X32} {b:X32} {c:X32}: gcc {gccBits:X32} {gccFlags}, model {bits:X32} {flags}");
    }

    TestContext.Out.WriteLine($"{op}: {PerOperator} operations, {failures.Count} mismatches");
    Assert.That(failures, Is.Empty, string.Join('\n', failures.Take(20)));
  }

}
