using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Analysis;
using Polypiler.Core.IR;
using Polypiler.DataFlow.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.DataFlow;

/// <summary>Dominators, post-dominators, loops and liveness of DIR functions (#2211), and their keys in the analysis manager.</summary>
[TestFixture]
public sealed class DirAnalysisTests {

  /// <summary>Two loops, one inside the other, around a branch to two exits.</summary>
  private const string Nested = """
    fn nested(n: i32) -> i32 {
    entry: jump outer(0, 0)
    outer(i: i32, s: i32):
      c = lt.i32 i, n
      branch c, prepare(), exit(s)
    prepare(): jump inner(0, s)
    inner(j: i32, t: i32):
      d = lt.i32 j, i
      branch d, body(), next(t)
    body():
      t1 = add.i32 t, j
      j1 = add.i32 j, 1
      jump inner(j1, t1)
    next(u: i32):
      i1 = add.i32 i, 1
      jump outer(i1, u)
    exit(r: i32): return r
    }
    """;

  /// <summary>A function with a block nothing jumps to.</summary>
  private const string Unreachable = """
    fn dead(n: i32) -> i32 {
    entry: jump exit(n)
    orphan():
      m = add.i32 n, 1
      jump orphan()
    exit(r: i32): return r
    }
    """;

  /// <summary>A branch to two blocks that join again.</summary>
  private const string Diamond = """
    fn diamond(c: bool, a: i32) -> i32 {
    entry: branch c, left(), right()
    left():
      l = add.i32 a, 1
      jump join(l)
    right(): jump join(a)
    join(v: i32): return v
    }
    """;

  private static DirFunction Sum => DirText.Parse(DirTextTests.Sum);

  private static DirFunction Fixture(string name)
    => DirText.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", "irreducible", name)));

  private static DirBlock Block(DirFunction function, string name) => function.Blocks.Single(block => function.NameOf(block) == name);

  private static string[] Names(DirFunction function, System.Collections.Generic.IEnumerable<DirBlock> blocks) => [.. blocks.Select(block => function.NameOf(block)!)];

  private static string[] Names(DirFunction function, System.Collections.Generic.IEnumerable<DirValue> values) => [.. values.Select(value => function.NameOf(value)!)];

  /// <summary>Row 1: the loop of sum has its header, latch and exit, and the header dominates both.</summary>
  [Test]
  public void TheLoopOfSum_HasItsHeaderLatchAndExit() {
    var function = Sum;
    var dominators = DominatorTree.Compute(function);
    var loops = LoopInfo.Compute(dominators);
    var (loop, body, exit) = (Block(function, "loop"), Block(function, "body"), Block(function, "exit"));
    Assert.Multiple(() => {
      Assert.That(loops.Loops, Has.Count.EqualTo(1));
      var only = loops.Loops[0];
      Assert.That(only.Header, Is.EqualTo(loop));
      Assert.That(Names(function, only.Latches), Is.EqualTo(new[] { "body" }));
      Assert.That(Names(function, only.ExitBlocks), Is.EqualTo(new[] { "exit" }));
      Assert.That(Names(function, only.ExitingBlocks), Is.EqualTo(new[] { "loop" }));
      Assert.That(Names(function, only.EnteringBlocks), Is.EqualTo(new[] { "entry" }));
      Assert.That(Names(function, only.Blocks.OrderBy(block => block.Index)), Is.EqualTo(new[] { "loop", "body" }));
      Assert.That((only.Depth, only.Parent, only.SubLoops), Is.EqualTo((1, (LoopInfo.Loop?)null, Array.Empty<LoopInfo.Loop>())));
      Assert.That(loops.TopLevelLoops, Is.EqualTo(new[] { only }));
      Assert.That((loops.LoopOf(body), loops.LoopOf(exit), loops.DepthOf(body), loops.DepthOf(exit)), Is.EqualTo((only, (LoopInfo.Loop?)null, 1, 0)));
      Assert.That(only.Contains(body) && !only.Contains(exit), Is.True);
      Assert.That(dominators.Dominates(loop, body) && dominators.Dominates(loop, exit) && !dominators.Dominates(body, exit), Is.True);
      Assert.That(dominators.StrictlyDominates(loop, body) && !dominators.StrictlyDominates(body, loop), Is.True);
      Assert.That((dominators.ImmediateDominatorOf(body), dominators.ImmediateDominatorOf(exit), dominators.ImmediateDominatorOf(function.Entry)), Is.EqualTo(((DirBlock?)loop, (DirBlock?)loop, (DirBlock?)null)));
      Assert.That(Names(function, dominators.ChildrenOf(loop)), Is.EquivalentTo(new[] { "body", "exit" }));
      Assert.That(loops.IrreducibleRegions, Is.Empty);
    });
  }

