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

  /// <summary>A loop left by a break and by its condition needs no exit local: the block after it follows the loop, and a break of the loop reaches it.</summary>
  [Test]
  public void ALoopLeftByABreak_NeedsNoExitLocal() {
    const string Text = "fn f(n: i32, stop: i32) -> i32 {\nentry: jump loop(0)\nloop(i: i32):\n  c = lt.i32 i, n\n  branch c, body(), done(i)\nbody():\n  e = eq.i32 i, stop\n  branch e, done(i), step()\nstep():\n  i1 = add.i32 i, 1\n  jump loop(i1)\ndone(r: i32): return r\n}";
    var function = DirText.Parse(Text);
    var tree = DirToTree.Structure(function);
    Assert.Multiple(() => {
      Assert.That(tree.Locals.Select(local => local.Name), Has.None.StartsWith("exit"));
      Assert.That(Statements(tree.Body).OfType<IrBreak>(), Is.Not.Empty);
      foreach (var (n, stop) in new[] { (5, 2), (5, 9), (0, 0) })
        Assert.That(TreeOutcome(tree, [n, stop]), Is.EqualTo(DirOutcome(function, [n, stop])), $"n = {n}, stop = {stop}");
    });
  }

  /// <summary>Values read once by the terminator after them are written there, a value nothing reads is a statement, and a parameter one edge reaches is its argument.</summary>
  [Test]
  public void WhatNeedsNoLocal_HasNone() {
    const string Text = "fn f(a: i32, b: i32) -> i32 {\nentry:\n  u = mul.i32 a, b\n  s = add.i32 a, b\n  c = gt.i32 s, 0\n  branch c, l(a), r()\nl(x: i32):\n  y = neg.i32 x\n  return y\nr(): return b\n}";
    var tree = DirToTree.Structure(DirText.Parse(Text));
    Assert.Multiple(() => {
      Assert.That(tree.Locals.Select(local => local.Name), Is.Empty);
      Assert.That(tree.Body.Statements.OfType<IrExprStmt>().Single().Expression, Is.TypeOf<IrBinary>().With.Property(nameof(IrBinary.Op)).EqualTo(IrBinaryOp.Multiply));
      Assert.That(Tree(tree, 2, 3), Is.EqualTo(-2));
      Assert.That(Tree(tree, -2, -3), Is.EqualTo(-3));
    });
  }

  /// <summary>
  /// The last value of a block, passed alone to the parameter of a join, is written into the copy to that
  /// parameter's local. Where the edge copies another value too, or a constant into a parameter the value
  /// reads, it keeps a local of its own, so that the copies are ordered as before.
  /// </summary>
  [Test]
  public void AValuePassedAloneToAJoin_IsWrittenIntoTheCopy() {
    const string Alone = "fn f(c: bool, a: i32) -> i32 {\nentry: branch c, l(), r()\nl():\n  m = mul.i32 a, a\n  jump join(m)\nr(): jump join(a)\njoin(v: i32):\n  w = add.i32 v, 1\n  return w\n}";
    const string Together = "fn f(c: bool, a: i32) -> i32 {\nentry: branch c, l(), r()\nl():\n  m = mul.i32 a, a\n  jump join(m, a)\nr(): jump join(a, 0)\njoin(v: i32, u: i32):\n  w = add.i32 v, u\n  return w\n}";
    // The back edge copies the constant 5 into k, which the sum reads: the sum keeps its local and is read before k changes.
    const string Overwritten = "fn f(n: i32) -> i32 {\nentry: jump loop(0, 1)\nloop(x: i32, k: i32):\n  c = lt.i32 x, n\n  branch c, body(), done()\nbody():\n  y = add.i32 x, k\n  jump loop(y, 5)\ndone(): return x\n}";
    var (alone, together, overwritten) = (DirText.Parse(Alone), DirText.Parse(Together), DirText.Parse(Overwritten));
    var (aloneTree, togetherTree, overwrittenTree) = (DirToTree.Structure(alone), DirToTree.Structure(together), DirToTree.Structure(overwritten));
    Assert.Multiple(() => {
      Assert.That(aloneTree.Locals.Select(local => local.Name), Is.EqualTo(new[] { "v" }));
      Assert.That(togetherTree.Locals.Select(local => local.Name), Does.Contain("m"));
      Assert.That(overwrittenTree.Locals.Select(local => local.Name), Does.Contain("y"));
      Assert.That(Tree(overwrittenTree, 7), Is.EqualTo(11));
      foreach (var arguments in new object[][] { [true, 7], [false, 7], [true, -3] }) {
        Assert.That(TreeOutcome(aloneTree, arguments), Is.EqualTo(DirOutcome(alone, arguments)));
        Assert.That(TreeOutcome(togetherTree, arguments), Is.EqualTo(DirOutcome(together, arguments)));
      }
    });
  }

  /// <summary>An instruction placed before another it is no operand of stays a local, so that the two run in their order.</summary>
  [Test]
  public void OperandsOutOfOrder_StayLocals() {
    const string Text = "fn f(a: i32, b: i32) -> i32 {\nentry:\n  q = div.i32 a, b\n  p = rem.i32 b, a\n  s = add.i32 p, q\n  return s\n}";
    var tree = DirToTree.Structure(DirText.Parse(Text));
    Assert.Multiple(() => {
      Assert.That(tree.Locals.Select(local => local.Name), Is.EqualTo(new[] { "p", "q" }));
      Assert.That(Tree(tree, 7, 2), Is.EqualTo(3 + 2));
    });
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


  /// <summary>A function of a snippet converted into DIR and structured back with the constants of its module.</summary>
  private static (IrFunction Function, IrModule Module) RoundTripped(IrModule module, string name) {
    var diagnostics = new List<Diagnostic>();
    var structured = DirToTree.Structure(TreeToDir.Convert(module, module.Functions.Single(function => function.Name == name), diagnostics)!, diagnostics, module.Constants);
    Assert.That(diagnostics, Is.Empty);
    return (structured, module with { Functions = [.. module.Functions.Select(function => function.Name == name ? structured : function)] });
  }

  /// <summary>A local whose address is taken comes back a local, its pin the address of it (#2210).</summary>
  [Test]
  public void TheMemoryOfAnAddressTakenLocal_IsALocalAgain() {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap("static unsafe int A(int y) { int x = 1; int* p = &x; *p = y; return x + 1; }"));
    var (tree, back) = RoundTripped(module, "A");
    var nodes = IrTree.Nodes(tree.Body).ToList();
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(back), Is.Empty);
      Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Does.Contain(IrIntrinsicOp.AddressOf).And.None.EqualTo(IrIntrinsicOp.Pin).And.None.EqualTo(IrIntrinsicOp.ArrayOf));
      Assert.That(IrInterpreter.Call(back, "A", [5]), Is.EqualTo(6));
    });
  }

  /// <summary>A region of one value only ever read at index 0 is that value: no array comes back.</summary>
  [Test]
  public void ARegionOfOneValueOnlyRead_IsTheValue() {
    var a = new IrLocal("a", IrType.I32);
    var region = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrLocalRef(a)]);
    var function = new IrFunction("f", true, IrType.I32, [a], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, new IrArrayLoad(region, new IrConst(IrType.I32, 0)), new IrConst(IrType.I32, 1)))]));
    var (tree, back) = RoundTripped(new IrModule("m", [function]), "f");
    Assert.Multiple(() => {
      Assert.That(IrTree.Nodes(tree.Body).OfType<IrIntrinsic>(), Is.Empty);
      Assert.That(tree.Locals, Is.Empty);
      Assert.That(IrInterpreter.Call(back, "f", [4]), Is.EqualTo(5));
    });
  }

  /// <summary>A table of a module constant, only read, is read as the constant again; without the constants it is made in the function.</summary>
  [Test]
  public void ATableOnlyRead_IsTheModuleConstantAgain() {
    var i = new IrLocal("i", IrType.I32);
    var table = new IrModuleConst("Primes", IrType.Array(IrType.I32), [2, 3, 5, 7]);
    var read = new IrBinary(IrBinaryOp.Add, new IrArrayLoad(new IrConstRef(table), new IrLocalRef(i)), new IrArrayLength(new IrConstRef(table)));
    var function = new IrFunction("f", true, IrType.I32, [i], [], new IrBlock([new IrReturn(read)]));
    var module = new IrModule("m", [function], [table]);
    var (tree, back) = RoundTripped(module, "f");
    var made = DirToTree.Structure(TreeToDir.Convert(module, function, [])!);
    Assert.Multiple(() => {
      Assert.That(IrTree.Nodes(tree.Body).OfType<IrConstRef>().Select(reference => reference.Constant).ToList(), Has.Count.EqualTo(2).And.All.SameAs(table));
      Assert.That(IrTree.Nodes(tree.Body).OfType<IrIntrinsic>(), Is.Empty);
      Assert.That(IrTree.Nodes(made.Body).OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Does.Contain(IrIntrinsicOp.ArrayOf));
      Assert.That(IrInterpreter.Call(back, "f", [2]), Is.EqualTo(9));
    });
  }

  /// <summary>Sections of a switch that end the block before a merge reach it by their end: no exit local, no break out of a section.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(7)]
  public void SectionsEndingBeforeAMerge_NeedNoExit(int n) {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(
      "static int F(int n) { int s = 0; for (int i = 0; i < n; i++) { switch (i % 3) { case 0: s += 1; break; case 1: s += 2; break; default: s += 5; break; } s *= 2; } return s; }"));
    var (tree, back) = RoundTripped(module, "F");
    var sections = Statements(tree.Body).OfType<IrSwitch>().SelectMany(choice => choice.Sections).ToList();
    Assert.Multiple(() => {
      Assert.That(sections, Is.Not.Empty);
      Assert.That(sections.SelectMany(section => Statements(section.Body)), Has.None.InstanceOf<IrBreak>());
      Assert.That(tree.Locals.Select(local => local.Name), Has.None.StartWith("exit"));
      Assert.That(IrInterpreter.Call(back, "F", [n]), Is.EqualTo(IrInterpreter.Call(module, "F", [n])));
    });
  }

}
