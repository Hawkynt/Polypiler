using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// O0613 (#4613): a floating-point image of an integer compared with a constant is the integer compared with the place
/// where the comparison changes; the oracle is the interpreter's run of the function as it was.
/// </summary>
[TestFixture]
public sealed class FloatThresholdTests {

  private static readonly int[] _edges = [int.MinValue, int.MinValue + 1, -16777217, -1001, -51, -50, -1, 0, 1, 2, 3, 4, 49, 50, 51, 999, 1000, 16777215, 16777216, 16777217, 16777218, int.MaxValue - 1, int.MaxValue];

  private static OptimizationResult Run(IrModule module, int bits = 64) => Optimizer.Run(module, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0613").ToHashSet(), Target = RuleTarget.Neutral with { FloatThresholdBits = bits }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static bool Floats(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node.Type.IsFloat));

  private static void AssertSame(IrModule before, IrModule after, params object[] arguments)
    => Assert.That(IrInterpreter.Call(after, "F", arguments), Is.EqualTo(IrInterpreter.Call(before, "F", arguments)), string.Join(", ", arguments));

  /// <summary>Every comparison and operation, on either side, rising and falling, for the whole type; each with what it is true for.</summary>
  [TestCase("i * 0.1 < 5", "true for -2147483648 to 49 of")]
  [TestCase("i * 0.1 <= 5", "true for -2147483648 to 50 of")]
  [TestCase("i * 0.1 > 0.3", "true for 3 to 2147483647 of")]
  [TestCase("i * 0.1 >= 0.3", "true for 3 to 2147483647 of")]
  [TestCase("5 > i * 0.1", "true for -2147483648 to 49 of")]
  [TestCase("5 >= 0.1 * i", "true for -2147483648 to 50 of")]
  [TestCase("0.3 < i * 0.1", "true for 3 to 2147483647 of")]
  [TestCase("0.3 <= i * 0.1", "true for 3 to 2147483647 of")]
  [TestCase("i * -0.5 < 2", "true for -3 to 2147483647 of")]
  [TestCase("-(i / 4.0) >= 1.5", "true for -2147483648 to -6 of")]
  [TestCase("10.5 - i > 0", "true for -2147483648 to 10 of")]
  [TestCase("i + 0.5 < 3", "true for -2147483648 to 2 of")]
  [TestCase("0.5 + i - 3 < 0", "true for -2147483648 to 2 of")]
  [TestCase("i * 0.5 == 2", "true for 4 to 4 of")]
  [TestCase("2 == i * 0.5", "true for 4 to 4 of")]
  [TestCase("i * 0.5 != 2", "false for 4 to 4 of")]
  [TestCase("i * 0.5 == 2.25", "true for none of")]
  [TestCase("i * 0.5 != 2.25", "false for none of")]
  [TestCase("(float)i == 16777216f", "true for 16777216 to 16777217 of")]
  [TestCase("(float)i != 16777216f", "false for 16777216 to 16777217 of")]
  [TestCase("(float)i < 16777217f", "true for -2147483648 to 16777215 of")]
  [TestCase("(float)(i * 0.1) < 0.3f", "true for -2147483648 to 2 of")]
  [TestCase("(double)(float)i == 2147483648.0", "true for 2147483584 to 2147483647 of")]
  [TestCase("(double)(float)i != 2147483648.0", "false for 2147483584 to 2147483647 of")]
  [TestCase("(float)i == -2147483648f", "true for -2147483648 to -2147483584 of")]
  [TestCase("(float)i != -2147483648f", "false for -2147483648 to -2147483584 of")]
  [TestCase("i * 1e300 * 1e300 > 1", "true for 1 to 2147483647 of")]
  [TestCase("i * 0.1 < 1e300", "true for -2147483648 to 2147483647 of")]
  [TestCase("i * 0.1 > double.PositiveInfinity", "true for none of")]
  public void AMonotoneImage_IsAnIntegerComparison(string condition, string detail) {
    var before = Import($"bool F(int i) => {condition};");
    var after = Run(before);
    Assert.That((after.Applications.Count, Floats(after.Module)), Is.EqualTo((1, false)), string.Join("; ", after.Notes));
    Assert.That(after.Notes, Has.Some.Contains(detail));
    foreach (var i in _edges.Concat(Enumerable.Range(-60, 120)).Concat(Enumerable.Range(-2147483648, 200)).Concat(Enumerable.Range(2147483400, 247)))
      AssertSame(before, after.Module, i);
  }

  /// <summary>The bounds of the flow decide the ends: a threshold beyond them is a constant.</summary>
  [TestCase("i * 0.1 < 5", "true for 0 to 49 of 0 to 1000")]
  [TestCase("i * 0.1 < 500", "true for 0 to 1000 of 0 to 1000")]
  [TestCase("i * 0.1 < 100", "true for 0 to 999 of 0 to 1000")]
  [TestCase("i * 0.1 < 0", "true for none of 0 to 1000")]
  public void ARange_BoundsTheSearch(string condition, string detail) {
    var before = Import($"bool F(int i) {{ if (i < 0 || i > 1000) return false; return {condition}; }}");
    var after = Run(before);
    Assert.That(after.Notes, Has.Some.Contains(detail));
    foreach (var i in _edges)
      AssertSame(before, after.Module, i);
  }

  [TestCase("uint", "x * 0.1 < 5", 1)]
  [TestCase("long", "x * 0.1 < 5", 1)]
  [TestCase("long", "(double)x == 9007199254740992.0", 1)]
  [TestCase("ulong", "x * 0.5 > 9223372036854775807.0", 1)]
  [TestCase("ulong", "(float)x == 18446744073709551616f", 1)]
  public void OtherIntegers_HaveTheirOwnThresholds(string type, string condition, int applications) {
    var before = Import($"bool F({type} x) => {condition};");
    var after = Run(before);
    Assert.That((after.Applications.Count, Floats(after.Module)), Is.EqualTo((applications, false)), string.Join("; ", after.Notes));
    foreach (var number in new decimal[] { 0, 1, 49, 50, 51, uint.MaxValue, 9007199254740991, 9007199254740992, 9007199254740993, 9007199254740994, long.MaxValue, 18446742974197923839, 18446742974197923840, ulong.MaxValue }) {
      var largest = type switch { "uint" => uint.MaxValue, "long" => long.MaxValue, _ => (decimal)ulong.MaxValue };
      if (number <= largest)
        AssertSame(before, after.Module, type switch { "uint" => (object)(uint)number, "long" => (long)number, _ => (ulong)number });
    }
  }

  /// <summary>What is not monotone, costs nothing or has an effect stays.</summary>
  [TestCase("bool F(int i, double x) => i * x < 5;", "not each monotone")]
  [TestCase("bool F(int i, double x) => (double)i * i < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => 5.0 / i < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => i * 0.0 < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => i * double.PositiveInfinity < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => 0.0 * i < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => i + double.NaN < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => double.NegativeInfinity + i < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => -(i * x) < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => (float)(i * x) < 10;", "not each monotone")]
  [TestCase("bool F(int i, double x) => i < 5.5;", "an exact conversion alone")]
  [TestCase("bool F(int i, double x) => i++ * 0.1 < 1e300;", "may trap or have effects")]
  [TestCase("bool F(int i, double x) => (i / (i + 1)) * 0.1 < 1e300;", "may trap or have effects")]
  [TestCase("bool F(int i, double x) => (float)(i + 1) == 16777216f;", "twice")]
  [TestCase("bool F(int i, double x) => x * 0.1 < 5;", null)]
  [TestCase("bool F(int i, double x) => -x < 5;", null)]
  [TestCase("bool F(int i, double x) => (float)x < 5;", null)]
  [TestCase("bool F(int i, double x) => System.Math.Sqrt(i) < 5;", null)]
  [TestCase("bool F(int i, double x) => i * 0.1 < x;", null)]
  [TestCase("bool F(int i, double x) => i * 0.1 < double.NaN;", null)]
  [TestCase("bool F(int i, double x) => i * 3 < 5;", null)]
  public void AnythingElse_Stays(string source, string? reason) {
    var after = Run(Import(source));
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
  }

  /// <summary>An integer that traps or changes something is evaluated once, where it was.</summary>
  [Test]
  public void AnIntegerWithEffects_IsEvaluatedOnce() {
    var before = Import("int F(int[] a, int i) { var n = a[i++] * 0.1 > 0.3 ? 100 : 200; return n + i; }");
    var after = Run(before);
    Assert.That(after.Applications, Has.Count.EqualTo(1));
    Assert.That((IrInterpreter.Call(after.Module, "F", [new[] { 3, 2 }, 0]), IrInterpreter.Call(after.Module, "F", [new[] { 3, 2 }, 1])), Is.EqualTo((101, 202)));
    Assert.That(() => IrInterpreter.Call(after.Module, "F", [new[] { 3, 2 }, 2]), Throws.InstanceOf<IrTrapException>());
  }

  [TestCase("int", 0, 0)]
  [TestCase("int", 32, 1)]
  [TestCase("long", 32, 0)]
  [TestCase("long", 64, 1)]
  public void AWidth_IsTakenUpToTheOneOfTheTarget(string type, int bits, int applications)
    => Assert.That(Run(Import($"bool F({type} i) => i * 0.1 < 5;"), bits).Applications, Has.Count.EqualTo(applications));

  [Test]
  public void RandomFunctions_KeepTheirResults() => AssertRandom(60);

  [Test, Category("Slow")]
  public void FiveThousandRandomFunctions_KeepTheirResults() => AssertRandom(5_000);

  /// <summary>Chains of one to four operations with constants, compared with the image of a random integer or a number beside it; 32 inputs around the threshold and at the ends.</summary>
  private static void AssertRandom(int functions) {
    var random = new Random(613);
    var rewritten = 0;
    string[] constants = ["0.1", "0.3", "-0.1", "3.0", "-7.5", "1e-9", "1e12", "0.1f", "-2.5f", "16777217.0", "1e300"];
    string[] comparisons = ["<", "<=", ">", ">=", "==", "!="];
    string Pick(IReadOnlyList<string> texts) => texts[random.Next(texts.Count)];
    for (var number = 0; number < functions; ++number) {
      var type = random.Next(3) == 0 ? "float" : "double";
      var image = $"({type})i";
      for (var step = random.Next(1, 5); step > 0; --step)
        image = random.Next(6) switch {
          0 => $"({image} + {Pick(constants)})",
          1 => $"({image} - {Pick(constants)})",
          2 => $"({image} / {Pick(constants)})",
          3 => $"(float)({image})",
          4 => $"({Pick(constants)} - {image})",
          _ => $"({image} * {Pick(constants)})"
        };

      var at = random.Next(3) == 0 ? random.Next(int.MinValue, int.MaxValue) : random.Next(-2000, 2000);
      var value = Convert.ToDouble(IrInterpreter.Call(Import($"double F(int i) => {image};"), "F", [at]), CultureInfo.InvariantCulture);
      if (!double.IsFinite(value))
        continue;

      var source = $"bool F(int i) => {image} {Pick(comparisons)} {value.ToString("E17", CultureInfo.InvariantCulture)};";
      var before = Import(source);
      var after = Run(before);
      rewritten += after.Applications.Count;
      for (var run = 0; run < 32; ++run) {
        var i = run < 16 ? unchecked(at + run - 8) : run - 16 < 8 ? _edges[random.Next(_edges.Length)] : random.Next(int.MinValue, int.MaxValue);
        if (!Equals(IrInterpreter.Call(after.Module, "F", [i]), IrInterpreter.Call(before, "F", [i])))
          Assert.Fail($"{source} differs for {i}");
      }
    }

    Assert.That(rewritten, Is.GreaterThan(functions / 2));
  }

}