  /// <summary>Row 2: loops nest, the inner one at depth 2 under the outer one.</summary>
  [Test]
  public void NestedLoops_NestToDepthTwo() {
    var function = DirText.Parse(Nested);
    var loops = DirAnalyses.Manager(function).Get(DirAnalyses.Loops);
    var (outer, inner) = (loops.Loops.Single(loop => loop.Header == Block(function, "outer")), loops.Loops.Single(loop => loop.Header == Block(function, "inner")));
    Assert.Multiple(() => {
      Assert.That(loops.Loops, Is.EqualTo(new[] { outer, inner }));
      Assert.That((inner.Parent, inner.Depth, outer.Depth), Is.EqualTo(((LoopInfo.Loop?)outer, 2, 1)));
      Assert.That(outer.SubLoops, Is.EqualTo(new[] { inner }));
      Assert.That(loops.TopLevelLoops, Is.EqualTo(new[] { outer }));
      Assert.That(loops.DepthOf(Block(function, "body")), Is.EqualTo(2));
      Assert.That(loops.DepthOf(Block(function, "next")), Is.EqualTo(1));
      Assert.That(Names(function, inner.ExitBlocks), Is.EqualTo(new[] { "next" }));
      Assert.That(Names(function, outer.Latches), Is.EqualTo(new[] { "next" }));
      Assert.That(Names(function, outer.Blocks.OrderBy(block => block.Index)), Is.EqualTo(new[] { "outer", "prepare", "inner", "body", "next" }));
    });
  }

  /// <summary>Row 3: a cycle entered at two blocks is an irreducible region and no natural loop.</summary>
  [TestCase("two-entry.dir", new[] { "a", "b" })]
  [TestCase("three-entry.dir", new[] { "a", "b", "c" })]
  public void ACycleOfSeveralEntries_IsMarkedIrreducible(string fixture, string[] region) {
    var function = Fixture(fixture);
    var loops = LoopInfo.Compute(function);
    Assert.Multiple(() => {
      Assert.That(loops.Loops, Is.Empty);
      Assert.That(loops.IrreducibleRegions, Has.Count.EqualTo(1));
      Assert.That(Names(function, loops.IrreducibleRegions[0]), Is.EquivalentTo(region));
      Assert.That(region.All(name => loops.IsIrreducible(Block(function, name))), Is.True);
      Assert.That(loops.IsIrreducible(function.Entry), Is.False);
    });
  }

  /// <summary>Two irreducible regions one after the other are two regions, in the order the entry reaches them.</summary>
  [Test]
  public void TwoIrreducibleRegions_AreTwoRegionsInOrder() {
    var function = DirText.Parse("""
      fn f(c: bool) {
      entry: branch c, a(), b()
      a(): branch c, b(), middle()
      b(): jump a()
      middle(): branch c, d(), e()
      d(): branch c, e(), done()
      e(): jump d()
      done(): return
      }
      """);
    var loops = LoopInfo.Compute(function);
    Assert.Multiple(() => {
      Assert.That(loops.Loops, Is.Empty);
      Assert.That(loops.IrreducibleRegions.Select(region => Names(function, region.OrderBy(block => block.Index))), Is.EqualTo(new[] { new[] { "a", "b" }, new[] { "d", "e" } }));
    });
  }

  /// <summary>A natural loop around an irreducible region: the loop is reported and the region marked within it.</summary>
  [Test]
  public void AnIrreducibleRegionInsideALoop_IsMarkedWithinIt() {
    var function = DirText.Parse("""
      fn f(c: bool) {
      entry: jump head()
      head(): branch c, a(), b()
      a(): branch c, b(), tail()
      b(): branch c, a(), tail()
      tail(): branch c, head(), done()
      done(): return
      }
      """);
    var loops = LoopInfo.Compute(function);
    Assert.Multiple(() => {
      Assert.That(loops.Loops.Select(loop => function.NameOf(loop.Header)), Is.EqualTo(new[] { "head" }));
      Assert.That(Names(function, loops.IrreducibleRegions.Single()), Is.EquivalentTo(new[] { "a", "b" }));
      Assert.That(loops.DepthOf(Block(function, "a")), Is.EqualTo(1));
    });
  }

