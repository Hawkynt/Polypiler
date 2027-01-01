using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The registry of the optimization numbers (#157, step 2): every rule, pass and target pass with its
/// stage and kind, which decides what runs at a level and which numbers <c>--disable-opt</c> takes.
/// </summary>
[TestFixture]
public sealed class PassRegistryTests {

  private static PassEntry Entry(string id, PassStage stage = PassStage.Target, PassKind kind = PassKind.Optional) => new(id, "test " + id, stage, kind);

  [Test]
  public void TheCore_HoldsEveryRuleEveryModulePassAndTheRequiredSpecialisations() {
    var core = PassRegistry.Core;
    Assert.That(RuleTable.Default.Ids.Select(id => core.Find(id)!.Stage), Is.All.EqualTo(PassStage.Rules));
    Assert.That(IrPassPipeline.Default.Ids.Select(id => core.Find(id)!.Stage), Is.All.EqualTo(PassStage.ModulePasses));
    Assert.That(core.Find(PyIntSpecialization.Id), Is.EqualTo(new PassEntry(PyIntSpecialization.Id, PyIntSpecialization.Name, PassStage.Specialize, PassKind.Required)));
    Assert.That(core.Entries.Where(entry => entry.Kind == PassKind.Required).Select(entry => entry.Id), Is.EqualTo(new[] { PyIntSpecialization.Id, PyProtocolResolution.Id }));
  }

  [Test]
  public void TheEntries_AreInStageOrderThenByNumber() {
    var registry = new PassRegistry([Entry("O0501"), Entry("O0100", PassStage.Rules), Entry("O0062", PassStage.Specialize), Entry("O0006", PassStage.ModulePasses), Entry("O0001", PassStage.ModulePasses)]);
    Assert.That(registry.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "O0062", "O0100", "O0001", "O0006", "O0501" }));
    Assert.That(registry.Ids, Is.EqualTo(new[] { "O0001", "O0006", "O0062", "O0100", "O0501" }));
  }

  /// <summary>The target passes of several backends share a number: registered again in the same stage and kind, it is one entry.</summary>
  [Test]
  public void OneNumberInTheSameStageAndKind_IsOneEntry() {
    var registry = PassRegistry.Core.With([Entry("O0500"), Entry("O0501"), new("O0501", "another backend's name", PassStage.Target, PassKind.Optional)]);
    Assert.That(registry.Entries.Count(entry => entry.Id == "O0501"), Is.EqualTo(1));
    Assert.That(registry.Find("O0501")!.Name, Is.EqualTo("test O0501"), "the first registration names it");
    Assert.That(registry.Entries, Has.Count.EqualTo(PassRegistry.Core.Entries.Count + 2));
  }

  [TestCase(PassStage.Rules, PassKind.Optional)]
  [TestCase(PassStage.Target, PassKind.Required)]
  public void OneNumberInAnotherStageOrKind_IsRefused(PassStage stage, PassKind kind)
    => Assert.That(() => new PassRegistry([Entry("O0501"), Entry("O0501", stage, kind)]),
      Throws.ArgumentException.With.Message.Contains("O0501 is registered twice"));

  [TestCase("O1")]
  [TestCase("o0001")]
  [TestCase("0001")]
  public void AMalformedNumber_IsRefused(string id)
    => Assert.That(() => new PassRegistry([Entry(id)]), Throws.ArgumentException.With.Message.Contains($"'{id}'"));

  [Test]
  public void AnUnknownNumber_IsFoundNowhere() {
    Assert.That(PassRegistry.Core.Find("O9999"), Is.Null);
    Assert.That(PassRegistry.Core.Runs("O9999", OptimizationLevel.Default, new HashSet<string>()), Is.False);
  }

  /// <summary>Test design 12 and 22 of #157: a required pass runs at every level, an optional one not at none; a disabled pass never.</summary>
  [TestCase(PassKind.Required, OptimizationLevel.None, false, true)]
  [TestCase(PassKind.Required, OptimizationLevel.Default, false, true)]
  [TestCase(PassKind.Optional, OptimizationLevel.None, false, false)]
  [TestCase(PassKind.Optional, OptimizationLevel.Default, false, true)]
  [TestCase(PassKind.Required, OptimizationLevel.Default, true, false)]
  [TestCase(PassKind.Optional, OptimizationLevel.Default, true, false)]
  public void TheLevelAndTheDisabledNumbers_DecideWhatRuns(PassKind kind, OptimizationLevel level, bool disabled, bool runs) {
    var registry = new PassRegistry([Entry("O0700", PassStage.Specialize, kind)]);
    Assert.That(registry.Runs("O0700", level, disabled ? new HashSet<string> { "O0700" } : new HashSet<string>()), Is.EqualTo(runs));
  }

  /// <summary><c>translate</c> takes the numbers of its registry: the core and the target passes of every backend.</summary>
  [Test]
  public void Translate_RegistersTheTargetPassesOfItsBackends() {
    var registry = TranslateCommand.Registry;
    Assert.That(registry.Find("O0500")!.Stage, Is.EqualTo(PassStage.Target));
    Assert.That(registry.Find("O0501")!.Stage, Is.EqualTo(PassStage.Target));
    Assert.That(registry.Find("O0503")!.Name, Is.EqualTo("region release"));
    Assert.That(PassRegistry.Core.Ids, Is.SubsetOf(registry.Ids));
  }

}
