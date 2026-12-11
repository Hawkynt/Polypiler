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
/// Guarded and observed facts (#2220, ADR 0200). The fact says that <c>y</c> holds <c>x</c>, which turns
/// <c>(x &lt;&lt; 8) | (y &gt;&gt; 24)</c> into a rotation of <c>x</c> (O0100). Guarded by <c>y == x</c>, it holds in the
/// then-arm of that check only; observed, it holds nowhere.
/// </summary>
[TestFixture]
public sealed class GuardedFactTests {

  private const string WithArms = """
    public static uint F(uint x, uint y) {
      uint r;
      if (y == x) { r = (x << 8) | (y >> 24); } else { r = (x << 8) | (y >> 24); }
      return r;
    }
    """;

  private const string Straight = "public static uint F(uint x, uint y) => (x << 8) | (y >> 24);";

  private sealed record Fixture(IrModule Module, IrLocal X, IrLocal Y, IrIf Check);

  private static Fixture Import(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(source));
    var function = module.Functions.Single();
    var check = function.Body.Statements.OfType<IrIf>().SingleOrDefault();
    return new(module, function.Parameters[0], function.Parameters[1], check!);
  }

  private static OptimizationResult Run(Fixture fixture, params IrValueFact[] facts)
    => Optimizer.Run(fixture.Module, RecognitionFixtures.Options with { Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { ["F"] = facts } });

  private static IrValueFact Fact(Fixture fixture, FactStatus status, IrFactScope? scope = null, string source = "recovery")
    => new(fixture.Y, new IrLocalRef(fixture.X), status, source) { Scope = scope ?? IrFactScope.Function };

  private static IrIf ArmsOf(OptimizationResult result) => result.Module.Functions.Single().Body.Statements.OfType<IrIf>().Single();

  private static bool Rotates(IrBlock block) => IrStatements.AllExpressions(block).SelectMany(IrShape.Nodes).Any(node => node is IrIntrinsic);

  [Test]
  public void AGuardedFact_DrivesTheRewriteInItsArmOnly() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2")));

    Assert.That(result.Applications.Select(application => application.Id), Is.EqualTo(new[] { "O0100" }));
    Assert.That(Rotates(ArmsOf(result).Then), Is.True, "then-arm");
    Assert.That(Rotates(ArmsOf(result).Else!), Is.False, "else-arm");
  }

  [Test]
  public void OutsideItsArm_TheRefusalNamesTheSiteOfTheCheck() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2")));

    Assert.That(result.Remarks.OfType<RefusedRemark>().Select(remark => (remark.Rule, remark.Reason, remark.Detail)),
      Has.Member(("O0100", RefusalReason.Proof, "fact 'y' is guarded at '2' and not in scope here")));
  }

  [Test]
  public void TheElseArm_IsAScopeAsWell() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2", holds: false)));

    Assert.That(Rotates(ArmsOf(result).Then), Is.False, "then-arm");
    Assert.That(Rotates(ArmsOf(result).Else!), Is.True, "else-arm");
  }

  [Test]
  public void AGuardOfAnotherCondition_IsNoScopeHere() {
    var fixture = Import(WithArms);
    var other = new IrBinary(IrBinaryOp.Equal, new IrLocalRef(fixture.X), new IrConst(fixture.X.Type, 8));
    Assert.That(Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(other, "2"))).Applications, Is.Empty);
  }

  /// <summary>Test design #4: a check at the entry of the function guards all of it.</summary>
  [Test]
  public void AGuardAtTheEntry_DrivesTheRewriteEverywhere() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Entry("entry")));

    Assert.That(result.Applications.Select(application => application.Id), Is.EqualTo(new[] { "O0100", "O0100" }));
    Assert.That(Rotates(ArmsOf(result).Then) && Rotates(ArmsOf(result).Else!), Is.True);
  }

  [Test]
  public void AGuardedFactWithoutASite_DrivesNothing() {
    var fixture = Import(Straight);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded));

    Assert.That(result.Applications, Is.Empty);
    Assert.That(result.Remarks.OfType<RefusedRemark>().Select(remark => remark.Detail), Has.Member("fact 'y' is guarded and names no site of its check"));
  }

  [TestCase("profile")]
  [TestCase("--assume")]
  public void AnObservedFact_DrivesNoRewrite(string source) {
    var fixture = Import(Straight);
    var result = Optimizer.Run(fixture.Module, RecognitionFixtures.Options with {
      Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { ["F"] = [Fact(fixture, FactStatus.Observed, source: source)] },
      Authorised = new HashSet<string> { "--assume" }
    });

    Assert.That(result.Applications, Is.Empty);
    Assert.That(result.Remarks.OfType<RefusedRemark>().Select(remark => (remark.Rule, remark.Reason, remark.Detail)),
      Has.Member(("O0100", RefusalReason.Proof, $"fact 'y' is Observed ({source}) and drives no rewrite")));
  }

  [Test]
  public void TheRemarkOfTheApplication_NamesTheGuard() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2")));

    var applied = result.Remarks.OfType<AppliedRemark>().Single();
    Assert.That(applied.Detail, Is.EqualTo("[fact: y guarded:2]"));
  }

  [Test]
  public void AProvenFact_OutranksAGuardedOne_AndIsNotNamed() {
    var fixture = Import(WithArms);
    var result = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2")), Fact(fixture, FactStatus.Proven, source: "proof"));

    Assert.That(result.Applications, Has.Count.EqualTo(2));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => remark.Detail ?? ""), Has.None.Contains("[fact:"));
  }

  [Test]
  public void AnAuthorisedAssumption_IsNamedInTheRemark() {
    var fixture = Import(Straight);
    var result = Optimizer.Run(fixture.Module, RecognitionFixtures.Options with {
      Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { ["F"] = [Fact(fixture, FactStatus.Assumed, source: "--assume")] },
      Authorised = new HashSet<string> { "--assume" }
    });

    Assert.That(result.Remarks.OfType<AppliedRemark>().Single().Detail, Does.EndWith("[fact: y assumed]"));
  }

  /// <summary>The measurement of #2220: both arms of the optimized function against the original on 1 000 inputs, half of them taking the guarded arm.</summary>
  [Test]
  public void TheGuardedVersion_ComputesWhatTheOriginalDoes() {
    var fixture = Import(WithArms);
    var optimized = Run(fixture, Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2"))).Module;
    var random = new Random(2155);
    var mismatches = 0;
    for (var run = 0; run < 1000; ++run) {
      var x = (uint)random.NextInt64(0, 1L << 32);
      var y = run % 2 == 0 ? x : (uint)random.NextInt64(0, 1L << 32);
      if (!Equals(IrInterpreter.Call(optimized, "F", [x, y]), IrInterpreter.Call(fixture.Module, "F", [x, y])))
        ++mismatches;
    }

    Assert.That(mismatches, Is.Zero);
  }

  [Test]
  public void Enables_FollowsTheStatusAndTheScope() {
    var fixture = Import(WithArms);
    var none = new HashSet<string>();
    IReadOnlyList<IrGuard> inside = [new(fixture.Check.Condition, true)];
    IReadOnlyList<IrGuard> elsewhere = [new(fixture.Check.Condition, false)];
    var guarded = Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2"));

    Assert.That(guarded.Enables(none, inside, IrShape.Comparer), Is.True);
    Assert.That(guarded.Enables(none, elsewhere, IrShape.Comparer), Is.False);
    Assert.That(guarded.Enables(none), Is.False, "outside every guard");
    Assert.That(Fact(fixture, FactStatus.Guarded, IrFactScope.Entry("entry")).Enables(none), Is.True);
    Assert.That(Fact(fixture, FactStatus.Guarded).Enables(none, inside, IrShape.Comparer), Is.False, "no site");
    Assert.That(Fact(fixture, FactStatus.Observed, source: "--assume").Enables(new HashSet<string> { "--assume" }, inside, IrShape.Comparer), Is.False);
  }

  [Test]
  public void AScope_NamesItsCheck() {
    var condition = new IrConst(IrType.Bool, 1);
    Assert.Multiple(() => {
      Assert.That(() => IrFactScope.Arm(condition, ""), Throws.ArgumentException);
      Assert.That(() => IrFactScope.Entry(""), Throws.ArgumentException);
      Assert.That(() => IrFactScope.Arm(null!, "1"), Throws.ArgumentNullException);
      Assert.That(IrFactScope.Function.Contains([new IrGuard(condition, true)], IrShape.Comparer), Is.True);
    });
  }

  [Test]
  public void Describe_NamesValueAndStatus() {
    var fixture = Import(Straight);
    var eight = new IrValueFact(fixture.Y, new IrConst(fixture.Y.Type, 8), FactStatus.Guarded, "check") { Scope = IrFactScope.Entry("f:3") };
    Assert.That(eight.Describe(), Is.EqualTo("y=8 guarded:f:3"));
    Assert.That(Fact(fixture, FactStatus.Hypothesised).Describe(), Is.EqualTo("y hypothesised"));
  }

  private sealed class Proves : IRecognitionProver {
    public RecognitionProof Prove(string id, IrExpr before, IrExpr after, RuleContext context) => new(true, "stub");
  }

  /// <summary>The context of a rule on its own: the arm it is told it is in decides the guards, and a proved replacement names the fact after its proof.</summary>
  [Test]
  public void TheContext_KnowsItsArmAndNamesTheFactAfterTheProof() {
    var fixture = Import(WithArms);
    var function = fixture.Module.Functions.Single();
    var notes = new List<string>();
    var context = new RuleContext(function, new RuleTarget(true)) {
      Prover = new Proves(), Note = notes.Add, Facts = [Fact(fixture, FactStatus.Guarded, IrFactScope.Arm(fixture.Check.Condition, "2"))]
    };
    var position = function.Body.Statements.ToList().IndexOf(fixture.Check);

    context.Enter(new RuleFrame(function.Body.Statements, position));
    Assert.That(context.Guards, Is.Empty, "in the condition");
    context.Descend(1);
    Assert.That(context.Guards, Is.EqualTo(new[] { new IrGuard(fixture.Check.Condition, false) }));
    Assert.That(context.Definition(fixture.Y), Is.Null, "else-arm");
    context.Descend(0);
    context.BeginAttempt(() => "2", "T");
    Assert.That(context.Definition(fixture.Y), Is.EqualTo(new IrLocalRef(fixture.X)), "then-arm");

    var x = new IrLocalRef(fixture.X);
    Assert.That(context.Confirm("T", x, x, "something"), Is.Not.Null);
    Assert.That(context.ReportApplication(), Is.EqualTo(((string?)"stub", (string?)"something [fact: y guarded:2]")));
    Assert.That(notes, Has.Member("T applied: something [proof: stub] [fact: y guarded:2]"));
    context.Leave();
    Assert.That(context.Guards, Is.Empty);
  }

  [Test]
  public void OnlyTheArmsOfAnIf_AreGuards() {
    var loop = new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([]));
    Assert.That(new RuleFrame([loop], 0) { Block = 0 }.Guard, Is.Null);
    var check = new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([]), null);
    Assert.That(new RuleFrame([check], 0).Guard, Is.Null, "the condition itself");
    Assert.That(new RuleFrame([check], 0) { Block = 0 }.Guard, Is.EqualTo(new IrGuard(check.Condition, true)));
  }

}