  /// <summary>Row 4: a function of one block dominates and post-dominates only itself.</summary>
  [Test]
  public void OneBlock_DominatesOnlyItself() {
    var function = DirText.Parse("fn one() -> i32 {\nentry: return 1\n}");
    var (dominators, post, loops) = (DominatorTree.Compute(function), PostDominatorTree.Compute(function), LoopInfo.Compute(function));
    Assert.Multiple(() => {
      Assert.That(dominators.Dominates(function.Entry, function.Entry), Is.True);
      Assert.That(dominators.StrictlyDominates(function.Entry, function.Entry), Is.False);
      Assert.That(dominators.ImmediateDominatorOf(function.Entry), Is.Null);
      Assert.That(dominators.ChildrenOf(function.Entry), Is.Empty);
      Assert.That(dominators.FrontierOf(function.Entry), Is.Empty);
      Assert.That(dominators.ReversePostorder, Is.EqualTo(new[] { function.Entry }));
      Assert.That(post.PostDominates(function.Entry, function.Entry), Is.True);
      Assert.That(post.ImmediatePostDominatorOf(function.Entry), Is.Null);
      Assert.That(post.Exits, Is.EqualTo(new[] { function.Entry }));
      Assert.That(loops.Loops, Is.Empty);
    });
  }

  /// <summary>Row 5: an unreachable block has no dominator, dominates nothing, is in no loop and has nothing live.</summary>
  [Test]
  public void AnUnreachableBlock_HasNoDominatorAndIsInNoLoop() {
    var function = DirText.Parse(Unreachable);
    var orphan = Block(function, "orphan");
    var (dominators, post, loops, liveness) = (DominatorTree.Compute(function), PostDominatorTree.Compute(function), LoopInfo.Compute(function), Liveness.Compute(function));
    Assert.Multiple(() => {
      Assert.That(dominators.IsReachable(orphan), Is.False);
      Assert.That(dominators.ImmediateDominatorOf(orphan), Is.Null);
      Assert.That(dominators.Dominates(orphan, orphan) || dominators.Dominates(function.Entry, orphan) || dominators.Dominates(orphan, function.Entry), Is.False);
      Assert.That(dominators.ChildrenOf(function.Entry).Select(block => function.NameOf(block)), Is.EqualTo(new[] { "exit" }));
      Assert.That(loops.Loops, Is.Empty);
      Assert.That((loops.LoopOf(orphan), loops.IsIrreducible(orphan)), Is.EqualTo(((LoopInfo.Loop?)null, false)));
      Assert.That((post.IsReachable(orphan), post.CanReachExit(orphan), post.ImmediatePostDominatorOf(orphan), post.PostDominates(orphan, orphan)), Is.EqualTo((false, false, (DirBlock?)null, false)));
      Assert.That((liveness.LiveIn(orphan), liveness.LiveOut(orphan)), Is.EqualTo((Array.Empty<DirValue>(), Array.Empty<DirValue>())));
    });
  }

  /// <summary>Row 6: the immediate dominators and post-dominance of 500 random graphs agree with brute force.</summary>
  [Test]
  public void RandomGraphs_AgreeWithBruteForce() {
    var random = new Random(2162);
    var (graphs, blocks) = (0, 0);
    for (var graph = 0; graph < 500; ++graph) {
      var function = DirAnalysisOracle.Random(random, 1 + random.Next(8));
      var successors = DirAnalysisOracle.Successors(function);
      var expected = DirAnalysisOracle.ImmediateDominators(successors);
      var (dominators, post) = (DominatorTree.Compute(function), PostDominatorTree.Compute(function));
      foreach (var block in function.Blocks) {
        Assert.That(dominators.ImmediateDominatorOf(block)?.Index ?? -1, Is.EqualTo(expected[block.Index]), $"graph {graph}, {DirText.Print(function)}, idom of {block}");
        foreach (var other in function.Blocks) {
          Assert.That(dominators.Dominates(other, block), Is.EqualTo(DirAnalysisOracle.Dominates(successors, other.Index, block.Index)), $"graph {graph}: {other} dominates {block}\n{DirText.Print(function)}");
          Assert.That(post.PostDominates(other, block), Is.EqualTo(DirAnalysisOracle.PostDominates(successors, other.Index, block.Index)), $"graph {graph}: {other} post-dominates {block}\n{DirText.Print(function)}");
        }
      }

      ++graphs;
      blocks += function.Blocks.Count;
    }

    TestContext.Out.WriteLine($"{graphs} graphs of {blocks} blocks agree with brute force");
  }

