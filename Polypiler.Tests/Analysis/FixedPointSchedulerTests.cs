using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>
/// The fixed-point scheduler of the analysis manager (#90): sweeps in a deterministic block order, the
/// budget boundaries, widening, Unknown on exhaustion with PLY0301 once per function and analysis, and
/// mutually dependent analyses in name order.
/// </summary>
[TestFixture]
public sealed class FixedPointSchedulerTests {

  private static readonly IrLocal I = new("i", IrType.U32);

  /// <summary><c>i = 0; while (i &lt; 20) i = i + 1;</c>: the body block and the loop's block.</summary>
  internal static IrFunction Loop() => Function([], new IrDeclare(I, K(0)), new IrWhile(Op(IrBinaryOp.Less, R(I), K(20)), Block(new IrAssign(I, Op(IrBinaryOp.Add, R(I), K(1))))), new IrReturn(R(I)));

  /// <summary>
  /// A range of <c>i</c> per block that grows by one each sweep without widening: the body is <c>[0, 0]</c>,
  /// the loop's block the join of that with its own range plus one, capped so that its facts stop
  /// changing in sweep <paramref name="sweeps"/> - the analysis needs that many sweeps.
  /// </summary>
  internal static BlockTransfer<ValueRange> Counting(IrFunction function, int sweeps) => (block, factOf) => {
    if (ReferenceEquals(block, function.Body))
      return ValueRange.Of(0);

    var own = factOf(block);
    var next = own.IsEmpty ? own : new ValueRange(own.Min, own.Max >= sweeps - 2 ? sweeps - 2 : own.Max + 1);
    return RangeDomain.Instance.Join(ValueRange.Of(0), next);
  };

  private static IReadOnlyList<KeyValuePair<IrBlock, ValueRange>> Solve(FixedPointScheduler scheduler, IrFunction function, int sweeps)
    => scheduler.Solve("range", function, RangeDomain.Instance, Counting(function, sweeps));

  /// <summary>Test design 4: a budget exactly sufficient gives the facts; one sweep less gives Unknown and PLY0301.</summary>
  [TestCase(4, 4, false)]
  [TestCase(4, 3, true)]
  [TestCase(4, 5, false)]
  public void TheSweepBudget_IsHeldExactly(int needed, int budget, bool exhausted) {
    var function = Loop();
    var scheduler = new FixedPointScheduler(new AnalysisBudget(budget, WidenAfter: int.MaxValue));
    var loopBlock = ((IrWhile)function.Body.Statements[1]).Body;
    var facts = Solve(scheduler, function, needed);
    Assert.Multiple(() => {
      Assert.That(facts.Select(pair => pair.Key), Is.EqualTo(new[] { function.Body, loopBlock }));
      Assert.That(facts[1].Value, Is.EqualTo(exhausted ? ValueRange.Unknown : new ValueRange(0, needed - 2)));
      Assert.That(scheduler.Diagnostics.Select(diagnostic => diagnostic.ToString()),
        Is.EqualTo(exhausted ? new[] { "info PLY0301: analysis 'range' stopped at its budget in 'f'; affected facts are Unknown" } : Array.Empty<string>()));
    });
  }

  /// <summary>The scenario: a loop needing 20 sweeps under a budget of 4 without widening is Unknown, reported once.</summary>
  [Test]
  public void AnExhaustedBudget_DegradesToUnknown_ReportedOnce() {
    var function = Loop();
    var scheduler = new FixedPointScheduler(new AnalysisBudget(4, WidenAfter: int.MaxValue));
    var first = Solve(scheduler, function, 20);
    Solve(scheduler, function, 20);
    Assert.Multiple(() => {
      Assert.That(first.Select(pair => pair.Value), Is.All.EqualTo(ValueRange.Unknown));
      Assert.That(scheduler.Diagnostics, Has.Count.EqualTo(1));
      Assert.That(scheduler.Diagnostics[0].Message, Is.EqualTo("analysis 'range' stopped at its budget in 'f'; affected facts are Unknown"));
    });
  }

  /// <summary>Widening after the third sweep reaches a fixed point the plain iteration would need 20 sweeps for.</summary>
  [Test]
  public void Widening_ReachesAFixedPointWithinTheBudget() {
    var function = Loop();
    var scheduler = new FixedPointScheduler(new AnalysisBudget(6, WidenAfter: 3));
    var facts = Solve(scheduler, function, 20);
    Assert.Multiple(() => {
      Assert.That(facts[1].Value, Is.EqualTo(new ValueRange(0, Int128.MaxValue)));
      Assert.That(scheduler.Diagnostics, Is.Empty);
    });
  }

  /// <summary>Test design 5: a single block takes one sweep to set its fact and one to see it stay.</summary>
  [Test]
  public void ASingleBlock_TakesTwoSweeps() {
    var visits = 0;
    var facts = new FixedPointScheduler(AnalysisBudget.Default).Solve("visits", AnalysisManagerTests.Empty, RangeDomain.Instance, (_, _) => { ++visits; return ValueRange.Of(1); });
    Assert.That((facts.Single().Value, visits), Is.EqualTo((ValueRange.Of(1), 2)));
  }

