using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Checking;
using Polypiler.Core.Analysis.Constant;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>
/// The analysis manager (#90): lazy computation and caching, dependencies computed first, invalidation of
/// whole analyses through <see cref="PreservedAnalyses"/>, of facts by value and by region, the cycle check
/// (PLY0303) and the stale-read check (PLY0304). The cases of PB-Compiler's <c>IrAnalysisManagerTests</c>
/// are ported with the edit-and-invalidate calls a pass makes in place of its pass pipeline (#157).
/// </summary>
[TestFixture]
public sealed class AnalysisManagerTests {

  internal static readonly IrFunction Empty = Function([]);

  internal static AnalysisKey<int> Counted(string name, Action<string> log, params AnalysisKey[] dependsOn)
    => new(name, (_, _) => { log(name); return name.Length; }, dependsOn);

  internal static AnalysisKey<IFactProvider<ConstantFact>> Constants(Action? computed = null)
    => new("constant", (function, _) => { computed?.Invoke(); return new ConstantAnalysis(function); });

  private static FactException Fails(TestDelegate action) => Assert.Throws<FactException>(action)!;

  /// <summary>Test design 1, ported: two Get calls compute once.</summary>
  [Test]
  public void AResult_IsComputedOnceAndReused() {
    var log = new List<string>();
    var key = Counted("count-blocks", log.Add);
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(manager.IsCached(key), Is.False);
      Assert.That(manager.Get(key), Is.EqualTo(12));
      Assert.That(manager.Get(key), Is.EqualTo(12));
      Assert.That(log, Is.EqualTo(new[] { "count-blocks" }));
      Assert.That(manager.IsCached(key), Is.True);
      Assert.That(manager.Computations, Is.EqualTo(1));
    });
  }

  /// <summary>Test design 2: a declared dependency is computed first, and the result reaches the computation.</summary>
  [Test]
  public void ADeclaredDependency_IsComputedFirst() {
    var log = new List<string>();
    var a = Counted("A", log.Add);
    var b = new AnalysisKey<int>("B", (_, analyses) => { log.Add("B"); return analyses.Get(a) + 1; }, a);
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(manager.Get(b), Is.EqualTo(2));
      Assert.That(log, Is.EqualTo(new[] { "A", "B" }));
      Assert.That(b.DependsOn, Is.EqualTo(new[] { a }));
    });
  }

  /// <summary>Test design 3: All drops nothing, None drops everything.</summary>
  [Test]
  public void AllAndNone_AreTheBoundsOfInvalidation() {
    var log = new List<string>();
    var a = Counted("A", log.Add);
    var b = Counted("B", log.Add, a);
    var c = Counted("C", log.Add);
    var manager = new AnalysisManager(Empty);
    manager.Get(b);
    manager.Get(c);
    Assert.Multiple(() => {
      Assert.That(manager.Invalidate(PreservedAnalyses.All), Is.Empty);
      Assert.That(new[] { a, b, c }.All(manager.IsCached), Is.True);
      Assert.That(manager.Invalidate(PreservedAnalyses.None).Select(key => key.Name), Is.EqualTo(new[] { "A", "B", "C" }));
      Assert.That(new[] { a, b, c }.Any(manager.IsCached), Is.False);
    });
  }

  /// <summary>The scenario: B depends on A, C is independent; preserving only C drops A and B.</summary>
  [Test]
  public void Invalidation_DropsDependantsButKeepsPreservedAnalyses() {
    var log = new List<string>();
    var a = Counted("A", log.Add);
    var b = Counted("B", log.Add, a);
    var c = Counted("C", log.Add);
    var manager = new AnalysisManager(Empty);
    manager.Get(b);
    manager.Get(c);
    Assert.Multiple(() => {
      Assert.That(manager.Invalidate(PreservedAnalyses.None.Preserve(c)).Select(key => key.Name), Is.EqualTo(new[] { "A", "B" }));
      Assert.That(manager.IsCached(c), Is.True);
    });
  }

  /// <summary>Ported: preserving one analysis drops only the others.</summary>
  [Test]
  public void PreservingOne_DropsOnlyTheOthers() {
    var kept = new AnalysisKey<int>("kept", static (_, _) => 1);
    var dropped = new AnalysisKey<int>("dropped", static (_, _) => 2);
    var manager = new AnalysisManager(Empty);
    manager.Get(kept);
    manager.Get(dropped);
    manager.Invalidate(PreservedAnalyses.None.Preserve(kept));
    Assert.Multiple(() => {
      Assert.That(manager.IsCached(kept), Is.True);
      Assert.That(manager.IsCached(dropped), Is.False);
    });
  }

  /// <summary>Ported: preserving the shape keeps the analyses of the shape only.</summary>
  [Test]
  public void PreservingTheCfg_KeepsItsAnalysesOnly() {
    var dominators = new AnalysisKey<int>("dominators", static (_, _) => 1) { Cfg = true };
    var loops = new AnalysisKey<int>("loops", (_, analyses) => analyses.Get(dominators) + 1) { Cfg = true };
    var values = new AnalysisKey<int>("values", static (_, _) => 3);
    var manager = new AnalysisManager(Empty);
    manager.Get(loops);
    manager.Get(values);
    var preserved = PreservedAnalyses.None.PreserveCfg();
    manager.Invalidate(preserved);
    Assert.Multiple(() => {
      Assert.That(manager.IsCached(dominators), Is.True);
      Assert.That(manager.IsCached(loops), Is.True);
      Assert.That(manager.IsCached(values), Is.False);
      Assert.That(preserved.PreserveCfg(), Is.SameAs(preserved));
      Assert.That(preserved.PreservesCfg && !preserved.PreservesAll, Is.True);
    });
  }

  /// <summary>Ported: a preserved analysis whose prerequisite the computation asked for, and which was dropped, is dropped too.</summary>
  [Test]
  public void APreservedAnalysisWithADroppedPrerequisite_IsDropped() {
    var prerequisite = new AnalysisKey<int>("prerequisite", static (_, _) => 1);
    var dependent = new AnalysisKey<int>("dependent", (_, analyses) => analyses.Get(prerequisite) + 1) { Cfg = true };
    var manager = new AnalysisManager(Empty);
    manager.Get(dependent);
    manager.Invalidate(PreservedAnalyses.None.PreserveCfg());
    Assert.Multiple(() => {
      Assert.That(manager.IsCached(prerequisite), Is.False);
      Assert.That(manager.IsCached(dependent), Is.False);
    });
  }

  /// <summary>Ported: the drop is transitive, and everything is computed again on the next Get.</summary>
  [Test]
  public void TheDrop_IsTransitiveAndRecomputes() {
    var (rootComputations, middleComputations, leafComputations) = (0, 0, 0);
    var root = new AnalysisKey<int>("root", (_, _) => ++rootComputations);
    var middle = new AnalysisKey<int>("middle", (_, analyses) => analyses.Get(root) + ++middleComputations);
    var leaf = new AnalysisKey<int>("leaf", (_, analyses) => analyses.Get(middle) + ++leafComputations);
    var manager = new AnalysisManager(Empty);
    manager.Get(root);
    manager.Get(leaf);
    manager.Invalidate(PreservedAnalyses.None.Preserve(middle).Preserve(leaf));
    Assert.That(new[] { root, middle, leaf }.Any(manager.IsCached), Is.False);
    manager.Get(leaf);
    Assert.That((rootComputations, middleComputations, leafComputations), Is.EqualTo((2, 2, 2)));
  }

  /// <summary>Ported from the pass pipeline: a change that preserves an analysis reuses it, a conservative change recomputes it.</summary>
  [Test]
  public void AChangePreservingAnAnalysis_ReusesIt_AndAConservativeOneRecomputes() {
    var computations = 0;
    var probe = new AnalysisKey<int>("probe", (_, _) => ++computations);
    var manager = new AnalysisManager(Empty) { CheckStaleReads = true };
    manager.Get(probe);
    manager.Edit(Empty with { Name = "g" });
    manager.Invalidate(PreservedAnalyses.None.Preserve(probe));
    manager.Get(probe);
    Assert.That(computations, Is.EqualTo(1));
    manager.Edit(Empty);
    manager.Invalidate(PreservedAnalyses.None);
    manager.Get(probe);
    Assert.That(computations, Is.EqualTo(2));
  }

  /// <summary>Test design 5: an empty function's analyses run once.</summary>
  [Test]
  public void AnEmptyFunction_IsAnalysedOnce() {
    var blocks = new AnalysisKey<int>("blocks", (function, _) => new FunctionLayout(function).Blocks.Count);
    var manager = new AnalysisManager(Empty);
    Assert.That((manager.Get(blocks), manager.Get(blocks), manager.Computations), Is.EqualTo((1, 1, 1L)));
  }

  /// <summary>Test design 10 and the scenario: A and B naming each other are refused at registration.</summary>
  [Test]
  public void ADependencyCycle_IsRefusedAtRegistration() {
    AnalysisKey<int>? b = null;
    var a = new AnalysisKey<int>("A", static (_, _) => 1, () => [b!]);
    b = new AnalysisKey<int>("B", static (_, _) => 2, () => [a]);
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(Fails(() => manager.Register(b, a)).Diagnostic.ToString(), Is.EqualTo("error PLY0303: analysis 'A' depends on itself through A -> B -> A"));
      Assert.That(Fails(() => manager.Get(b)).Diagnostic.Message, Is.EqualTo("analysis 'B' depends on itself through B -> A -> B"));
      Assert.That(manager.IsCached(a) || manager.IsCached(b), Is.False);
    });
  }

  [Test]
  public void AnAnalysisNamingItself_IsACycle() {
    AnalysisKey<int>? self = null;
    self = new AnalysisKey<int>("self", static (_, _) => 1, () => [self!]);
    Assert.That(Fails(() => new AnalysisManager(Empty).Register(self)).Diagnostic.Message, Is.EqualTo("analysis 'self' depends on itself through self -> self"));
  }

  /// <summary>A cycle no declaration shows, made by computations asking for each other, is PLY0303 too, and leaves nothing cached.</summary>
  [Test]
  public void ComputationsAskingForEachOther_AreACycle() {
    AnalysisKey<int>? b = null;
    var a = new AnalysisKey<int>("A", (_, analyses) => analyses.Get(b!));
    b = new AnalysisKey<int>("B", (_, analyses) => analyses.Get(a));
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(Fails(() => manager.Get(a)).Diagnostic.Message, Is.EqualTo("analysis 'A' depends on itself through A -> B -> A"));
      Assert.That(manager.IsCached(a) || manager.IsCached(b), Is.False);
    });
  }

  /// <summary>Test design 11: a stale read in a build that checks.</summary>
  [Test]
  public void AStaleRead_IsPly0304() {
    var probe = new AnalysisKey<int>("probe", static (_, _) => 1);
    var manager = new AnalysisManager(Empty) { CheckStaleReads = true };
    manager.Get(probe);
    manager.Edit(Empty with { Name = "g" });
    Assert.Multiple(() => {
      Assert.That(Fails(() => manager.Get(probe)).Diagnostic.ToString(),
        Is.EqualTo("error PLY0304: stale fact: 'probe' result for 'g' was read after the IR changed without invalidation"));
      Assert.That(manager.Function.Name, Is.EqualTo("g"));
    });
    manager.Invalidate(PreservedAnalyses.All);
    Assert.That(manager.Get(probe), Is.EqualTo(1), "an invalidation acknowledges the edit");
    manager.Edit(Empty);
    manager.Clear();
    Assert.That(manager.Get(probe), Is.EqualTo(1), "so does a clear");
  }

  [Test]
  public void WithoutTheCheck_AStaleReadAnswersTheOldResult() {
    var probe = new AnalysisKey<int>("probe", static (_, _) => 1);
    var manager = new AnalysisManager(Empty) { CheckStaleReads = false };
    manager.Get(probe);
    manager.Edit(Empty);
    Assert.Multiple(() => {
      Assert.That(manager.Get(probe), Is.EqualTo(1));
      Assert.That(manager.CheckStaleReads, Is.False);
    });
  }

  [Test]
  public void TheCheck_IsOnInADebugBuild() {
#if DEBUG
    const bool debug = true;
#else
    const bool debug = false;
#endif
    Assert.Multiple(() => {
      Assert.That(AnalysisManager.CheckStaleReadsByDefault, Is.EqualTo(debug));
      Assert.That(new AnalysisManager(Empty).CheckStaleReads, Is.EqualTo(debug));
    });
  }

  /// <summary>Test design 12: an exception of a computation propagates and caches nothing; what it depended on stays.</summary>
  [Test]
  public void AThrowingComputation_CachesNothing() {
    var a = new AnalysisKey<int>("A", static (_, _) => 1);
    var failing = new AnalysisKey<int>("failing", static (_, _) => throw new InvalidOperationException("injected"), a);
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(() => manager.Get(failing), Throws.InvalidOperationException.With.Message.EqualTo("injected"));
      Assert.That(manager.IsCached(failing), Is.False);
      Assert.That(manager.IsCached(a), Is.True);
    });
  }

  [Test]
  public void KeysOfTheOtherKind_AreRefused() {
    var moduleKey = new ModuleAnalysisKey<int>("module", static (_, _) => 1);
    var functionKey = new AnalysisKey<int>("function", static (_, _) => 1);
    var mixed = new AnalysisKey<int>("mixed", static (_, _) => 1, moduleKey);
    Assert.Multiple(() => {
      Assert.That(() => new AnalysisManager(Empty).Register(moduleKey), Throws.ArgumentException.With.Message.StartsWith("'module' is not an analysis of a function."));
      Assert.That(() => new AnalysisManager(Empty).Get(mixed), Throws.ArgumentException);
      Assert.That(() => new ModuleAnalysisManager(Module(Empty)).Register(functionKey), Throws.ArgumentException.With.Message.StartsWith("'function' is not an analysis of a module."));
    });
  }

  [Test]
  public void Keys_AreCheckedWhenMade() {
    Assert.Multiple(() => {
      Assert.That(() => new AnalysisKey<int>(" ", static (_, _) => 1), Throws.ArgumentException);
      Assert.That(() => new AnalysisKey<int>("k", null!), Throws.ArgumentNullException);
      Assert.That(() => new AnalysisKey<int>("k", static (_, _) => 1, (AnalysisKey[])null!), Throws.ArgumentNullException);
      Assert.That(() => new AnalysisKey<int>("k", static (_, _) => 1, (Func<IReadOnlyList<AnalysisKey>>)null!), Throws.ArgumentNullException);
      Assert.That(() => new ModuleAnalysisKey<int>("k", null!), Throws.ArgumentNullException);
      Assert.That(() => new AnalysisKey<int>("k", static (_, _) => 1, [null!]).DependsOn, Throws.ArgumentException.With.Message.EqualTo("The dependencies of 'k' hold null."));
      Assert.That(new AnalysisKey<int>("k", static (_, _) => 1, () => null!).DependsOn, Is.Empty);
      Assert.That(new AnalysisKey<int>("k", static (_, _) => 1).ToString(), Is.EqualTo("k"));
      Assert.That(() => PreservedAnalyses.None.Preserve(null!), Throws.ArgumentNullException);
      Assert.That(() => PreservedAnalyses.None.IsPreserved(null!), Throws.ArgumentNullException);
      Assert.That(PreservedAnalyses.All.Preserve(new AnalysisKey<int>("k", static (_, _) => 1)), Is.SameAs(PreservedAnalyses.All));
    });
  }

  [Test]
  public void NullArguments_AreRefused() {
    var manager = new AnalysisManager(Empty);
    Assert.Multiple(() => {
      Assert.That(() => new AnalysisManager(null!), Throws.ArgumentNullException);
      Assert.That(() => new AnalysisManager(Empty, new AnalysisBudget(0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => manager.Register(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Register([null!]), Throws.ArgumentNullException);
      Assert.That(() => manager.Get<int>(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.IsCached(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Invalidate(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Edit(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Provide<ConstantFact>(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.UseAlias(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.IsCached<ConstantFact>(null!, ProgramPoint.Entry(Empty.Body)), Throws.ArgumentNullException);
      Assert.That(() => manager.InvalidateValue(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.InvalidateRegion(null!), Throws.ArgumentNullException);
      Assert.That(() => MemoryRegion.Of(null!), Throws.ArgumentNullException);
      Assert.That(() => MemoryRegion.Read(null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void TheManager_HasTheBudgetItWasGiven() {
    var budget = new AnalysisBudget(5, 2, 1);
    Assert.Multiple(() => {
      Assert.That(new AnalysisManager(Empty, budget).Scheduler.Budget, Is.SameAs(budget));
      Assert.That(new AnalysisManager(Empty).Scheduler.Budget, Is.SameAs(AnalysisBudget.Default));
    });
  }

  // ---- facts by value and by region ----

  private static readonly IrLocal P = new("p", IrType.Array(IrType.U32));
  private static readonly IrLocal Q = new("q", IrType.Array(IrType.U32));
  private static readonly IrLocal S = new("s", IrType.U32);
  private static readonly IrLocal T = new("t", IrType.U32);
  private static readonly IrLocal U = new("u", IrType.U32);
  private static readonly IrLocal W = new("w", IrType.U32);

  private static IrExpr Load(IrLocal array) => new IrArrayLoad(R(array), K(0));

  /// <summary>The scenario: a = x + 1; b = a * 2; w = y &amp; 255 - invalidating a drops a and b and keeps w.</summary>
  [Test]
  public void ValueLevelInvalidation_KeepsUnrelatedFacts() {
    var function = Function([X, Y], new IrDeclare(A, Op(IrBinaryOp.Add, R(X), K(1))), new IrDeclare(B, Op(IrBinaryOp.Multiply, R(A), K(2))), new IrDeclare(W, Op(IrBinaryOp.And, R(Y), K(255))));
    var manager = new AnalysisManager(function).Provide(Constants());
    var end = ProgramPoint.End(function.Body);
    foreach (var local in new[] { A, B, W })
      manager.Facts.Get<ConstantFact>(local, end);

    Assert.Multiple(() => {
      Assert.That(manager.InvalidateValue(A), Is.EqualTo(2));
      Assert.That(manager.IsCached<ConstantFact>(R(A), end), Is.False);
      Assert.That(manager.IsCached<ConstantFact>(R(B), end), Is.False);
      Assert.That(manager.IsCached<ConstantFact>(R(W), end), Is.True);
    });
  }

  /// <summary>A fact steered by a condition that reads the changed variable is dropped too.</summary>
  [Test]
  public void AFactSteeredByTheChangedVariable_IsDropped() {
    var function = Function([X], new IrDeclare(A, K(3)), new IrDeclare(B, K(1)), new IrIf(Op(IrBinaryOp.Less, R(A), K(5)), Block(new IrAssign(B, K(2))), null), new IrReturn(R(B)));
    var manager = new AnalysisManager(function).Provide(Constants());
    var point = new ProgramPoint(function.Body, 3);
    Assert.That(manager.Facts.Get<ConstantFact>(B, point), Is.EqualTo(ConstantFact.Of(2)));
    manager.InvalidateValue(A);
    Assert.That(manager.IsCached<ConstantFact>(R(B), point), Is.False);
  }

  /// <summary>The scenario: a store through an unknown pointer drops the load and keeps the arithmetic.</summary>
  [Test]
  public void AStoreThroughAnUnknownPointer_KeepsArithmeticFacts() {
    var function = Function([X, Y, P], new IrDeclare(S, Op(IrBinaryOp.Add, R(X), R(Y))), new IrReturn(R(S)));
    var manager = new AnalysisManager(function).Provide(Constants());
    var end = new ProgramPoint(function.Body, 1);
    manager.Facts.Get<ConstantFact>(S, end);
    manager.Facts.Get<ConstantFact>(Load(P), end);
    Assert.Multiple(() => {
      Assert.That(manager.InvalidateRegion(MemoryRegion.Unknown), Is.EqualTo(1));
      Assert.That(manager.IsCached<ConstantFact>(R(S), end), Is.True);
      Assert.That(manager.IsCached<ConstantFact>(Load(P), end), Is.False);
    });
  }

  /// <summary>Test design 6: by region, a fact written from memory is memory-dependent too; an oracle spares what cannot overlap.</summary>
  [Test]
  public void RegionInvalidation_FollowsTheWritesAndAsksTheOracle() {
    var function = Function([P, Q], new IrDeclare(T, Load(P)), new IrDeclare(U, Op(IrBinaryOp.Add, R(T), K(1))), new IrDeclare(S, Load(Q)), new IrReturn(R(U)));
    var end = new ProgramPoint(function.Body, 3);
    AnalysisManager Asked(IAliasOracle? oracle) {
      var manager = new AnalysisManager(function).Provide(Constants());
      if (oracle is not null)
        manager.UseAlias(oracle);

      foreach (var local in new[] { T, U, S })
        manager.Facts.Get<ConstantFact>(local, end);

      return manager;
    }

    var separate = new Disjoint();
    var spared = Asked(separate);
    var blunt = Asked(null);
    Assert.Multiple(() => {
      Assert.That(spared.InvalidateRegion(MemoryRegion.Of(P)), Is.EqualTo(2), "t and u rest on p");
      Assert.That(spared.IsCached<ConstantFact>(R(S), end), Is.True, "the oracle says q is not p");
      Assert.That(separate.Asked, Does.Contain((MemoryRegion.Of(Q), MemoryRegion.Of(P))));
      Assert.That(blunt.InvalidateRegion(MemoryRegion.Of(P)), Is.EqualTo(3), "without an oracle every memory-dependent fact goes");
    });
  }

  private sealed class Disjoint : IAliasOracle {
    public List<(MemoryRegion, MemoryRegion)> Asked { get; } = [];
    public bool MayOverlap(MemoryRegion first, MemoryRegion second) {
      this.Asked.Add((first, second));
      return first == second;
    }
  }

  [Test]
  public void TheRegionsOfAnExpression_AreItsLoads() {
    var call = new IrCall("g", IrType.U32, []);
    Assert.Multiple(() => {
      Assert.That(MemoryRegion.Read(Op(IrBinaryOp.Add, R(X), K(1))), Is.Empty);
      Assert.That(MemoryRegion.Read(Load(P)), Is.EquivalentTo(new[] { MemoryRegion.Of(P) }));
      Assert.That(MemoryRegion.Read(new IrArrayLoad(new IrArrayLoad(R(P), K(0)), K(1))), Does.Contain(MemoryRegion.Unknown));
      Assert.That(MemoryRegion.Read(call), Is.EquivalentTo(new[] { MemoryRegion.Unknown }));
      Assert.That(MemoryRegion.Unknown.IsUnknown && !MemoryRegion.Of(P).IsUnknown, Is.True);
      Assert.That((MemoryRegion.Unknown.ToString(), MemoryRegion.Of(P).ToString()), Is.EqualTo(("unknown", "p")));
    });
  }

  /// <summary>A field of a variable reads that variable's region; conversions and choices are pure arithmetic.</summary>
  [Test]
  public void FieldsConversionsAndChoices_HaveTheirRegions() {
    var record = new IrLocal("r", IrType.U32);
    var field = new IrFieldLoad(R(record), new IrField("X", IrType.U32, false));
    var pure = new IrConditional(new IrConst(IrType.Bool, 1), new IrConvert(IrType.U32, R(X), IrConversion.Wrap), K(0));
    Assert.Multiple(() => {
      Assert.That(MemoryRegion.Read(field), Is.EquivalentTo(new[] { MemoryRegion.Of(record) }));
      Assert.That(MemoryRegion.Read(pure), Is.Empty);
    });
  }

  /// <summary>A variable written inside an expression - a step - rests on what the expression reads.</summary>
  [Test]
  public void AVariableWrittenByAStep_RestsOnIt() {
    var function = Function([X], new IrDeclare(A, R(X)), new IrExprStmt(new IrStep(R(A), true, true, false)), new IrReturn(R(A)));
    var manager = new AnalysisManager(function).Provide(Constants());
    var point = new ProgramPoint(function.Body, 2);
    manager.Facts.Get<ConstantFact>(A, point);
    Assert.That(manager.InvalidateValue(X), Is.EqualTo(1));
  }

  /// <summary>Without the check, a cached fact read between an edit and its invalidation is answered as it was.</summary>
  [Test]
  public void WithoutTheCheck_AStaleFactIsAnswered() {
    var function = Function([X], new IrDeclare(A, K(4)), new IrReturn(R(A)));
    var manager = new AnalysisManager(function) { CheckStaleReads = false }.Provide(Constants());
    var point = new ProgramPoint(function.Body, 1);
    manager.Facts.Get<ConstantFact>(A, point);
    manager.Edit(function with { Name = "g" });
    Assert.That(manager.Facts.Get<ConstantFact>(A, point), Is.EqualTo(ConstantFact.Of(4)));
  }

  /// <summary>A cached fact is answered without the provider; the facade's other questions go to the provider.</summary>
  [Test]
  public void CachedFacts_AreAnsweredWithoutTheProvider() {
    var computed = 0;
    var function = Function([X], new IrDeclare(A, K(4)), new IrReturn(Op(IrBinaryOp.Add, R(A), R(X))));
    var manager = new AnalysisManager(function).Provide(Constants(() => ++computed));
    var point = new ProgramPoint(function.Body, 1);
    var facts = manager.Facts;
    Assert.Multiple(() => {
      Assert.That(facts.Get<ConstantFact>(A, point), Is.EqualTo(ConstantFact.Of(4)));
      Assert.That(facts.Get<ConstantFact>(A, point), Is.EqualTo(ConstantFact.Of(4)));
      Assert.That(manager.FactHits, Is.EqualTo(1));
      Assert.That(facts.Decide(Op(IrBinaryOp.Equal, R(A), K(4)), point), Is.EqualTo(Truth.True));
      Assert.That(facts.Explain<ConstantFact>(R(A), point).Because, Has.Count.EqualTo(1));
      Assert.That(computed, Is.EqualTo(1));
      Assert.That(manager.Facts, Is.SameAs(facts));
      Assert.That(() => manager.Provide(Constants()), Throws.InvalidOperationException);
    });
  }

  [Test]
  public void AProviderThatDecidesNothing_LeavesComparisonsUnknown() {
    var function = Function([X], new IrReturn(R(X)));
    var key = new AnalysisKey<IFactProvider<ConstantFact>>("fixed", static (_, _) => new ValueFactsTests.FixedProvider(_ => ConstantFact.Of(1)));
    var manager = new AnalysisManager(function).Provide(key);
    Assert.That(manager.Facts.Decide(Op(IrBinaryOp.Equal, R(X), K(1)), ProgramPoint.Entry(function.Body)), Is.EqualTo(Truth.Unknown));
  }

  /// <summary>An edit drops the facts of blocks the new function lacks; a fact of a kept block is stale until the edit is acknowledged.</summary>
  [Test]
  public void AnEdit_DropsFactsOfLostBlocks_AndMakesTheRestStale() {
    var inner = Block(new IrAssign(A, K(2)));
    var function = Function([X], new IrDeclare(A, K(1)), new IrIf(Op(IrBinaryOp.Less, R(X), K(5)), inner, null), new IrReturn(R(A)));
    var manager = new AnalysisManager(function) { CheckStaleReads = true }.Provide(Constants());
    var body = ProgramPoint.End(function.Body);
    var kept = ProgramPoint.End(inner);
    manager.Facts.Get<ConstantFact>(A, body);
    manager.Facts.Get<ConstantFact>(A, kept);
    var edited = function with { Body = Block([.. function.Body.Statements.Take(2), new IrReturn(K(0))]) };
    manager.Edit(edited);
    Assert.Multiple(() => {
      Assert.That(manager.IsCached<ConstantFact>(R(A), body), Is.False, "the old body is no block of the new function");
      Assert.That(manager.IsCached<ConstantFact>(R(A), kept), Is.True);
      Assert.That(Fails(() => manager.Facts.Get<ConstantFact>(A, kept)).Diagnostic.Message,
        Is.EqualTo("stale fact: 'constant' result for 'f' was read after the IR changed without invalidation"));
    });
    manager.Invalidate(PreservedAnalyses.None);
    Assert.That(manager.Facts.Get<ConstantFact>(A, kept), Is.EqualTo(ConstantFact.Of(2)));
    manager.Clear();
    Assert.That(manager.IsCached<ConstantFact>(R(A), kept), Is.False);
  }

  // ---- incremental equals from scratch ----

  /// <summary>Test design 7 at the size of the fast tier.</summary>
  [Test]
  public void IncrementalFacts_EqualFreshOnes() => Assert.That(IncrementalDifferences(301, 40), Is.EqualTo((0, 0)));

  /// <summary>Test design 7 and the measurements: 1 000 seeded edit sequences, seed 301.</summary>
  [Test, Category("Slow")]
  public void IncrementalFacts_EqualFreshOnes_OnAThousandSequences() {
    var (differences, violations) = IncrementalDifferences(301, 1000);
    TestContext.Out.WriteLine($"incremental against from scratch: {differences} differences, {violations} facts wrongly kept, {_hits} recomputations avoided");
    Assert.That((differences, violations), Is.EqualTo((0, 0)));
  }

  private static long _hits;

  /// <summary>
  /// Edit sequences on seeded random functions, half straight-line and half with branches and loops: each
  /// edit replaces the value of one assignment, and the manager is told what a pass would tell it. After
  /// every edit each fact still cached must equal the fact a fresh analysis gives, and no fact the cache
  /// answers may be refuted by running the function.
  /// </summary>
  internal static (int Differences, int Violations) IncrementalDifferences(int seed, int sequences) {
    var (differences, violations) = (0, 0);
    _hits = 0;
    var random = new Random(seed);
    for (var sequence = 0; sequence < sequences; ++sequence) {
      var function = RandomIr.Generate(seed + sequence, new RandomIrOptions(Depth: sequence % 2 == 0 ? 0 : 2));
      var manager = new AnalysisManager(function) { CheckStaleReads = true }.Provide(Constants());
      AskEverything(manager);
      for (var edit = 0; edit < 3; ++edit) {
        var (edited, changed) = Edit(function, random);
        manager.Edit(edited);
        manager.Invalidate(PreservedAnalyses.None);
        manager.InvalidateValue(changed);
        function = edited;
        var fresh = new ValueFacts(function).Add(new ConstantAnalysis(function));
        foreach (var (local, point) in Questions(manager.Facts))
          if (manager.IsCached<ConstantFact>(R(local), point) && manager.Facts.Get<ConstantFact>(local, point) != fresh.Get<ConstantFact>(local, point))
            ++differences;

        AskEverything(manager);
        var inputs = Enumerable.Range(0, 4).Select(_ => function.Parameters.Select(_ => (object)(uint)random.Next(0, 8)).ToArray());
        violations += FactChecker.Run(manager.Facts, inputs).Count;
      }

      _hits += manager.FactHits;
    }

    return (differences, violations);
  }

  private static IEnumerable<(IrLocal Local, ProgramPoint Point)> Questions(ValueFacts facts) {
    var locals = facts.Function.Parameters.Concat(facts.Function.Locals).ToList();
    foreach (var block in facts.Layout.Blocks)
      for (var index = 0; index <= block.Statements.Count; ++index) {
        var point = new ProgramPoint(block, index);
        foreach (var local in locals.Where(local => facts.Layout.Defined(local, point)))
          yield return (local, point);
      }
  }

  private static void AskEverything(AnalysisManager manager) {
    foreach (var (local, point) in Questions(manager.Facts).ToList())
      manager.Facts.Get<ConstantFact>(local, point);
  }

  /// <summary>
  /// Replaces the value of one assignment or initialised declaration other than a loop counter's, which
  /// could make the loop run on; the blocks not on the way to it stay the same nodes.
  /// </summary>
  private static (IrFunction Edited, IrLocal Changed) Edit(IrFunction function, Random random) {
    var targets = Blocks(function).SelectMany(block => block.Statements).Where(statement => statement is IrAssign { Local.Name: not ['i', ..] } or IrDeclare { Initializer: not null, Local.Name: not ['i', ..] }).ToList();
    var target = targets[random.Next(targets.Count)];
    var (local, value) = target is IrAssign assign ? (assign.Local, assign.Value) : (((IrDeclare)target).Local, ((IrDeclare)target).Initializer!);
    IrExpr replacement = random.Next(3) switch {
      0 => K(random.Next(0, 8)),
      1 => Op(IrBinaryOp.Add, value, K(random.Next(1, 4))),
      _ => R(function.Parameters[random.Next(function.Parameters.Count)])
    };
    var rebuilt = IrTree.With(target, [replacement], []);
    return (function with { Body = Replace(function.Body, target, rebuilt) }, local);
  }

  private static IrBlock Replace(IrBlock block, IrStmt target, IrStmt replacement) {
    var statements = block.Statements.Select(statement => Replace(statement, target, replacement)).ToList();
    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  private static IrStmt Replace(IrStmt statement, IrStmt target, IrStmt replacement) {
    if (ReferenceEquals(statement, target))
      return replacement;

    if (statement is IrBlock block)
      return Replace(block, target, replacement);

    var blocks = IrTree.Blocks(statement);
    var rebuilt = blocks.Select(inner => Replace(inner, target, replacement)).ToList();
    return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
  }

}
