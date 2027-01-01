using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>The module analysis manager (#90): module analyses cached like function analyses, and the managers of the module's functions.</summary>
[TestFixture]
public sealed class ModuleAnalysisManagerTests {

  private static readonly IrFunction F = AnalysisManagerTests.Empty;
  private static readonly IrFunction G = AnalysisManagerTests.Empty with { Name = "g" };

  private static IrModule Of(params IrFunction[] functions) => new("m", functions);

  [Test]
  public void AModuleAnalysis_IsComputedOnceAfterItsDependencies() {
    var log = new List<string>();
    var count = new ModuleAnalysisKey<int>("count", (module, _) => { log.Add("count"); return module.Functions.Count; });
    var twice = new ModuleAnalysisKey<int>("twice", (_, analyses) => { log.Add("twice"); return 2 * analyses.Get(count); }, count);
    var manager = new ModuleAnalysisManager(Of(F, G));
    manager.Register(twice);
    Assert.Multiple(() => {
      Assert.That(manager.Get(twice), Is.EqualTo(4));
      Assert.That(manager.Get(twice), Is.EqualTo(4));
      Assert.That(log, Is.EqualTo(new[] { "count", "twice" }));
      Assert.That(manager.IsCached(count), Is.True);
    });
  }

  [Test]
  public void TheManagerOfAFunction_IsMadeOnceAndFoundByName() {
    var manager = new ModuleAnalysisManager(Of(F, G));
    var first = manager.For("g");
    Assert.Multiple(() => {
      Assert.That(manager.For("g"), Is.SameAs(first));
      Assert.That(manager.For("g").Function, Is.SameAs(G));
      Assert.That(() => manager.For("h"), Throws.InstanceOf<KeyNotFoundException>().With.Message.EqualTo("'m' has no function 'h'."));
      Assert.That(() => manager.For(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>An edit hands each function manager its new function, drops the managers of removed functions and leaves unchanged ones alone.</summary>
  [Test]
  public void AnEdit_ReachesTheFunctionManagers() {
    var probe = new AnalysisKey<int>("probe", static (_, _) => 1);
    var count = new ModuleAnalysisKey<int>("count", static (module, _) => module.Functions.Count);
    var h = F with { Name = "h" };
    var manager = new ModuleAnalysisManager(Of(F, G, h)) { CheckStaleReads = true };
    manager.Get(count);
    var (f, g) = (manager.For("f"), manager.For("g"));
    manager.For("h");
    f.Get(probe);
    g.Get(probe);
    var changed = F with { ReturnType = IrType.I32 };
    manager.Edit(Of(changed, G));
    Assert.Multiple(() => {
      Assert.That(f.Function, Is.SameAs(changed));
      Assert.That(() => f.Get(probe), Throws.InstanceOf<FactException>(), "the changed function's results are stale");
      Assert.That(g.Get(probe), Is.EqualTo(1), "an unchanged function is not edited");
      Assert.That(() => manager.Get(count), Throws.InstanceOf<FactException>().With.Message.Contains("PLY0304"));
      Assert.That(manager.Module.Functions, Has.Count.EqualTo(2));
      Assert.That(() => manager.For("h"), Throws.InstanceOf<KeyNotFoundException>(), "the manager of a removed function is dropped");
    });
    Assert.Multiple(() => {
      Assert.That(manager.Invalidate(PreservedAnalyses.None.Preserve(probe)).Select(key => key.Name), Is.EqualTo(new[] { "count" }));
      Assert.That(f.Get(probe), Is.EqualTo(1));
      Assert.That(f.IsCached(probe) && g.IsCached(probe), Is.True);
    });
    manager.Clear();
    Assert.That(manager.IsCached(count) || f.IsCached(probe) || g.IsCached(probe), Is.False);
  }

  [Test]
  public void TheModuleManager_PassesTheCheckAndTheBudgetOn() {
    var budget = new AnalysisBudget(2, 2, 2);
    var manager = new ModuleAnalysisManager(Of(F), budget) { CheckStaleReads = false };
    Assert.Multiple(() => {
      Assert.That(manager.CheckStaleReads, Is.False);
      Assert.That(manager.For("f").CheckStaleReads, Is.False);
      Assert.That(manager.For("f").Scheduler.Budget, Is.SameAs(budget));
    });
  }

  [Test]
  public void ACycleOfModuleAnalyses_IsRefused() {
    ModuleAnalysisKey<int>? self = null;
    self = new ModuleAnalysisKey<int>("self", (_, analyses) => analyses.Get(self!));
    Assert.That(() => new ModuleAnalysisManager(Of(F)).Get(self), Throws.InstanceOf<FactException>().With.Message.EqualTo("error PLY0303: analysis 'self' depends on itself through self -> self"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var manager = new ModuleAnalysisManager(Of(F));
    Assert.Multiple(() => {
      Assert.That(() => new ModuleAnalysisManager(null!), Throws.ArgumentNullException);
      Assert.That(() => new ModuleAnalysisManager(Of(F), new AnalysisBudget(1, 0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => manager.Register(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Get<int>(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Edit(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Invalidate(null!), Throws.ArgumentNullException);
    });
  }

}
