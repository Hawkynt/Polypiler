using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.DataFlow;

/// <summary>Structuring DIR into the tree (#2209): shapes, the dispatch loop, parallel copies and agreement with the DIR interpreter.</summary>
[TestFixture]
public sealed class DirToTreeTests {

  /// <summary>Every statement of a function, nested ones included.</summary>
  internal static IEnumerable<IrStmt> Statements(IrStmt statement) {
    yield return statement;
    foreach (var inner in (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(Statements))
      yield return inner;
  }

  private static object? Tree(IrFunction function, params object[] arguments) {
    var module = new IrModule("m", [function]);
    Assert.That(IrVerifier.Verify(module), Is.Empty, "the structured function verifies");
    return IrInterpreter.Call(module, function.Name, arguments);
  }

  private static string TreeOutcome(IrFunction function, object[] arguments) {
    try {
      return PrototypeFixture.Show(IrInterpreter.Call(new IrModule("m", [function]), function.Name, arguments));
    } catch (IrTrapException exception) {
      return PrototypeFixture.Trap(exception.Trap);
    }
  }

  private static string DirOutcome(DirFunction function, object[] arguments) {
    try {
      return PrototypeFixture.Show(DirInterpreter.Run(new DirModule("m", [function]), function.Name, arguments));
    } catch (IrTrapException exception) {
      return PrototypeFixture.Trap(exception.Trap);
    }
  }

  private static string Fixture(string name)
    => File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", "irreducible", name + ".dir"));

  /// <summary>Row 1: the reducible loop becomes a while loop, with no dispatch.</summary>
  [Test]
  public void AReducibleLoop_BecomesAWhileLoop() {
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(DirText.Parse(DirTextTests.Sum), diagnostics);
    var statements = Statements(tree.Body).ToList();
    Assert.Multiple(() => {
      Assert.That(statements.OfType<IrWhile>().Count(), Is.EqualTo(1));
      Assert.That(statements.OfType<IrSwitch>(), Is.Empty);
      Assert.That(diagnostics, Is.Empty);
      Assert.That(Tree(tree, 10), Is.EqualTo(45));
      Assert.That(Tree(tree, 0), Is.EqualTo(0));
    });
  }

  /// <summary>Row 2: a diamond becomes an if with an else.</summary>
  [Test]
  public void ADiamond_BecomesAnIf() {
    const string Text = "fn f(a: i32, b: i32) -> i32 {\nentry:\n  c = gt.i32 a, b\n  branch c, l(), r()\nl(): jump j(a)\nr(): jump j(b)\nj(m: i32): return m\n}";
    var tree = DirToTree.Structure(DirText.Parse(Text));
    Assert.Multiple(() => {
      Assert.That(Statements(tree.Body).OfType<IrIf>().Single().Else, Is.Not.Null);
      Assert.That(Statements(tree.Body).OfType<IrWhile>(), Is.Empty);
      Assert.That(Tree(tree, 3, 9), Is.EqualTo(9));
      Assert.That(Tree(tree, 9, 3), Is.EqualTo(9));
    });
  }

  /// <summary>Row 3: an irreducible loop becomes a dispatch loop with PLY4103, and agrees with the DIR interpreter.</summary>
  [TestCase("two-entry")]
  [TestCase("three-entry")]
  public void AnIrreducibleLoop_BecomesADispatchLoop(string fixture) {
    var function = DirText.Parse(Fixture(fixture));
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    var loop = Statements(tree.Body).OfType<IrWhile>().Single();
    Assert.Multiple(() => {
      Assert.That(loop.Condition, Is.EqualTo(new IrConst(IrType.Bool, 1)));
      Assert.That(loop.Body.Statements.Single(), Is.TypeOf<IrSwitch>().And.Property(nameof(IrSwitch.Value)).TypeOf<IrLocalRef>());
      Assert.That(diagnostics.Single().Code, Is.EqualTo("PLY4103"));
      Assert.That(diagnostics.Single().Severity, Is.EqualTo(DiagnosticSeverity.Info));
      Assert.That(diagnostics.Single().Message, Is.EqualTo("'f': structured through a dispatch loop (an irreducible loop)"));
      Assert.That(IrVerifier.Verify(new IrModule("m", [tree])), Is.Empty);
      foreach (var n in new[] { 0, 1, 2, 3, -1, 5, 19, 25, int.MinValue })
        Assert.That(TreeOutcome(tree, [n]), Is.EqualTo(DirOutcome(function, [n])), $"n = {n}");
    });
  }

  /// <summary>Row 4: a 5 000-block function over the size budget is dispatched whole, with PLY4103 naming the budget.</summary>
  [Test]
  public void AFunctionOverTheSizeBudget_IsDispatchedWhole() {
    var function = DirText.Parse(Exits(60, 4936));
    Assert.That(function.Blocks.Count(), Is.EqualTo(5000));
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    Assert.Multiple(() => {
      Assert.That(diagnostics.Single().Message, Does.Match("^'exits': structured through a dispatch loop \\(\\d+ units over the size budget of \\d+\\)$"));
      Assert.That(Statements(tree.Body).OfType<IrWhile>().Single().Body.Statements.Single(), Is.TypeOf<IrSwitch>());
      foreach (var n in new[] { 0, 1, 2, 2500, 4935, 4936, -100 })
        Assert.That(TreeOutcome(tree, [n]), Is.EqualTo(DirOutcome(function, [n])), $"n = {n}");
    });
  }

  /// <summary>Under the budget, the same shape keeps its structure.</summary>
  [Test]
  public void AFunctionUnderTheSizeBudget_KeepsItsStructure() {
    var function = DirText.Parse(Exits(10, 20));
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(Statements(tree.Body).OfType<IrWhile>().Count(), Is.EqualTo(10));
      foreach (var n in new[] { 0, 7, 19, 20, -100 })
        Assert.That(TreeOutcome(tree, [n]), Is.EqualTo(DirOutcome(function, [n])), $"n = {n}");
    });
  }

  /// <summary>
  /// Loops nested <paramref name="depth"/> deep around a switch whose <paramref name="cases"/> cases each leave
  /// all of them for a block after the outermost: every exit is taken again past every loop, so the structured
  /// form grows with cases times depth while the instructions grow with their sum. A loop header goes round
  /// only for n = -2 - its depth, which no test runs.
  /// </summary>
  internal static string Exits(int depth, int cases) {
    var text = new StringBuilder("fn exits(n: i32) -> i32 {\nentry:\n  z = lt.i32 n, -50\n  branch z, out(0), h0()\n");
    for (var index = 0; index < depth; ++index)
      text.Append($"h{index}():\n  g{index} = eq.i32 n, {-2 - index}\n  branch g{index}, h{index}(), ").Append(index + 1 < depth ? $"h{index + 1}()\n" : "sw()\n");
    text.Append("sw(): switch n");
    for (var index = 0; index < cases; ++index)
      text.Append($", {index}: c{index}()");
    text.Append(", default: other()\n");
    for (var index = 0; index < cases; ++index)
      text.Append($"c{index}(): jump out({index * 7 + 1})\n");
    return text.Append("other(): return -1\nout(r: i32): return r\n}").ToString();
  }

  /// <summary>A function whose constructs nest deeper than the limit is dispatched whole, with PLY4103 naming the limit.</summary>
  [Test]
  public void AFunctionNestedTooDeeply_IsDispatchedWhole() {
    var function = DirText.Parse(Ladder(5000));
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    Assert.Multiple(() => {
      Assert.That(diagnostics.Single().Message, Is.EqualTo("'ladder': structured through a dispatch loop (constructs nested deeper than 256)"));
      foreach (var n in new[] { 0, 1, 2, 2500, 4999, 5000, -1 })
        Assert.That(TreeOutcome(tree, [n]), Is.EqualTo(DirOutcome(function, [n])), $"n = {n}");
    });
  }

  /// <summary>A long run of merge blocks one after another is taken in turn, not nested, and keeps its structure.</summary>
  [Test]
  public void ARunOfMergeBlocks_KeepsItsStructure() {
    var text = new StringBuilder("fn run(n: i32) -> i32 {\nentry: jump j0(0)\n");
    for (var index = 0; index < 2000; ++index) {
      var next = index + 1 < 2000 ? $"j{index + 1}" : "end";
      text.Append($"j{index}(s{index}: i32):\n  c{index} = gt.i32 n, {index}\n  t{index} = add.i32 s{index}, 1\n  branch c{index}, {next}(t{index}), {next}(s{index})\n");
    }

    var function = DirText.Parse(text.Append("end(r: i32): return r\n}").ToString());
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(Tree(tree, 700), Is.EqualTo(700));
      Assert.That(Tree(tree, 5000), Is.EqualTo(2000));
    });
  }

  /// <summary>
  /// A ladder of blocks, each leaving for its own merge block or going on to the next, every merge block
  /// joining the one before: each block nests inside the one before.
  /// </summary>
  internal static string Ladder(int rungs) {
    var text = new StringBuilder("fn ladder(n: i32) -> i32 {\nentry: jump r0()\n");
    for (var index = 0; index < rungs; ++index) {
      text.Append($"r{index}():\n  c{index} = eq.i32 n, {index}\n  branch c{index}, m{index}({index}), ");
      text.Append(index + 1 < rungs ? $"r{index + 1}()\n" : $"m{index}(-1)\n");
    }

    for (var index = 0; index < rungs; ++index)
      text.Append($"m{index}(v{index}: i32): ").Append(index == 0 ? "return v0\n" : $"jump m{index - 1}(v{index})\n");

    return text.Append('}').ToString();
  }

  /// <summary>Row 5: a single block that returns is no loop.</summary>
  [Test]
  public void ASingleBlock_IsNoLoop() {
    var tree = DirToTree.Structure(DirText.Parse("fn f(a: i32) -> i32 {\nentry: return a\n}"));
    Assert.Multiple(() => {
      Assert.That(Statements(tree.Body).Where(statement => statement is IrWhile or IrDoWhile or IrSwitch or IrIf), Is.Empty);
      Assert.That(Tree(tree, 4), Is.EqualTo(4));
    });
  }

  /// <summary>Row 6 and scenario 3: swapped block arguments are copied in parallel.</summary>
  [TestCase(0, 12)]
  [TestCase(1, 21)]
  [TestCase(3, 21)]
  [TestCase(4, 12)]
  public void SwappedArguments_AreCopiedInParallel(int iterations, int expected) {
    const string Text = "fn swap(a0: i32, b0: i32, n: i32) -> i32 {\nentry: jump header(a0, b0, 0)\nheader(a: i32, b: i32, i: i32):\n  c = lt.i32 i, n\n  branch c, body(), done()\nbody():\n  i1 = add.i32 i, 1\n  jump header(b, a, i1)\ndone():\n  t = mul.i32 a, 10\n  r = add.i32 t, b\n  return r\n}";
    Assert.That(Tree(DirToTree.Structure(DirText.Parse(Text)), 1, 2, iterations), Is.EqualTo(expected));
  }

  /// <summary>A rotation of three parameters through one temporary, and a copy that reads a parameter set by another.</summary>
  [TestCase(0, 123)]
  [TestCase(1, 231)]
  [TestCase(2, 312)]
  [TestCase(3, 123)]
  public void ARotation_IsCopiedInParallel(int iterations, int expected) {
    const string Text = "fn rot(n: i32) -> i32 {\nentry: jump h(1, 2, 3, 0)\nh(a: i32, b: i32, c: i32, i: i32):\n  d = lt.i32 i, n\n  branch d, body(), done()\nbody():\n  i1 = add.i32 i, 1\n  jump h(b, c, a, i1)\ndone():\n  x = mul.i32 a, 100\n  y = mul.i32 b, 10\n  s = add.i32 x, y\n  r = add.i32 s, c\n  return r\n}";
    Assert.That(Tree(DirToTree.Structure(DirText.Parse(Text)), iterations), Is.EqualTo(expected));
  }

  /// <summary>Row 7: a switch with no case, with one and with 256.</summary>
  [TestCase(0, typeof(IrSwitch))]
  [TestCase(1, typeof(IrIf))]
  [TestCase(256, typeof(IrSwitch))]
  public void ASwitch_IsASwitchOrForOneCaseAnIf(int cases, Type shape) {
    var text = new StringBuilder("fn f(v: i32) -> i32 {\nentry: switch v");
    for (var index = 0; index < cases; ++index)
      text.Append($", {index * 3}: c{index}()");
    text.Append(", default: d()\n");
    for (var index = 0; index < cases; ++index)
      text.Append($"c{index}(): return {index + 100}\n");
    text.Append("d(): return -1\n}");
    var function = DirText.Parse(text.ToString());
    var tree = DirToTree.Structure(function);
    Assert.Multiple(() => {
      Assert.That(Statements(tree.Body).First(statement => statement is IrSwitch or IrIf), Is.TypeOf(shape));
      foreach (var v in new[] { 0, 1, 3, 30, 765, 766, -3 })
        Assert.That(TreeOutcome(tree, [v]), Is.EqualTo(DirOutcome(function, [v])), $"v = {v}");
    });
  }

  /// <summary>Exits past loops and switches: a break out of a nested loop and a switch inside a loop reach the right place.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(5)]
  [TestCase(17)]
  public void ExitsPastInnerConstructs_ReachTheirTarget(int n) {
    const string Text = """
      fn f(n: i32) -> i32 {
      entry: jump outer(0, 0)
      outer(i: i32, s: i32):
        c = lt.i32 i, n
        branch c, inner(0, s), done(s)
      inner(j: i32, t: i32):
        k = rem.i32 j, 3
        switch k, 0: zero(), 1: one(), default: next(t)
      zero():
        big = gt.i32 t, 40
        branch big, done(t), next(t)
      one():
        t1 = add.i32 t, j
        e = ge.i32 j, i
        branch e, step(t1), next(t1)
      next(u: i32):
        j1 = add.i32 j, 1
        f = lt.i32 j1, 5
        branch f, inner(j1, u), step(u)
      step(w: i32):
        i1 = add.i32 i, 1
        jump outer(i1, w)
      done(r: i32): return r
      }
      """;
    var function = DirText.Parse(Text);
    var diagnostics = new List<Diagnostic>();
    var tree = DirToTree.Structure(function, diagnostics);
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(TreeOutcome(tree, [n]), Is.EqualTo(DirOutcome(function, [n])));
      Assert.That(IrVerifier.Verify(new IrModule("m", [tree])), Is.Empty);
    });
  }

  /// <summary>Traps, void returns, stores, calls and host operations come back as the tree's statements.</summary>
  [Test]
  public void EveryKindOfInstructionAndTerminator_ComesBack() {
    const string Text = "fn f(a: i32[], i: i32) {\nentry:\n  n = array_length.i32 a\n  ok = lt.i32 i, n\n  branch ok, store(), bad()\nstore():\n  x = load_element.i32 a, i\n  y = neg.i32 x\n  z = convert_wrap.i64 y\n  w = convert_wrap.i32 z\n  store_element a, i, w\n  return\nbad(): trap\n}";
    var function = DirText.Parse(Text);
    var tree = DirToTree.Structure(function);
    var array = new[] { 1, 2, 3 };
    Tree(tree, array, 1);
    Assert.Multiple(() => {
      Assert.That(array, Is.EqualTo(new[] { 1, -2, 3 }));
      Assert.That(() => Tree(tree, array, 5), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.InvalidOperation));
    });
  }

  /// <summary>The dispatch form writes through the host and traps as the DIR does, and its label local takes a name of its own.</summary>
  [TestCase(0, "x", 0)]
  [TestCase(3, "xxx", 0)]
  [TestCase(500, "", null)]
  public void TheDispatchForm_WritesAndTrapsAsTheDir(int start, string written, int? returned) {
    const string Text = "fn f(label: i32, s: str) -> i32 {\nentry:\n  c = lt.i32 label, 1\n  branch c, a(label), b(label)\na(x: i32):\n  host_writeoutput s\n  d = le.i32 x, 0\n  branch d, done(x), b(x)\nb(y: i32):\n  y1 = sub.i32 y, 1\n  big = gt.i32 y, 100\n  branch big, bad(), a(y1)\nbad(): trap\ndone(r: i32): return r\n}";
    var tree = DirToTree.Structure(DirText.Parse(Text), []);
    var host = new FixedHost([], new Dictionary<string, string>());
    object? Run() => IrInterpreter.InstantiateHosted(new IrModule("m", [tree]), host).Call("f", [start, "x"]);
    Assert.Multiple(() => {
      Assert.That(tree.Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "label", "s" }));
      Assert.That(tree.Locals.Select(local => local.Name), Does.Contain("label_1"));
      if (returned is { } value)
        Assert.That(Run(), Is.EqualTo(value));
      else
        Assert.That(Run, Throws.TypeOf<IrTrapException>());
      Assert.That(host.Output, Is.EqualTo(written));
    });
  }

  /// <summary>An indirect jump, and a block without a terminator, are refused.</summary>
  [Test]
  public void WhatHasNoStructure_IsRefused() {
    var open = new DirFunction("f", IrType.Void);
    open.SetTerminator(open.Entry, new DirJump(new DirEdge(open.AddBlock("open"), [])));
    Assert.Multiple(() => {
      Assert.That(() => DirToTree.Structure(DirText.Parse("fn f(t: u64) {\nentry: indirect_jump t -> [a()]\na(): return\n}")), Throws.ArgumentException.With.Message.Contains("indirect jump"));
      Assert.That(() => DirToTree.Structure(open), Throws.ArgumentException.With.Message.Contains("open of 'f' has no terminator"));
      Assert.That(() => DirToTree.Structure(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>
  /// The measurement: every function the prototype fixtures convert into DIR structures back without a
  /// dispatch loop, and every call of it has the tree's outcome.
  /// </summary>
  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void ThePrototypeFixtures_StructureWithoutDispatch(string fixture) {
    var module = PrototypeFixture.Imported(fixture);
    var dir = TreeToDir.Convert(module, []);
    var diagnostics = new List<Diagnostic>();
    var structured = new IrModule(module.Name, [.. module.Functions.Select(function => dir.Find(function.Name) is { } converted ? DirToTree.Structure(converted, diagnostics) : function)], module.Constants);
    var mismatches = PrototypeCases.For(fixture)
      .Select(call => (call, tree: PrototypeFixture.InterpretedOutcome(module, call), back: PrototypeFixture.InterpretedOutcome(structured, call)))
      .Where(outcome => outcome.tree != outcome.back)
      .Select(outcome => $"{outcome.call}: tree {outcome.tree}, structured {outcome.back}")
      .ToList();
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(mismatches, Is.Empty);
    });
  }

}
