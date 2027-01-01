using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.DataFlow.Testing;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-dir-round-trip.feature</c> (#2210): the prototype fixtures converted
/// into DIR and structured back, against the original tree as the oracle.
/// </summary>
[Binding, Scope(Feature = "The tree-DIR round trip")]
public sealed class DirRoundTripSteps {

  /// <summary>The fixture whose functions the idempotence scenario round-trips: loops, a switch and exits through both.</summary>
  private const string Idempotent = "wide/RunLength.cs";

  /// <summary>The fixture whose async functions stay trees.</summary>
  private const string Awaiting = "async/Pipeline.cs";

  private readonly List<string> _files = [];
  private readonly List<(string File, IrModule Original, IrModule Round)> _modules = [];
  private readonly List<Diagnostic> _diagnostics = [];
  private IrModule? _original;
  private IrModule? _once;
  private IrModule? _twice;

  /// <summary>The C# files of the prototype fixtures.</summary>
  [Given("^every fixture under tests/fixtures/prototype$")]
  public void EveryFixture() => this._files.AddRange(DataFlowRoundTrip.Files());

  /// <summary>Each fixture the frontend imports alone, round-tripped.</summary>
  [When("^each function is converted to DIR and structured back$")]
  public void RoundTripEach() {
    foreach (var file in this._files)
      if (DataFlowRoundTrip.Imported(file) is { } module)
        this._modules.Add((file, module, DataFlowRoundTrip.Of(module, this._diagnostics)));

    Assert.That(this._modules, Is.Not.Empty);
  }

  /// <summary>The generated calls of every function of scalars, on the original and round-tripped.</summary>
  [Then("^IrInterpreter gives the same results and output as on the original$")]
  public void SameOutcomes() {
    var mismatches = this._modules.SelectMany(module => DataFlowRoundTrip.Compare(module.Original, module.Round).Mismatches.Select(mismatch => $"{module.File}: {mismatch}")).ToList();
    Assert.Multiple(() => {
      Assert.That(this._diagnostics.Where(diagnostic => diagnostic.Code == "PLY4103"), Is.Empty, "no function of a fixture is dispatched");
      Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} calls differ");
    });
  }

  /// <summary>
  /// Every backend in every profile takes each of the first fixtures round-tripped that it takes as
  /// written. Every fixture in every profile is the unit tier's sweep (<c>RoundTripTests</c>, category
  /// Sweep), which this slice stands for here.
  /// </summary>
  [Then("^every backend accepts the module in every profile$")]
  public void EveryBackendAccepts() {
    var refused = new ConcurrentBag<string>();
    var first = PrototypeFixture.First.Select(name => name + ".cs").Where(this._files.Contains).ToList();
    var targets = TranslateCommand.SupportedTargets().SelectMany(target => target.Profiles.Select(profile => (target.Backend, Profile: profile))).ToList();
    Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, target => {
      foreach (var difference in DataFlowRoundTrip.Accepts(target.Backend, target.Profile, first).Differing)
        refused.Add($"{target.Backend} {target.Profile}: {difference}");
    });
    Assert.That(refused.Take(20), Is.Empty, $"{refused.Count} fixtures refused round-tripped");
  }

  /// <summary>A fixture round-tripped once.</summary>
  [Given("^a function that has been round-tripped once$")]
  public void RoundTrippedOnce() => this._once = DataFlowRoundTrip.Of(DataFlowRoundTrip.Imported(Idempotent)!, []);

  /// <summary>The same fixture round-tripped a second time.</summary>
  [When("^it is round-tripped again$")]
  public void RoundTripAgain() => this._twice = DataFlowRoundTrip.Of(this._once!, []);

  /// <summary>The text of both round trips.</summary>
  [Then("^its IR text is unchanged$")]
  public void TextUnchanged() => Assert.That(DataFlowRoundTrip.Text(this._twice!), Is.EqualTo(DataFlowRoundTrip.Text(this._once!)));

  /// <summary>A fixture with async functions.</summary>
  [Given("^a fixture function holding an await$")]
  public void AwaitingFixture() {
    this._original = DataFlowRoundTrip.Imported(Awaiting)!;
    Assert.That(this._original.Functions.Any(function => IrTree.Nodes(function.Body).OfType<IrAwait>().Any()), Is.True);
  }

  /// <summary>The round trip of the fixture.</summary>
  [When("^the round trip runs$")]
  public void RoundTrip() => this._once = DataFlowRoundTrip.Of(this._original!, this._diagnostics);

  /// <summary>Every function holding an await is reported and is the original's very function.</summary>
  [Then("^PLY4107 is reported and the function is unchanged$")]
  public void ReportedUnchanged() {
    var awaiting = this._original!.Functions.Where(function => IrTree.Nodes(function.Body).OfType<IrAwait>().Any()).ToList();
    var reported = this._diagnostics.Where(diagnostic => diagnostic.Code == "PLY4107").Select(diagnostic => diagnostic.Message).ToList();
    Assert.Multiple(() => {
      // Each is reported for the first construct without a DIR form it holds, at least one for its await.
      Assert.That(reported, Has.Some.Matches<string>(message => awaiting.Any(function => message.StartsWith($"'{function.Name}' stays a tree: await", StringComparison.Ordinal))));
      foreach (var function in awaiting) {
        Assert.That(reported, Has.Some.StartWith($"'{function.Name}' stays a tree: "));
        Assert.That(this._once!.Functions.Single(candidate => candidate.Name == function.Name), Is.SameAs(function));
      }
    });
  }

}