  /// <summary>Test design 8: the same IR gives the same facts, in the same order, however the blocks are first met.</summary>
  [Test]
  public void TheOrder_IsTheLayoutOfTheFunction() {
    var inner = Block(new IrAssign(A, K(2)));
    var function = Function([X], new IrDeclare(A, K(1)), new IrIf(R(C), Block(new IrAssign(A, K(3))), inner), new IrWhile(R(C), Block(new IrBlock([new IrAssign(A, K(4))]))));
    var seen = new List<int>();
    var layout = new FunctionLayout(function);
    var facts = new FixedPointScheduler(AnalysisBudget.Default).Solve("order", function, RangeDomain.Instance, (block, _) => {
      seen.Add(layout.Blocks.ToList().IndexOf(block));
      return ValueRange.Of(block.Statements.Count);
    });
    Assert.Multiple(() => {
      Assert.That(seen, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 0, 1, 2, 3, 4 }));
      Assert.That(facts.Select(pair => pair.Key), Is.EqualTo(layout.Blocks));
      Assert.That(layout.Blocks[2], Is.SameAs(inner));
    });
  }

  /// <summary>A block that occurs in two places is listed once, at its first.</summary>
  [Test]
  public void ABlockInTwoPlaces_IsListedOnce() {
    var shared = Block(new IrAssign(A, K(2)));
    var function = Function([X], new IrDeclare(A, K(1)), new IrIf(R(C), shared, shared));
    Assert.That(new FunctionLayout(function).Blocks, Is.EqualTo(new[] { function.Body, shared }));
  }

  private sealed class Cooperating(string name, int changes, List<string> log) : ICooperatingAnalysis {
    private int _left = changes;
    public string Name => name;
    public bool GaveUp { get; private set; }
    public bool Refine() {
      log.Add(name);
      return this._left-- > 0;
    }
    public void GiveUp() => this.GaveUp = true;
  }

  /// <summary>Mutually dependent analyses run in name order until a round changes nothing.</summary>
  [Test]
  public void CooperatingAnalyses_RunInNameOrder() {
    var log = new List<string>();
    var analyses = new[] { new Cooperating("range", 2, log), new Cooperating("known-bits", 1, log) };
    var scheduler = new FixedPointScheduler(AnalysisBudget.Default);
    Assert.Multiple(() => {
      Assert.That(scheduler.SolveTogether("f", analyses), Is.EqualTo(3));
      Assert.That(log, Is.EqualTo(new[] { "known-bits", "range", "known-bits", "range", "known-bits", "range" }));
      Assert.That(analyses.Any(analysis => analysis.GaveUp), Is.False);
      Assert.That(scheduler.Diagnostics, Is.Empty);
    });
  }

  /// <summary>Rounds that run out make every cooperating analysis give up, each reported once.</summary>
  [Test]
  public void CooperatingAnalyses_GiveUpWhenTheRoundsRunOut() {
    var log = new List<string>();
    var analyses = new[] { new Cooperating("range", 9, log), new Cooperating("known-bits", 0, log) };
    var scheduler = new FixedPointScheduler(new AnalysisBudget(MaxRoundsAcrossAnalyses: 2));
    Assert.Multiple(() => {
      Assert.That(scheduler.SolveTogether("f", analyses), Is.EqualTo(3));
      Assert.That(analyses.All(analysis => analysis.GaveUp), Is.True);
      Assert.That(scheduler.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] {
        "analysis 'known-bits' stopped at its budget in 'f'; affected facts are Unknown",
        "analysis 'range' stopped at its budget in 'f'; affected facts are Unknown"
      }));
    });
  }

  [Test]
  public void TheBudget_HasItsDefaultsAndLimits() {
    Assert.Multiple(() => {
      Assert.That(AnalysisBudget.Default, Is.EqualTo(new AnalysisBudget(16, 4, 3)));
      Assert.That(() => new FixedPointScheduler(new AnalysisBudget(0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => new FixedPointScheduler(new AnalysisBudget(1, 0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => new FixedPointScheduler(new AnalysisBudget(1, 1, -1)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => new FixedPointScheduler(new AnalysisBudget(1, 1, 0)), Throws.Nothing);
      Assert.That(() => new FixedPointScheduler(null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void BadArguments_AreRefused() {
    var scheduler = new FixedPointScheduler(AnalysisBudget.Default);
    var function = Loop();
    Assert.Multiple(() => {
      Assert.That(() => scheduler.Solve(" ", function, RangeDomain.Instance, Counting(function, 2)), Throws.ArgumentException);
      Assert.That(() => scheduler.Solve("r", null!, RangeDomain.Instance, Counting(function, 2)), Throws.ArgumentNullException);
      Assert.That(() => scheduler.Solve("r", function, null!, Counting(function, 2)), Throws.ArgumentNullException);
      Assert.That(() => scheduler.Solve<ValueRange>("r", function, RangeDomain.Instance, null!), Throws.ArgumentNullException);
      Assert.That(() => scheduler.SolveTogether(null!, []), Throws.ArgumentNullException);
      Assert.That(() => scheduler.SolveTogether("f", null!), Throws.ArgumentNullException);
      Assert.That(() => scheduler.SolveTogether("f", [new Cooperating("a", 0, []), new Cooperating("a", 0, [])]), Throws.ArgumentException.With.Message.StartsWith("Two cooperating analyses share a name."));
    });
  }

}