  /// <summary>Row 7: the parameters of the loop header are live into it, and the function parameter n through it.</summary>
  [Test]
  public void AcrossTheLoopOfSum_SAndIAreLiveIntoTheHeader() {
    var function = Sum;
    var liveness = Liveness.Compute(function);
    var (loop, body, exit) = (Block(function, "loop"), Block(function, "body"), Block(function, "exit"));
    var (i, s) = (function.ParametersOf(loop)[0], function.ParametersOf(loop)[1]);
    Assert.Multiple(() => {
      Assert.That(Names(function, liveness.LiveIn(loop)), Is.EquivalentTo(new[] { "n", "i", "s" }));
      Assert.That(Names(function, liveness.LiveOut(loop)), Is.EquivalentTo(new[] { "n", "i", "s" }));
      Assert.That(Names(function, liveness.LiveIn(body)), Is.EquivalentTo(new[] { "n", "i", "s" }));
      Assert.That(Names(function, liveness.LiveOut(body)), Is.EquivalentTo(new[] { "n" }));
      Assert.That(Names(function, liveness.LiveOut(function.Entry)), Is.EquivalentTo(new[] { "n" }));
      Assert.That(Names(function, liveness.LiveIn(exit)), Is.EquivalentTo(new[] { "r" }));
      Assert.That(liveness.LiveOut(exit), Is.Empty);
      Assert.That(liveness.IsLiveIn(loop, i) && liveness.IsLiveIn(loop, s) && !liveness.IsLiveOut(function.Entry, i), Is.True);
      Assert.That(liveness.IsLiveIn(loop, new DirValue(9999)), Is.False);
    });
  }

  /// <summary>A value defined before a branch and read on one side only is live into that side alone.</summary>
  [Test]
  public void AValueReadOnOneSide_IsLiveOnlyThere() {
    var function = DirText.Parse(Diamond);
    var liveness = Liveness.Compute(function);
    Assert.Multiple(() => {
      Assert.That(Names(function, liveness.LiveIn(Block(function, "left"))), Is.EquivalentTo(new[] { "a" }));
      Assert.That(Names(function, liveness.LiveIn(Block(function, "right"))), Is.EquivalentTo(new[] { "a" }));
      Assert.That(Names(function, liveness.LiveIn(function.Entry)), Is.EquivalentTo(new[] { "c", "a" }));
      Assert.That(Names(function, liveness.LiveOut(Block(function, "left"))), Is.Empty);
      Assert.That(Names(function, liveness.LiveIn(Block(function, "join"))), Is.EquivalentTo(new[] { "v" }));
    });
  }

  /// <summary>Dominance and post-dominance frontiers of a diamond and a loop.</summary>
  [Test]
  public void Frontiers_EndWhereDominanceEnds() {
    var diamond = DirText.Parse(Diamond);
    var sum = Sum;
    var (dominators, post) = (DominatorTree.Compute(diamond), PostDominatorTree.Compute(diamond));
    var (loopDominators, loopPost) = (DominatorTree.Compute(sum), PostDominatorTree.Compute(sum));
    Assert.Multiple(() => {
      Assert.That(Names(diamond, dominators.FrontierOf(Block(diamond, "left"))), Is.EqualTo(new[] { "join" }));
      Assert.That(dominators.FrontierOf(diamond.Entry), Is.Empty);
      Assert.That(Names(diamond, post.FrontierOf(Block(diamond, "left"))), Is.EqualTo(new[] { "entry" }));
      Assert.That(post.ImmediatePostDominatorOf(diamond.Entry), Is.EqualTo((DirBlock?)Block(diamond, "join")));
      Assert.That(Names(sum, loopDominators.FrontierOf(Block(sum, "body"))), Is.EqualTo(new[] { "loop" }));
      Assert.That(Names(sum, loopDominators.FrontierOf(Block(sum, "loop"))), Is.EqualTo(new[] { "loop" }));
      Assert.That(Names(sum, loopPost.FrontierOf(Block(sum, "body"))), Is.EqualTo(new[] { "loop" }));
      Assert.That(loopPost.PostDominates(Block(sum, "exit"), sum.Entry), Is.True);
    });
  }

