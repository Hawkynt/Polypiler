using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Analysis;
using Polypiler.DataFlow.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>
/// The steps of <c>tests/features/intrinsics/ana-dir-dominance-loops.feature</c> (#2211): the loops and
/// dominators of DIR functions, asked of the analysis manager, and random graphs against brute force.
/// </summary>
[Binding, Scope(Feature = "Dominance and loops of DIR")]
public sealed class DirDominanceSteps {

  private DirFunction? _function;
  private LoopInfo? _loops;
  private DominatorTree? _dominators;
  private readonly List<DirFunction> _graphs = [];
  private readonly List<DominatorTree> _trees = [];

  /// <summary>The loop of the core feature.</summary>
  [Given("^the DIR function sum of the core feature$")]
  public void Sum() => this._function = DirText.Parse(DirInterpreterSteps.Sum);

  /// <summary>The two-entry loop of the structuring feature, whose blocks a and b are the scenario's A and B.</summary>
  [Given("^the irreducible fixture of the structuring feature$")]
  public void Irreducible()
    => this._function = DirText.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", "irreducible", "two-entry.dir")));

  /// <summary>Random graphs of a range of sizes from a seed.</summary>
  [Given("^(\\d+) random DIR graphs of (\\d+) to (\\d+) blocks with seed (\\d+)$")]
  public void RandomGraphs(int count, int smallest, int largest, int seed) {
    var random = new Random(seed);
    for (var graph = 0; graph < count; ++graph)
      this._graphs.Add(DirAnalysisOracle.Random(random, random.Next(smallest, largest + 1)));
  }

  /// <summary>The loops, from the function's analysis manager.</summary>
  [When("^LoopInfo is computed$")]
  public void ComputeLoops() {
    var manager = DirAnalyses.Manager(this._function!);
    this._loops = manager.Get(DirAnalyses.Loops);
    this._dominators = manager.Get(DirAnalyses.Dominators);
  }

  /// <summary>The dominator tree of every graph.</summary>
  [When("^DominatorTree is computed$")]
  public void ComputeDominators() => this._trees.AddRange(this._graphs.Select(graph => DirAnalyses.Manager(graph).Get(DirAnalyses.Dominators)));

  /// <summary>The one loop, its header, its latch and its exit.</summary>
  [Then("^there is one loop with header \"(\\w+)\", latch \"(\\w+)\" and exit \"(\\w+)\"$")]
  public void OneLoop(string header, string latch, string exit) {
    var loop = this._loops!.Loops.Single();
    Assert.Multiple(() => {
      Assert.That(this.Name(loop.Header), Is.EqualTo(header));
      Assert.That(loop.Latches.Select(this.Name), Is.EqualTo(new[] { latch }));
      Assert.That(loop.ExitBlocks.Select(this.Name), Is.EqualTo(new[] { exit }));
    });
  }

  /// <summary>A block dominates two others.</summary>
  [Then("^\"(\\w+)\" dominates \"(\\w+)\" and \"(\\w+)\"$")]
  public void Dominates(string dominator, string first, string second) {
    var block = this.Block(dominator);
    Assert.That(new[] { first, second }.Select(name => this._dominators!.Dominates(block, this.Block(name))), Is.All.True);
  }

  /// <summary>No natural loop contains either block.</summary>
  [Then("^it reports no natural loop over (\\w+) and (\\w+)$")]
  public void NoLoop(string first, string second) {
    Assert.Multiple(() => {
      Assert.That(this._loops!.Loops, Is.Empty);
      Assert.That(new[] { first, second }.Select(name => this._loops.LoopOf(this.Block(name))), Is.All.Null);
    });
  }

  /// <summary>The blocks form one irreducible region.</summary>
  [Then("^it marks \\{(\\w+), (\\w+)\\} as irreducible$")]
  public void Marked(string first, string second) {
    var region = this._loops!.IrreducibleRegions.Single();
    Assert.That(region, Is.EquivalentTo(new[] { this.Block(first), this.Block(second) }));
  }

  /// <summary>Every immediate dominator of every graph is the one brute force finds.</summary>
  [Then("^every immediate dominator equals the brute-force answer$")]
  public void AgreesWithBruteForce() {
    var disagreements = new List<string>();
    var blocks = 0;
    foreach (var (graph, tree) in this._graphs.Zip(this._trees)) {
      var expected = DirAnalysisOracle.ImmediateDominators(DirAnalysisOracle.Successors(graph));
      foreach (var block in graph.Blocks) {
        ++blocks;
        var actual = tree.ImmediateDominatorOf(block)?.Index ?? -1;
        if (actual != expected[block.Index])
          disagreements.Add($"{DirText.Print(graph)}: {block} has {actual}, brute force {expected[block.Index]}");
      }
    }

    TestContext.Out.WriteLine($"{this._graphs.Count} graphs, {blocks} immediate dominators, {disagreements.Count} disagreements");
    Assert.That(disagreements, Is.Empty);
  }

  private string Name(DirBlock block) => this._function!.NameOf(block)!;

  /// <summary>A block by name; the scenario writes the fixture's blocks a and b as A and B.</summary>
  private DirBlock Block(string name) => this._function!.Blocks.Single(block => string.Equals(this._function.NameOf(block), name, StringComparison.OrdinalIgnoreCase));

}
