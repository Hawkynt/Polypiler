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
/// O0628 (#4628): a division whose dividend the flow proves a multiple becomes a multiplication by the inverse; the
/// oracle is the interpreter's run of the function as it was.
/// </summary>
[TestFixture]
public sealed class ExactDivisionTests {

  private static readonly int[] _counts = [int.MinValue, -1001, -1000, -7, -1, 0, 1, 2, 3, 7, 999, 1000, 1001, int.MaxValue];

  private static OptimizationResult Run(IrModule module, int bits = 64) => Optimizer.Run(module, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0628").ToHashSet(), Target = RuleTarget.Neutral with { ExactDivisionBits = bits }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static IEnumerable<IrBinary> Divisions(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Where(binary => binary.Op == IrBinaryOp.Divide);

  private static void AssertSame(IrModule before, IrModule after, params object[] arguments)
    => Assert.That(IrInterpreter.Call(after, "F", arguments), Is.EqualTo(IrInterpreter.Call(before, "F", arguments)), string.Join(", ", arguments));

  /// <summary>Both widths and both signs of the dividend and the divisor, the powers of two among them, over multiples alone.</summary>
  [Test]
  public void AMultiple_IsDividedByAProduct([Values(2, 3, 5, 6, 8, 12, 24, 100, -2, -3, -8, -12)] int divisor, [Values("int", "long")] string type) {
    var size = Math.Abs(divisor);
    var before = Import($"{type} F(int n) {{ if (n < -1000 || n > 1000) return -1; {type} bytes = n * ({type}){size}; return bytes / ({divisor}); }}");
    var after = Run(before);
    Assert.That((after.Applications.Count, Divisions(after.Module).Count()), Is.EqualTo((1, 0)), string.Join("; ", after.Notes));
    foreach (var n in _counts)
      AssertSame(before, after.Module, n);
  }

  /// <summary>The ways a multiple comes about: a difference of offsets, a counter that steps by the size, the condition of each kind of loop.</summary>
  [TestCase("int F(int a, int b) { if (a < 0 || a > 1000 || b < 0 || b > 1000) return -1; var start = a * 12; var end = b * 12; return (end - start) / 12; }")]
  [TestCase("int F(int a, int b) { if (a < 0 || a > 1000 || b > 1000) return -1; var s = 0; for (var o = 0; o < a; o += 12) s = s * 3 + o / 12; return s; }")]
  [TestCase("int F(int a, int b) { var s = 0; for (var o = 0; o < 1200 && o / 12 < a; o += 12) ++s; return s; }")]
  [TestCase("int F(int a, int b) { var s = 0; var o = 0; while (o < 1200 && o / 12 < a) { ++s; o += 12; } return s; }")]
  [TestCase("int F(int a, int b) { var s = 0; var o = 0; do { ++s; if (o > 1200) break; o += 12; } while (o / 12 < a); return s; }")]
  [TestCase("int F(int a, int b) { if (a < 0 || a > 1000) return -1; var o = a * 24 + 48; return o / 12; }")]
  public void AProvenMultiple_IsDividedByAProduct(string source) {
    var before = Import(source);
    var after = Run(before);
    Assert.That((after.Applications.Count, Divisions(after.Module).Count()), Is.EqualTo((1, 0)), string.Join("; ", after.Notes));
    foreach (var a in _counts)
      foreach (var b in _counts)
        AssertSame(before, after.Module, a, b);
  }

  /// <summary>What is not proven keeps its division, each with the reason.</summary>
  [TestCase("int F(int n) => n / 12;", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { var bytes = n * 12; return bytes / 12; }", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { if (n < 0 || n > 1000) return 0; var o = n * 12 + 4; return o / 12; }", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { if (n < 0 || n > 1000) return 0; var o = n * 6; return o / 12; }", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { if (n < 0 || n > 1000) return 0; var o = n * 12; return (o += 5) + o / 12; }", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { var o = 0; var s = 0; while (o / 12 < 9) { ++s; if (s > 50) break; if ((n & s) == 0) { o = s; continue; } o = 12; } return s; }", "not known to be a multiple of 12")]
  [TestCase("int F(int n) { var o = 0; var s = 0; do { ++s; if (s > 50) break; if ((n & s) == 0) { o = s; continue; } o = 12; } while (o / 12 < 9); return s; }", "not known to be a multiple of 12")]
  [TestCase("uint F(int n) { if (n < 0 || n > 1000) return 0; var o = (uint)n * 12u; return o / 12u; }", "as cheap")]
  [TestCase("int F(int n) { if (n < 0 || n > 1000) return 0; var o = n * 12; return o / 1 + o / -1; }", null)]
  [TestCase("int F(int n) { if (n < 0 || n > 1000) return 0; var o = n * 12; return o / n; }", null)]
  [TestCase("double F(int n) { var o = n * 12.0; return o / 12.0; }", null)]
  public void AnythingElse_Stays(string source, string? reason) {
    var before = Import(source);
    var after = Run(before);
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
  }

  /// <summary>The counterexample of the issue: without the proof the product would not be the quotient rounded, but another number.</summary>
  [Test]
  public void ANumberThatIsNoMultiple_WouldGiveAnotherNumber() {
    Assert.That(unchecked((uint)((40 >> 2) * -1431655765)), Is.EqualTo(0xAAAAAAAE));
    Assert.That(IrInterpreter.Call(Run(Import("int F(int n) => n / 12;")).Module, "F", [40]), Is.EqualTo(3));
  }

  /// <summary>The width a target takes is the limit, and 0 is none at all.</summary>
  [TestCase("int", 0, 0)]
  [TestCase("int", 32, 1)]
  [TestCase("long", 32, 0)]
  [TestCase("long", 64, 1)]
  public void AWidth_IsTakenUpToTheOneOfTheTarget(string type, int bits, int applications)
    => Assert.That(Run(Import($"{type} F(int n) {{ if (n < 0 || n > 1000) return -1; {type} bytes = n * ({type})12; return bytes / 12; }}"), bits).Applications, Has.Count.EqualTo(applications));

  [Test]
  public void RandomFunctions_KeepTheirResults() => AssertRandom(60);

  [Test, Category("Slow")]
  public void FiveThousandRandomFunctions_KeepTheirResults() => AssertRandom(5_000);

  /// <summary>Offsets built from bounded and unbounded counts, some of them multiples and some not, divided by a constant; 32 inputs each.</summary>
  private static void AssertRandom(int functions) {
    var random = new Random(628);
    var rewritten = 0;
    int[] sizes = [2, 3, 4, 5, 6, 12, 24, 100, 4096];
    for (var number = 0; number < functions; ++number) {
      var size = sizes[random.Next(sizes.Length)];
      var factor = random.Next(4) == 0 ? sizes[random.Next(sizes.Length)] : size * random.Next(1, 4);
      var guard = random.Next(5) == 0 ? "" : $"if (a < {random.Next(-2000, 1)} || a > 2000 || b < {random.Next(-2000, 1)} || b > 2000) return -1; ";
      var second = random.Next(4) switch { 0 => "b", 1 => $"b * {size}", 2 => $"b * {factor}", _ => $"{size * random.Next(-9, 10)}" };
      var body = random.Next(3) switch {
        0 => $"var x = a * {factor}; var y = {second}; return (x {(random.Next(2) == 0 ? "-" : "+")} y) / {(random.Next(4) == 0 ? -size : size)};",
        1 => $"var s = 0; for (var o = {size * random.Next(0, 3)}; o < {size * 40}; o += {factor}) s = s * 31 + (o + b) / {size} + o / {size}; return s;",
        _ => $"var x = a * {factor}; if ((b & 1) == 0) x = x + {second}; return x / {size};"
      };
      var source = $"int F(int a, int b) {{ {guard}{body} }}";
      var before = Import(source);
      var after = Run(before);
      rewritten += after.Applications.Count;
      for (var run = 0; run < 32; ++run) {
        object[] arguments = [run < _counts.Length ? _counts[run] : random.Next(-2100, 2100), run % 4 == 0 ? _counts[random.Next(_counts.Length)] : random.Next(-2100, 2100)];
        if (!Equals(IrInterpreter.Call(after.Module, "F", arguments), IrInterpreter.Call(before, "F", arguments)))
          Assert.Fail($"{source} differs for {string.Join(", ", arguments)}");
      }
    }

    Assert.That(rewritten, Is.GreaterThan(functions / 4));
  }

}
