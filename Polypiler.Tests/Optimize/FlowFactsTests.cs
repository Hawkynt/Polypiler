using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Recognize.Rules;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// What the pass pipeline tells a rule of the values at the place it looks at (#4603): the facts of the analyses at
/// that statement, and nothing where a variable may have changed since.
/// </summary>
[TestFixture]
public sealed class FlowFactsTests {

  /// <summary>Notes the facts of every <c>v ^ 77</c>: the range of v, whether it is a multiple of 12, and whether it is below 50.</summary>
  private sealed class Probe() : ExpressionRule("O9999", "notes the facts of a value") {

    public List<string> Seen { get; } = [];

    protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
      if (expression is not IrBinary { Op: IrBinaryOp.Xor, Right: IrConst { Value: 77 }, Left: var value })
        return null;

      var flow = context.Flow!;
      var range = flow.Range(value) is var (least, greatest) ? string.Create(CultureInfo.InvariantCulture, $"{least}..{greatest}") : "?";
      var below = flow.Decide(new IrBinary(IrBinaryOp.Less, value, new IrConst(value.Type, 50))) switch { true => "below", false => "not below", _ => "?" };
      this.Seen.Add($"{range} {(flow.IsMultiple(value, 12) ? "multiple" : "-")} {below}");
      return null;
    }

  }

  private static IReadOnlyList<string> Facts(string source) {
    var probe = new Probe();
    Optimizer.Run(PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source)), new OptimizerOptions { Rules = new RuleTable([probe]) });
    return probe.Seen;
  }

  private const string Anything = "-2147483648..2147483647 - ?";

  [TestCase("int F(int x) => x ^ 77;", Anything, TestName = "a parameter")]
  [TestCase("int F(int x) { if (x < 0 || x > 40) return 0; return x ^ 77; }", "0..40 - below", TestName = "after a condition")]
  [TestCase("int F(int x) { if (x > 90) { x = x ^ 77; } else { x = 1; } return x; }", "91..2147483647 - not below", TestName = "within a branch")]
  [TestCase("int F(int x) { if (x > 90) { x = 1; } else { x = x ^ 77; } return x; }", "-2147483648..90 - ?", TestName = "within the other branch")]
  [TestCase("int F(int x) { if (x < 0 || x > 4) return 0; return (x * 12) ^ 77; }", "0..48 multiple below", TestName = "a product")]
  [TestCase("int F(int x) { if (x < -4 || x > 4) return 0; return (x * 12) ^ 77; }", "-48..48 multiple below", TestName = "a product that may be negative")]
  [TestCase("int F(int x) { if (x < -4 || x > 4) return 0; return (12 * x + 24) ^ 77; }", "-24..72 multiple ?", TestName = "a sum")]
  [TestCase("int F(int x) { if (x < -4 || x > 4) return 0; return (12 * x - 24) ^ 77; }", "-72..24 multiple below", TestName = "a difference")]
  [TestCase("int F(int x) { if (x < -4 || x > 4) return 0; return (12 * x - 25) ^ 77; }", "-73..23 - below", TestName = "a difference with a remainder")]
  [TestCase("int F(int x) { if (x < 0) return 0; return (x * 12 + 12) ^ 77; }", Anything, TestName = "a product that may wrap")]
  [TestCase("int F(int x) { var s = 0; for (var o = 0; (o ^ 77) < 90 && o < 120; o += 12) ++s; return s; }", "0..131 multiple ?", TestName = "the condition of a for")]
  [TestCase("int F(int x) { var s = 0; for (var o = 0; o < 120; o += 12) s += o ^ 77; return s; }", "0..119 multiple ?", TestName = "the body of a for")]
  [TestCase("int F(int x) { var o = 0; while ((o ^ 77) < 90 && o < 120) { o += 12; } return o; }", "0..131 multiple ?", TestName = "the condition of a while")]
  [TestCase("int F(int x) { var o = 0; while ((o ^ 77) < 90) { if (o == x) { o = 5; continue; } o = 12; } return o; }", "? - ?", TestName = "the condition of a while with a continue")]
  [TestCase("int F(int x) { var o = 0; while ((o ^ 77) < 90) { while (x > 0) { --x; if (x == 9) continue; } o = 12; if (x == 0) break; } return o; }", "0..12 multiple below", TestName = "a continue of an inner loop")]
  [TestCase("int F(int x) { var o = 5; do { o = 24; --x; } while ((o ^ 77) < 90 && x > 0); return o; }", "24..24 multiple below", TestName = "the condition of a do")]
  [TestCase("int F(int x) { var o = 5; do { if (--x == 3) continue; o = 24; } while ((o ^ 77) < 90 && x > 0); return o; }", "? - ?", TestName = "the condition of a do with a continue")]
  [TestCase("int F(int x) { var s = 0; switch (x) { case 1: s = 3; break; case 2: s = 36; s = s ^ 77; break; } return s; }", "36..36 multiple below", TestName = "a section of a switch")]
  [TestCase("int F(int x) { var o = 12; return (o += 1) + (o ^ 77); }", "? - ?", TestName = "a variable the statement changes")]
  [TestCase("int F(int x) { var o = 12; { o = 24; x = o ^ 77; } return x; }", "24..24 multiple below", TestName = "a block of its own")]
  [TestCase("int F(int x) { var o = 12; Up(ref o); return o ^ 77; } static void Up(ref int o) { ++o; }", "? - ?", TestName = "a variable passed by reference")]
  [TestCase("int F(int x) { var o = 12; System.Action up = () => ++o; up(); return o ^ 77; }", Anything, TestName = "a variable a closure changes")]
  public void AValue_HasTheFactsOfItsPlace(string source, string facts) => Assert.That(Facts(source), Is.EqualTo(new[] { facts }));

  /// <summary>Outside a pipeline nobody answers.</summary>
  [Test]
  public void AContextWithoutAHost_HasNoFacts() {
    var function = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static int F(int x) => x;")).Functions[0];
    Assert.That(new RuleContext(function, RuleTarget.Neutral).Flow, Is.Null);
  }

  /// <summary>A place no run reaches says nothing.</summary>
  [Test]
  public void AnUnreachedPlace_SaysNothing() => Assert.That(Facts("int F(int x) { if (x > 5 && x < 3) return x ^ 77; return 0; }"), Is.All.StartsWith("? - "));

}
