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
/// O0625 (#4625): a ring index advances by a comparison where it is known to be below the size; the oracle is the
/// interpreter's run of the function as it was.
/// </summary>
[TestFixture]
public sealed class WrappingCounterTests {

  private static readonly int[] _edges = [int.MinValue, -3, -1, 0, 1, 2, 3, 7, 8, 10, 11, int.MaxValue - 1, int.MaxValue];

  private static OptimizationResult Run(IrModule module, int bits = 64) => Optimizer.Run(module, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0625").ToHashSet(), Target = RuleTarget.Neutral with { WrapByComparisonBits = bits }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static int Remainders(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Count(binary => binary.Op == IrBinaryOp.Remainder);

  private static object? Result(IrModule module, params object[] arguments) {
    try {
      return IrInterpreter.Call(module, "F", arguments);
    } catch (IrTrapException trap) {
      return trap.Message;
    }
  }

  private static void AssertSame(IrModule before, IrModule after, params object[] arguments)
    => Assert.That(Result(after, arguments), Is.EqualTo(Result(before, arguments)), string.Join(", ", arguments));

  /// <summary>Every way the bounds are known: from conditions, from the index's own advances, and for a size that is a constant.</summary>
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (i + 1) % n; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (1 + i) % n; }", 1)]
  [TestCase("uint F(int a, int b) { var i = (uint)a; var n = (uint)b; if (i >= n || n > 1000) return 99; return (i + 1) % n; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n || n > 1000) return -1; return (i + n) % n; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + 3) % 10; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + 10) % 10; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + 0) % 10; }", 1)]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; var s = 0; for (var i = 0; i < c && i < 40; ++i) { h = (h + 1) % n; s = s * 3 + h; } return s; }", 1)]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; var s = 0; for (var i = 0; i < c && i < 40; ++i) { h = (h + 1) % n; if ((i & 2) == 0) h = (h + 1) % n; s = s * 3 + h; } return s; }", 2)]
  [TestCase("int F(int c, int n) { var h = 6; var s = 0; for (var i = 0; i < c && i < 40; ++i) { h = (h + 5) % 7; s = s * 3 + h; } return s; }", 1)]
  [TestCase("int F(int c, int n) { var size = n & 7; if (size == 0) return -1; var h = 0; var s = 0; while (s < c && s < 999) { h = (h + 1) % size; s += h + 1; } return s; }", 1)]
  [TestCase("int F(int a, int n) { if (a < 0 || a >= n) return -1; var h = a; var s = 0; for (var i = 0; i < 30; ++i) { h = (h + 1) % n; s = s * 3 + h; } return s; }", 1)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + 1) % 10; }", 1)]
  public void ARingIndex_AdvancesByAComparison(string source, int applications) {
    var before = Import(source);
    var after = Run(before);
    Assert.That((after.Applications.Count, Remainders(after.Module)), Is.EqualTo((applications, 0)), string.Join("; ", after.Notes));
    foreach (var first in _edges)
      foreach (var second in _edges)
        AssertSame(before, after.Module, first, second);
  }

  /// <summary>What is not known keeps the remainder, each with its reason, and with it the error of a size of 0.</summary>
  [TestCase("int F(int i, int n) => (i + 1) % n;", "the size may be 0 or below")]
  [TestCase("int F(int i, int n) { if (i < 0 || n < 0) return -1; return (i + 1) % n; }", "the size may be 0 or below")]
  [TestCase("int F(int i, int n) { if (n <= 0) return -1; return (i + 1) % n; }", "the index is not known")]
  [TestCase("int F(int i, int n) { if (i < 0 || i > n || n <= 0) return -1; return (i + 1) % n; }", "the index is not known")]
  [TestCase("int F(int i, int n) { if (n <= 0) return -1; i = (i + 1) % n; i = (i + 1) % n; return i; }", "the index is not known")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var s = 0; for (var i = 0; i < 5; ++i) { var a = s & 3; if (a >= n) return s; var h = a; while (h < c) { h = (h + 1) % n; if (++s > 40) return s; } } return s; }", "the index is not known")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 1; h = (h + 1) % n; return h; }", "the index is not known")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; for (var i = 0; i < 3; ++i) { h = (h + 1) % n; ++h; } return h; }", "the index is not known")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; h = (c + 1) % n; h = (h + 1) % n; return h; }", "the index is not known")]
  [TestCase("int F(int c, int n) { var h = 0; var s = 0; for (var i = 1; i < 20; ++i) { var size = ((i * 7) & 15) + 1; h = (h + 1) % size; s = s * 3 + h; } return s; }", "the index is not known")]
  [TestCase("int F(int c, int n) { if (n <= 1) return -1; var h = 0; for (var i = 0; i < 3; ++i) { h = (h + 1) % n; n = 1; } return h; }", "the index is not known")]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + 11) % 10; }", "the step is not known")]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 10) return -1; return (i + n) % 10; }", "the step is not known")]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (i + n) % n; }", "the sum may overflow")]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= 8) return -1; return (i + 1) % 8; }", "power of two")]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (i * 2 + 1) % n; }", null)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (i - 1) % n; }", null)]
  [TestCase("int F(int i, int n) { if (i < 0 || i >= n) return -1; return (i + 1) / n; }", null)]
  public void AnythingElse_Stays(string source, string? reason) {
    var before = Import(source);
    var after = Run(before);
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
    AssertSame(before, after.Module, 10, 10);
    AssertSame(before, after.Module, 0, 0);
  }

  /// <summary>An index a closure or a step inside an expression writes may hold anything.</summary>
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; System.Action set = () => h = c; set(); h = (h + 1) % n; return h; }")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; var s = h++ + h++; h = (h + 1) % n; return h + s; }")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; var h = 0; var s = (h = c) + 1; h = (h + 1) % n; return h + s; }")]
  [TestCase("int F(int c, int n) { if (n <= 0) return -1; int h; h = c; h = (h + 1) % n; return h; }")]
  public void AnIndexWrittenElsewhere_KeepsTheRemainder(string source) => Assert.That(Run(Import(source)).Applications, Is.Empty);

  [TestCase("int", 0, 0)]
  [TestCase("int", 32, 1)]
  [TestCase("long", 32, 0)]
  [TestCase("long", 64, 1)]
  public void AWidth_IsTakenUpToTheOneOfTheTarget(string type, int bits, int applications)
    => Assert.That(Run(Import($"{type} F({type} i, {type} n) {{ if (i < 0 || i >= n) return -1; return (i + 1) % n; }}"), bits).Applications, Has.Count.EqualTo(applications));

  [Test]
  public void RandomFunctions_KeepTheirResults() => AssertRandom(60);

  [Test, Category("Slow")]
  public void FiveThousandRandomFunctions_KeepTheirResults() => AssertRandom(5_000);

  /// <summary>Ring indexes with right and with wrong guards, starts, steps and sizes, advanced a few times; 32 inputs each.</summary>
  private static void AssertRandom(int functions) {
    var random = new Random(625);
    var rewritten = 0;
    string Pick(params string[] texts) => texts[random.Next(texts.Length)];
    for (var number = 0; number < functions; ++number) {
      var size = Pick("n", "n", "7", "100", "m");
      var step = Pick("1", "1", "1", "2", "6", size, "n");
      var guard = Pick("if (n <= 0) return -1;", "if (n < 1 || n > 1000) return -1;", "if (n < 0) return -1;", "if (a < 0 || a >= n || n > 99999) return -1;", "");
      var start = Pick("0", "0", "3", "a");
      var advance = $"h = (h + {step}) % {size};";
      var second = Pick("", advance, $"h = (h + 1) % {size};", "h = 0;", "++h;");
      var source = $"int F(int a, int n) {{ {guard} var m = n & 31; if (m == 0) return -2; var h = {start}; var s = 0; for (var i = 0; i < 9; ++i) {{ {advance} s = s * 31 + h; if ((a & i) == 0) {{ {second} }} }} return s; }}";
      var before = Import(source);
      var after = Run(before);
      rewritten += after.Applications.Count;
      for (var run = 0; run < 32; ++run) {
        object[] arguments = [run < _edges.Length ? _edges[run] : random.Next(-20, 200), run % 3 == 0 ? _edges[random.Next(_edges.Length)] : random.Next(-2, 200)];
        if (!Equals(Result(after.Module, arguments), Result(before, arguments)))
          Assert.Fail($"{source} differs for {string.Join(", ", arguments)}");
      }
    }

    Assert.That(rewritten, Is.GreaterThan(functions / 4));
  }

}