  /// <summary>A loop back to the entry puts the entry in its own dominance frontier.</summary>
  [Test]
  public void ALoopBackToTheEntry_PutsTheEntryInItsFrontier() {
    var function = DirText.Parse("""
      fn spin(c: bool) {
      entry: branch c, again(), done()
      again(): jump entry(c)
      done(): return
      }
      """);
    var dominators = DominatorTree.Compute(function);
    Assert.Multiple(() => {
      Assert.That(Names(function, dominators.FrontierOf(function.Entry)), Is.EqualTo(new[] { "entry" }));
      Assert.That(Names(function, dominators.FrontierOf(Block(function, "again"))), Is.EqualTo(new[] { "entry" }));
      Assert.That(LoopInfo.Compute(function).Loops.Single().Header, Is.EqualTo(function.Entry));
    });
  }

  /// <summary>A block that reaches no exit is a root of its own: it post-dominates nothing above it, and the branch into it has no immediate post-dominator.</summary>
  [Test]
  public void AnEndlessRegion_IsNotTheFutureOfABranch() {
    var function = DirText.Parse("""
      fn f(c: bool) {
      entry: branch c, spin(), done()
      spin(): jump spin()
      done(): return
      }
      """);
    var post = PostDominatorTree.Compute(function);
    Assert.Multiple(() => {
      Assert.That(post.CanReachExit(Block(function, "spin")), Is.False);
      Assert.That(post.ImmediatePostDominatorOf(function.Entry), Is.Null);
      Assert.That(post.PostDominates(Block(function, "done"), function.Entry), Is.False);
      Assert.That(Names(function, post.Exits), Is.EqualTo(new[] { "done" }));
    });
  }

  /// <summary>An indirect jump with unknown targets leaves the graph: it is an exit and dominates nothing past it.</summary>
  [Test]
  public void AnUnresolvedIndirectJump_IsAnExit() {
    var function = new DirFunction("f", IrType.Void);
    var target = function.AddParameter(function.Entry, IrType.I64, "t");
    var after = function.AddBlock("after");
    function.SetTerminator(function.Entry, new DirIndirectJump(target, null));
    function.SetTerminator(after, new DirReturn(null));
    var (dominators, post, liveness) = (DominatorTree.Compute(function), PostDominatorTree.Compute(function), Liveness.Compute(function));
    Assert.Multiple(() => {
      Assert.That(dominators.IsReachable(after), Is.False);
      Assert.That(post.Exits, Is.EqualTo(new[] { function.Entry }));
      Assert.That(liveness.LiveIn(function.Entry), Is.EqualTo(new[] { target }));
    });
  }

  /// <summary>A block still without a terminator has no successors, and a predecessor the entry does not reach does not enter a loop.</summary>
  [Test]
  public void ABlockUnderConstructionAndADeadPredecessor_AreLeftOut() {
    var function = Sum;
    var dead = function.AddBlock("dead");
    function.SetTerminator(dead, new DirJump(new DirEdge(Block(function, "loop"), [function.Parameters[0], function.Parameters[0]])));
    var open = function.AddBlock("open");
    var (loops, liveness, post) = (LoopInfo.Compute(function), Liveness.Compute(function), PostDominatorTree.Compute(function));
    Assert.Multiple(() => {
      Assert.That(Names(function, loops.Loops.Single().EnteringBlocks), Is.EqualTo(new[] { "entry" }));
      Assert.That((liveness.LiveIn(open), liveness.IsLiveOut(function.Entry, new DirValue(-1))), Is.EqualTo((Array.Empty<DirValue>(), false)));
      Assert.That(post.IsReachable(open) || post.IsReachable(dead), Is.False);
      Assert.That(DominatorTree.Compute(function).ChildrenOf(open), Is.Empty);
    });
  }

