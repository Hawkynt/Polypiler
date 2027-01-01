using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// O0615 (#4615): a double-precision function between a widening and a rounding is the single-precision one where the bits
/// are the same; the oracle is the interpreter's run of the function as it was.
/// </summary>
[TestFixture]
public sealed class MathCallNarrowingTests {

  /// <summary>Both zeros, subnormal numbers, the ends of the normal ones, halves around 2^23, infinities and a NaN, as bits.</summary>
  private static readonly uint[] _edges = [
    0, 0x80000000, 1, 0x80000001, 0x007FFFFF, 0x00800000, 0x3EFFFFFF, 0x3F000000, 0x3F800000, 0x3F800001, 0xBF000000, 0xBFC00000, 0x40200000, 0x40490FDB,
    0x4AFFFFFF, 0x4B000000, 0xCAFFFFFF, 0x4B800001, 0x7F7FFFFF, 0xFF7FFFFF, 0x7F800000, 0xFF800000, 0x7FC00000
  ];

  private static OptimizationResult Run(IrModule module, bool narrow = true) => Optimizer.Run(module, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0615").ToHashSet(), Target = RuleTarget.Neutral with { NarrowMathCalls = narrow }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static IEnumerable<IrIntrinsic> Calls(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>();

  private static int Bits(IrModule module, float x) => BitConverter.SingleToInt32Bits((float)IrInterpreter.Call(module, "F", [x])!);

  private static void AssertSameBits(IrModule before, IrModule after, int random = 0) {
    var source = new Random(615);
    foreach (var bits in _edges.Concat(Enumerable.Range(0, random).Select(_ => (uint)source.NextInt64(1L << 32)))) {
      var x = BitConverter.UInt32BitsToSingle(bits);
      if (float.IsNaN(x) && bits != 0x7FC00000)
        continue;

      Assert.That(Bits(after, x), Is.EqualTo(Bits(before, x)), $"0x{bits:X8}");
    }
  }

  [TestCase("Math.Sqrt(x)", IrIntrinsicOp.Sqrt)]
  [TestCase("Math.Sqrt(x * x + 1f)", IrIntrinsicOp.Sqrt)]
  [TestCase("Math.Floor(x)", IrIntrinsicOp.Floor)]
  [TestCase("Math.Ceiling(x)", IrIntrinsicOp.Ceiling)]
  [TestCase("Math.Truncate(x)", IrIntrinsicOp.Truncate)]
  [TestCase("Math.Round(x)", IrIntrinsicOp.RoundEven)]
  [TestCase("Math.Abs((double)(x - 1f))", IrIntrinsicOp.Abs)]
  public void AnExactFunction_IsCalledInSinglePrecision(string call, IrIntrinsicOp op) {
    var before = Import($"float F(float x) => (float)System.{call};");
    var after = Run(before);
    Assert.That(after.Applications, Has.Count.EqualTo(1), string.Join("; ", after.Notes));
    Assert.That(Calls(after.Module).Select(node => (node.Op, node.Type)), Is.EqualTo(new[] { (op, IrType.F32) }));
    AssertSameBits(before, after.Module, 2_000);
  }

  [Test]
  public void TheSizeOfAnInteger_IsTakenInSinglePrecision() {
    var before = Import("float F(int x) => (float)System.Math.Abs((double)(float)x);");
    var after = Run(before);
    Assert.That(after.Applications, Has.Count.EqualTo(1));
    foreach (var x in new[] { int.MinValue, -16777217, -1, 0, 1, int.MaxValue })
      Assert.That(IrInterpreter.Call(after.Module, "F", [x]), Is.EqualTo(IrInterpreter.Call(before, "F", [x])));
  }

  /// <summary>What is not exact, is used before it is rounded or is no single-precision number stays; the first two kinds with the reason.</summary>
  [TestCase("(float)Math.Sin(x)", "Sin: not exact")]
  [TestCase("(float)Math.Exp(x)", "Exp: not exact")]
  [TestCase("(float)Math.Cbrt(x)", "Cbrt: not exact")]
  [TestCase("(float)Math.Abs((double)x)", "a signalling NaN would stay one")]
  [TestCase("(float)Math.Abs((double)-x)", "a signalling NaN would stay one")]
  [TestCase("(float)(Math.Sqrt(x) * 2.0)", null)]
  [TestCase("(float)Math.Sqrt(x + 1.0)", null)]
  [TestCase("(float)Math.Sqrt((double)(int)x)", null)]
  [TestCase("(float)Math.Max((double)x, 1.0)", null)]
  [TestCase("MathF.Sqrt(x)", null)]
  [TestCase("(float)(double)x", null)]
  [TestCase("(int)Math.Floor(x)", null)]
  public void AnythingElse_Stays(string value, string? reason) {
    var after = Run(Import($"float F(float x) => {value.Replace("Math", "System.Math", StringComparison.Ordinal)};"));
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
  }

  [Test]
  public void ARootThatStaysADouble_KeepsItsCall() => Assert.That(Run(Import("double F(float x) => System.Math.Sqrt(x);")).Applications, Is.Empty);

  [Test]
  public void ATargetThatDoesNotAsk_KeepsTheCall() => Assert.That(Run(Import("float F(float x) => (float)System.Math.Sqrt(x);"), false).Applications, Is.Empty);

  [Test]
  public void RandomFunctions_KeepTheirResults() => AssertRandom(60);

  [Test, Category("Slow")]
  public void FiveThousandRandomFunctions_KeepTheirResults() => AssertRandom(5_000);

  /// <summary>Nested calls of exact and other functions, rounded here and there, on 32 inputs.</summary>
  private static void AssertRandom(int functions) {
    var random = new Random(615);
    var rewritten = 0;
    string[] calls = ["Sqrt", "Floor", "Ceiling", "Truncate", "Round", "Abs"];
    string Value(int depth) => depth == 0 ? "x" : random.Next(6) switch {
      0 => $"({Value(depth - 1)} * {Value(depth - 1)})",
      1 => $"({Value(depth - 1)} - 1.5f)",
      2 => $"(float)(System.Math.Sqrt({Value(depth - 1)}) * 2.0)",
      _ => $"(float)System.Math.{calls[random.Next(calls.Length)]}((double){Value(depth - 1)})"
    };
    for (var number = 0; number < functions; ++number) {
      var source = $"float F(float x) => {Value(random.Next(1, 5))};";
      var before = Import(source);
      var after = Run(before);
      rewritten += after.Applications.Count;
      for (var run = 0; run < 32; ++run) {
        var x = run < _edges.Length ? BitConverter.UInt32BitsToSingle(_edges[run]) : (float)(random.NextDouble() * 2000 - 1000);
        if (Bits(after.Module, x) != Bits(before, x))
          Assert.Fail($"{source} differs for {x}");
      }
    }

    Assert.That(rewritten, Is.GreaterThan(functions / 2));
  }

}