  /// <summary>A block number outside the function is refused.</summary>
  [Test]
  public void ABlockOfAnotherFunction_IsRefused() {
    var function = Sum;
    var foreign = new DirBlock(function.Blocks.Count);
    Assert.Multiple(() => {
      Assert.That(() => DominatorTree.Compute(function).ImmediateDominatorOf(foreign), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => DominatorTree.Compute(function).Dominates(new DirBlock(-1), function.Entry), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => PostDominatorTree.Compute(function).FrontierOf(foreign), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => PostDominatorTree.Compute(function).CanReachExit(new DirBlock(-1)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => LoopInfo.Compute(function).LoopOf(foreign), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => LoopInfo.Compute(function).IsIrreducible(new DirBlock(-1)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => Liveness.Compute(function).LiveIn(foreign), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => Liveness.Compute(function).IsLiveOut(new DirBlock(-1), new DirValue(0)), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => DominatorTree.Compute(null!), Throws.ArgumentNullException);
      Assert.That(() => PostDominatorTree.Compute(null!), Throws.ArgumentNullException);
      Assert.That(() => LoopInfo.Compute((DominatorTree)null!), Throws.ArgumentNullException);
      Assert.That(() => Liveness.Compute(null!), Throws.ArgumentNullException);
      Assert.That(() => DirAnalyses.Manager(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>The manager computes each analysis once, the loops after the dominators, and keeps the shape analyses across a pass that preserves the graph.</summary>
  [Test]
  public void TheManager_CachesAndInvalidatesTheAnalyses() {
    var function = Sum;
    var manager = DirAnalyses.Manager(function);
    var loops = manager.Get(DirAnalyses.Loops);
    Assert.Multiple(() => {
      Assert.That(manager.IsCached(DirAnalyses.Dominators), Is.True, "the loops computed the dominators first");
      Assert.That(manager.Get(DirAnalyses.Loops), Is.SameAs(loops));
      Assert.That(manager.Computations, Is.EqualTo(2));
    });

    var liveness = manager.Get(DirAnalyses.Liveness);
    manager.Get(DirAnalyses.PostDominators);
    manager.Edit(function);
    var dropped = manager.Invalidate(PreservedAnalyses.None.PreserveCfg());
    Assert.Multiple(() => {
      Assert.That(dropped, Is.EqualTo(new[] { DirAnalyses.Liveness }));
      Assert.That(manager.Get(DirAnalyses.Loops), Is.SameAs(loops));
      Assert.That(manager.Get(DirAnalyses.Liveness), Is.Not.SameAs(liveness));
      Assert.That(manager.Subject, Is.SameAs(function));
    });

    Assert.That(manager.Invalidate(PreservedAnalyses.None.Preserve(DirAnalyses.Liveness)), Is.EqualTo(new AnalysisKey[] { DirAnalyses.Loops, DirAnalyses.Dominators, DirAnalyses.PostDominators }.OrderBy(key => key.Name, StringComparer.Ordinal)));
  }

  /// <summary>Reading a result after an edit and before its invalidation is a stale read.</summary>
  [Test]
  public void AReadBetweenAnEditAndItsInvalidation_IsStale() {
    var function = Sum;
    var manager = new SubjectAnalysisManager<DirFunction>(function, function.Name) { CheckStaleReads = true };
    manager.Get(DirAnalyses.Dominators);
    manager.Edit(function);
    Assert.Multiple(() => {
      Assert.That(manager.CheckStaleReads, Is.True);
      Assert.That(() => manager.Get(DirAnalyses.Dominators), Throws.InstanceOf<FactException>().With.Message.Contains("PLY0304"));
    });
  }

  /// <summary>A key of the tree's functions is no analysis of a DIR function, and a key of DIR none of the tree's.</summary>
  [Test]
  public void KeysOfAnotherSubject_AreRefused() {
    var function = Sum;
    var manager = new SubjectAnalysisManager<DirFunction>(function, function.Name);
    var tree = new AnalysisKey<int>("tree", static (_, _) => 0);
    var irFunction = new IrFunction("f", true, IrType.Void, [], [], new IrBlock([]));
    Assert.Multiple(() => {
      Assert.That(() => manager.Register(tree), Throws.ArgumentException.With.Message.Contains("is not an analysis of a DirFunction"));
      Assert.That(() => new AnalysisManager(irFunction).Register(DirAnalyses.Dominators), Throws.ArgumentException);
      Assert.That(() => new ModuleAnalysisManager(new IrModule("m", [irFunction])).Register(DirAnalyses.Dominators), Throws.ArgumentException);
      Assert.That(() => new SubjectAnalysisManager<DirFunction>(null!, "f"), Throws.ArgumentNullException);
      Assert.That(() => new SubjectAnalysisManager<DirFunction>(function, null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Edit(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Register(null!), Throws.ArgumentNullException);
      Assert.That(() => manager.Get<int>(null!), Throws.ArgumentNullException);
      Assert.That(() => new SubjectAnalysisKey<DirFunction, int>("k", null!), Throws.ArgumentNullException);
    });
  }

}
