using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Jvm.Lowering;

internal abstract record JvmTerminator;

internal sealed record JvmJump(int Target) : JvmTerminator;

internal sealed record JvmBranch(IrExpr Condition, int TrueTarget, int FalseTarget) : JvmTerminator;

internal sealed record JvmSwitchTerm(IrExpr Key, IReadOnlyList<(long Key, int Target)> Cases, int DefaultTarget) : JvmTerminator;

internal sealed record JvmReturnTerm(IrExpr? Value) : JvmTerminator;

internal sealed record JvmThrowTerm(IrExpr Exception) : JvmTerminator;

internal sealed class JvmBasicBlock(int startPc) {

  public int StartPc { get; } = startPc;
  public List<IrStmt> Statements { get; } = [];
  public JvmTerminator? Terminator { get; set; }

  public IEnumerable<int> Successors() => this.Terminator switch {
    JvmJump j => [j.Target],
    JvmBranch b => [b.TrueTarget, b.FalseTarget],
    JvmSwitchTerm s => s.Cases.Select(c => c.Target).Append(s.DefaultTarget).Distinct(),
    _ => []
  };

}

internal sealed record JvmTryRegion(int StartPc, int EndPc, IReadOnlyList<(IrClassType CatchClass, int HandlerPc, IrLocal Stack0Local)> Handlers) {

  public bool Contains(int pc) => pc >= this.StartPc && pc < this.EndPc;

}

/// <summary>
/// Writes the blocks of a method as nested statements. Where they do not nest - a loop with several exits, a
/// jump into a <c>try</c> range - it writes a dispatcher: a loop over a switch with a section per block (#2992).
/// </summary>
internal sealed class JvmControlFlowStructurer {

  /// <summary>How deep statements nest before the method is written as a dispatcher.</summary>
  internal const int MaximumDepth = 100;

  /// <summary>How often a block is written, on average, before the method is written as a dispatcher.</summary>
  internal const int MaximumCopies = 16;

  private readonly Dictionary<int, JvmBasicBlock> _blocks;
  private readonly IReadOnlyList<JvmTryRegion> _tryRegions;
  private readonly List<IrLocal> _prologueLocals;
  private readonly List<IrLocal> _catchLocals;
  private readonly Dictionary<int, List<int>> _predecessors;
  private readonly Dictionary<int, HashSet<int>> _dominators;
  private readonly Dictionary<int, int> _immediatePostDom;

  // The blocks whose statement is being written around the current one: control that comes back to one of them does not nest.
  private readonly HashSet<int> _open = [];
  private readonly HashSet<int> _openLoops = [];
  // The ranges whose body is being written, the innermost last. A handler is not part of its range.
  private readonly List<JvmTryRegion> _protecting = [];
  private int _counter;
  private int _depth;
  private int _written;
  private bool _failed;

  public JvmControlFlowStructurer(
    Dictionary<int, JvmBasicBlock> blocks,
    IReadOnlyList<JvmTryRegion> tryRegions,
    List<IrLocal> prologueLocals,
    List<IrLocal> catchLocals) {
    this._blocks = blocks;
    // javac puts the first instruction of a finally handler, which only stores the exception, under the handler itself.
    this._tryRegions = [.. tryRegions.Where(region => blocks.Values.Any(block => region.Contains(block.StartPc) && MayThrow(block)))];
    this._prologueLocals = prologueLocals;
    this._catchLocals = catchLocals;
    if (this._tryRegions.Count > 0)
      this.SkipEmptyJumps();

    this._predecessors = this.ComputePredecessors();
    this._dominators = this.ComputeDominators();
    this._immediatePostDom = ComputeImmediatePostDominators(blocks);
  }

  public List<IrStmt> Structure(int entryPc) {
    var (prologue, catches) = (this._prologueLocals.Count, this._catchLocals.Count);
    var structured = this.StructureRegion(entryPc, stopPc: -1, breakTarget: -1, continueTarget: -1, inSwitch: false);
    if (!this._failed)
      return structured;

    this._prologueLocals.RemoveRange(prologue, this._prologueLocals.Count - prologue);
    this._catchLocals.RemoveRange(catches, this._catchLocals.Count - catches);
    this._protecting.Clear();
    this._counter = 0;
    return this.BuildDispatcher(entryPc, stopPc: -1);
  }

  /// <param name="entered">Whether the statement around the region starts at <paramref name="startPc"/> itself, a loop or a <c>try</c>.</param>
  private List<IrStmt> StructureRegion(int startPc, int stopPc, int breakTarget, int continueTarget, bool inSwitch, bool entered = false) {
    if (++this._depth > MaximumDepth)
      this._failed = true;

    var result = this.StructureBlocks(startPc, stopPc, breakTarget, continueTarget, inSwitch, entered);
    --this._depth;
    return result;
  }

  private List<IrStmt> StructureBlocks(int startPc, int stopPc, int breakTarget, int continueTarget, bool inSwitch, bool entered) {
    var result = new List<IrStmt>();
    var pc = startPc;
    var visited = new HashSet<int>();
    while (!this._failed && pc >= 0 && (entered || pc != stopPc)) {
      if (!entered) {
        if (pc == breakTarget && !inSwitch) {
          result.Add(new IrBreak());
          return result;
        }

        if (pc == continueTarget) {
          result.Add(new IrContinue());
          return result;
        }
      }

      if (!this._blocks.TryGetValue(pc, out var block))
        return result;

      if ((!entered && this._open.Contains(pc)) || ++this._written > MaximumCopies * this._blocks.Count || !this.IsProtectedHere(pc)) {
        this._failed = true;
        return result;
      }

      entered = false;
      var loop = this._openLoops.Contains(pc) ? null : this.FindNaturalLoop(pc, stopPc);
      var tryRegion = this.FindOutermostTryAt(pc);
      if (tryRegion is not null && (loop is null || loop.Value.Body.All(tryRegion.Contains))) {
        var afterTry = this.FindAfterTry(tryRegion, stopPc, inSwitch ? -1 : breakTarget, continueTarget);
        result.Add(this.BuildTry(tryRegion, afterTry, breakTarget, continueTarget, inSwitch));
        pc = afterTry;
        continue;
      }

      if (loop is not null && !visited.Contains(pc)) {
        visited.Add(pc);
        var (bodySet, exits) = loop.Value;
        if (exits.Count <= 1 && !this.ContainsSwitchExitingLoop(bodySet, exits)) {
          var exitPc = exits.Count == 1 ? exits[0] : -1;
          result.Add(this.BuildWhileLoop(pc, bodySet, exitPc, tryRegion is not null));
          pc = exitPc;
          continue;
        }

        result.AddRange(this.BuildDispatcher(pc, stopPc));
        return result;
      }

      if (!visited.Add(pc)) {
        result.AddRange(this.BuildDispatcher(pc, stopPc));
        return result;
      }

      result.AddRange(block.Statements);
      var opened = this._open.Add(pc);
      var next = -1;
      switch (block.Terminator) {
        case JvmReturnTerm ret:
          result.Add(new IrReturn(ret.Value));
          break;
        case JvmThrowTerm thr:
          result.Add(new IrThrow(thr.Exception));
          break;
        case JvmJump jmp:
          next = jmp.Target;
          break;
        case JvmBranch br: {
          var merge = next = this.ChooseMerge(pc, stopPc, continueTarget);
          if (br.TrueTarget == merge && br.FalseTarget != merge) {
            var thenStmts = this.StructureRegion(br.FalseTarget, merge, breakTarget, continueTarget, inSwitch);
            result.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, br.Condition), new IrBlock(thenStmts), null));
          } else if (br.FalseTarget == merge && br.TrueTarget != merge) {
            var thenStmts = this.StructureRegion(br.TrueTarget, merge, breakTarget, continueTarget, inSwitch);
            result.Add(new IrIf(br.Condition, new IrBlock(thenStmts), null));
          } else {
            var thenStmts = this.StructureRegion(br.TrueTarget, merge, breakTarget, continueTarget, inSwitch);
            var elseStmts = this.StructureRegion(br.FalseTarget, merge, breakTarget, continueTarget, inSwitch);
            result.Add(new IrIf(br.Condition, new IrBlock(thenStmts), elseStmts.Count > 0 ? new IrBlock(elseStmts) : null));
          }

          break;
        }
        case JvmSwitchTerm sw: {
          var merge = next = this.ChooseMerge(pc, stopPc, continueTarget);
          var byTarget = new Dictionary<int, List<long>>();
          var order = new List<int>();
          foreach (var (key, target) in sw.Cases) {
            if (!byTarget.TryGetValue(target, out var keys)) {
              keys = [];
              byTarget[target] = keys;
              order.Add(target);
            }

            keys.Add(key);
          }

          var sections = new List<IrSwitchSection>();
          var defaultEmitted = false;
          foreach (var target in order) {
            var isDefault = target == sw.DefaultTarget;
            if (isDefault)
              defaultEmitted = true;

            var body = this.StructureRegion(target, merge, breakTarget, continueTarget, inSwitch: true);
            sections.Add(new IrSwitchSection(byTarget[target], isDefault, new IrBlock(body)));
          }

          if (!defaultEmitted) {
            var defaultBody = this.StructureRegion(sw.DefaultTarget, merge, breakTarget, continueTarget, inSwitch: true);
            sections.Add(new IrSwitchSection([], true, new IrBlock(defaultBody)));
          }

          result.Add(new IrSwitch(sw.Key, sections));
          break;
        }
      }

      if (opened)
        this._open.Remove(pc);

      pc = next;
    }

    return result;
  }

  /// <summary>
  /// Leads every jump past the blocks that only jump on, and drops them. javac leaves the <c>goto</c> at the end of a <c>try</c> outside
  /// its range, which would keep the body and the handlers from meeting at one place.
  /// </summary>
  private void SkipEmptyJumps() {
    var entries = this._tryRegions.SelectMany(region => region.Handlers, (_, handler) => handler.HandlerPc).Append(0).ToHashSet();
    var skipped = this._blocks.Keys.Where(pc => !entries.Contains(pc) && this.EndOfJumps(pc) != pc).ToList();
    foreach (var block in this._blocks.Values)
      block.Terminator = block.Terminator switch {
        JvmJump jump => new JvmJump(this.EndOfJumps(jump.Target)),
        JvmBranch branch => branch with { TrueTarget = this.EndOfJumps(branch.TrueTarget), FalseTarget = this.EndOfJumps(branch.FalseTarget) },
        JvmSwitchTerm choice => choice with { Cases = [.. choice.Cases.Select(entry => (entry.Key, this.EndOfJumps(entry.Target)))], DefaultTarget = this.EndOfJumps(choice.DefaultTarget) },
        var other => other
      };

    foreach (var pc in skipped)
      this._blocks.Remove(pc);
  }

  private int EndOfJumps(int pc) {
    var seen = new HashSet<int>();
    while (seen.Add(pc) && this._blocks.TryGetValue(pc, out var block) && block is { Statements.Count: 0, Terminator: JvmJump jump } && this._tryRegions.All(region => region.StartPc != pc))
      pc = jump.Target;

    return pc;
  }

  /// <summary>Whether the ranges being written are all the ranges <paramref name="pc"/> is in, but for those that start there; a block that cannot throw needs none.</summary>
  private bool IsProtectedHere(int pc)
    => this.OnlyReturns(pc)
      || (this._protecting.All(region => region.Contains(pc))
        && this._tryRegions.All(region => region.StartPc == pc || !region.Contains(pc) || this._protecting.Contains(region)));

  /// <summary>Whether the block may be written in the body of the range: it is in it, or returns what is there already and so cannot throw.</summary>
  private bool MayStandIn(JvmTryRegion region, int pc) => region.Contains(pc) || this.OnlyReturns(pc);

  private bool OnlyReturns(int pc)
    => this._blocks.TryGetValue(pc, out var block) && block is { Statements.Count: 0, Terminator: JvmReturnTerm } && !MayThrow(block);

  private static bool MayThrow(JvmBasicBlock block)
    => block.Statements.Any(statement => statement is not IrAssign { Value: IrLocalRef or IrConst })
      || block.Terminator is not (JvmJump or JvmReturnTerm { Value: null or IrLocalRef or IrConst });

  private IrTry BuildTry(JvmTryRegion region, int afterTry, int breakTarget, int continueTarget, bool inSwitch) {
    var opened = this._open.Add(region.StartPc);
    this._protecting.Add(region);
    var body = this.StructureRegion(region.StartPc, afterTry, breakTarget, continueTarget, inSwitch, entered: true);
    this._protecting.Remove(region);
    var catches = new List<IrCatch>(region.Handlers.Count);
    foreach (var handler in region.Handlers)
      catches.Add(this.BuildCatch(handler, this.StructureRegion(handler.HandlerPc, afterTry, breakTarget, continueTarget, inSwitch)));

    if (opened)
      this._open.Remove(region.StartPc);

    return new(new IrBlock(body), catches, null);
  }

  private IrCatch BuildCatch((IrClassType CatchClass, int HandlerPc, IrLocal Stack0Local) handler, IEnumerable<IrStmt> body) {
    var caught = new IrLocal($"__ex_{handler.HandlerPc}_{this._counter++}", IrType.Object(handler.CatchClass));
    this._catchLocals.Add(caught);
    return new(handler.CatchClass, caught, null, new IrBlock([new IrAssign(handler.Stack0Local, new IrLocalRef(caught)), .. body]));
  }

  private IrWhile BuildWhileLoop(int headerPc, HashSet<int> bodySet, int exitPc, bool startsTry) {
    var opened = this._open.Add(headerPc);
    this._openLoops.Add(headerPc);
    // The first block of a do-while is its body: a branch there need not leave the loop.
    var isBody = this._blocks[headerPc].Terminator is not JvmJump && !this._blocks[headerPc].Successors().Contains(exitPc);
    var loop = startsTry || isBody
      ? new(new IrConst(IrType.Bool, 1), new IrBlock(this.StructureRegion(headerPc, stopPc: headerPc, breakTarget: exitPc, continueTarget: headerPc, inSwitch: false, entered: true)))
      : this.BuildLoopFromHeader(headerPc, bodySet, exitPc);
    this._openLoops.Remove(headerPc);
    if (opened)
      this._open.Remove(headerPc);

    return loop;
  }

  private IrWhile BuildLoopFromHeader(int headerPc, HashSet<int> bodySet, int exitPc) {
    var header = this._blocks[headerPc];
    if (header.Statements.Count == 0 && header.Terminator is JvmBranch br) {
      if (br.FalseTarget == exitPc && bodySet.Contains(br.TrueTarget)) {
        var body = this.StructureRegion(br.TrueTarget, stopPc: headerPc, breakTarget: exitPc, continueTarget: headerPc, inSwitch: false);
        return new IrWhile(br.Condition, new IrBlock(body));
      }

      if (br.TrueTarget == exitPc && bodySet.Contains(br.FalseTarget)) {
        var body = this.StructureRegion(br.FalseTarget, stopPc: headerPc, breakTarget: exitPc, continueTarget: headerPc, inSwitch: false);
        return new IrWhile(new IrUnary(IrUnaryOp.LogicalNot, br.Condition), new IrBlock(body));
      }
    }

    var loopBody = new List<IrStmt>(header.Statements);
    if (header.Terminator is JvmBranch headerBranch) {
      var exitTrue = headerBranch.TrueTarget == exitPc;
      var exitCond = exitTrue ? headerBranch.Condition : new IrUnary(IrUnaryOp.LogicalNot, headerBranch.Condition);
      var nextPc = exitTrue ? headerBranch.FalseTarget : headerBranch.TrueTarget;
      loopBody.Add(new IrIf(exitCond, new IrBlock([new IrBreak()]), null));
      loopBody.AddRange(this.StructureRegion(nextPc, stopPc: headerPc, breakTarget: exitPc, continueTarget: headerPc, inSwitch: false));
    } else if (header.Terminator is JvmJump jmp) {
      loopBody.AddRange(this.StructureRegion(jmp.Target, stopPc: headerPc, breakTarget: exitPc, continueTarget: headerPc, inSwitch: false));
    }

    return new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(loopBody));
  }

  /// <summary>
  /// A loop over a switch with a section per block, each under the handlers of the ranges it is in; a handler is
  /// a block like any other. It holds every block that is reached before <paramref name="stopPc"/>.
  /// </summary>
  private List<IrStmt> BuildDispatcher(int entryPc, int stopPc) {
    var reachable = new List<int>();
    var seen = new HashSet<int> { entryPc };
    var queue = new Queue<int>();
    queue.Enqueue(entryPc);
    while (queue.Count > 0) {
      var cur = queue.Dequeue();
      if (cur == stopPc || !this._blocks.TryGetValue(cur, out var blk))
        continue;

      reachable.Add(cur);
      foreach (var succ in blk.Successors().Concat(this.HandlersOf(cur).Select(handler => handler.HandlerPc)))
        if (succ != stopPc && seen.Add(succ))
          queue.Enqueue(succ);
    }

    // A block outside the ranges written around the dispatcher would run under their handlers.
    if (this._protecting.Any(region => !reachable.All(pc => this.MayStandIn(region, pc)))) {
      this._failed = true;
      return [];
    }

    reachable.Sort();
    var pcLocal = new IrLocal($"__pc_{this._counter++}", IrType.I32);
    this._prologueLocals.Add(pcLocal);
    var sections = new List<IrSwitchSection>(reachable.Count + 1);
    foreach (var pc in reachable) {
      var blk = this._blocks[pc];
      var stmts = new List<IrStmt>(blk.Statements);
      switch (blk.Terminator) {
        case JvmJump jmp:
          stmts.Add(new IrAssign(pcLocal, new IrConst(IrType.I32, jmp.Target)));
          break;
        case JvmBranch br:
          stmts.Add(new IrAssign(pcLocal, new IrConditional(br.Condition, new IrConst(IrType.I32, br.TrueTarget), new IrConst(IrType.I32, br.FalseTarget))));
          break;
        case JvmSwitchTerm sw: {
          var sub = new List<IrSwitchSection>();
          var hasDefault = false;
          foreach (var g in sw.Cases.GroupBy(c => c.Target)) {
            var isDef = g.Key == sw.DefaultTarget;
            if (isDef)
              hasDefault = true;

            sub.Add(new IrSwitchSection([.. g.Select(x => x.Key)], isDef, new IrBlock([new IrAssign(pcLocal, new IrConst(IrType.I32, g.Key))])));
          }

          if (!hasDefault)
            sub.Add(new IrSwitchSection([], true, new IrBlock([new IrAssign(pcLocal, new IrConst(IrType.I32, sw.DefaultTarget))])));

          stmts.Add(new IrSwitch(sw.Key, sub));
          break;
        }
        case JvmReturnTerm ret:
          stmts.Add(new IrReturn(ret.Value));
          break;
        case JvmThrowTerm thr:
          stmts.Add(new IrThrow(thr.Exception));
          break;
      }

      var catches = (MayThrow(blk) ? this.HandlersOf(pc) : [])
        .Select(handler => this.BuildCatch(handler, [new IrAssign(pcLocal, new IrConst(IrType.I32, handler.HandlerPc))]))
        .ToList();
      sections.Add(new IrSwitchSection([pc], false, catches.Count > 0 ? new IrBlock([new IrTry(new IrBlock(stmts), catches, null)]) : new IrBlock(stmts)));
    }

    // Without a place to stop at, the loop ends by a return or a throw: a condition would leave the end of the method reachable.
    if (stopPc >= 0)
      sections.Add(new IrSwitchSection([], true, new IrBlock([new IrAssign(pcLocal, new IrConst(IrType.I32, stopPc))])));

    IrExpr condition = stopPc >= 0
      ? new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(pcLocal), new IrConst(IrType.I32, stopPc))
      : new IrConst(IrType.Bool, 1);
    var loop = new IrWhile(condition, new IrBlock([new IrSwitch(new IrLocalRef(pcLocal), sections)]));
    return [new IrAssign(pcLocal, new IrConst(IrType.I32, entryPc)), loop];
  }

  /// <summary>
  /// The handlers an exception in the block at <paramref name="pc"/> may reach, in the order the JVM looks for them, but
  /// for those of the ranges written around it. A handler behind one for the same class or a base of it is never reached.
  /// </summary>
  private List<(IrClassType CatchClass, int HandlerPc, IrLocal Stack0Local)> HandlersOf(int pc) {
    var handlers = new List<(IrClassType CatchClass, int HandlerPc, IrLocal Stack0Local)>();
    foreach (var region in this._tryRegions)
      if (region.Contains(pc) && !this._protecting.Contains(region))
        foreach (var handler in region.Handlers)
          if (!handlers.Any(earlier => handler.CatchClass.DerivesFrom(earlier.CatchClass)))
            handlers.Add(handler);

    return handlers;
  }

  private JvmTryRegion? FindOutermostTryAt(int pc)
    => this._tryRegions.Where(region => region.StartPc == pc && !this._protecting.Contains(region)).MaxBy(region => region.EndPc);

  /// <summary>Where control goes behind a <c>try</c>: the one way out of its range that is no <c>break</c>, no <c>continue</c> and no <c>return</c>.</summary>
  private int FindAfterTry(JvmTryRegion region, int stopPc, int breakTarget, int continueTarget) {
    var exits = new HashSet<int>();
    foreach (var (pc, block) in this._blocks)
      if (region.Contains(pc))
        foreach (var succ in block.Successors())
          if (!this.MayStandIn(region, succ) && succ != breakTarget && succ != continueTarget)
            exits.Add(succ);

    return exits.Count == 1 ? exits.First() : stopPc;
  }

  private (HashSet<int> Body, List<int> Exits)? FindNaturalLoop(int headerPc, int stopPc) {
    var backSources = this._predecessors[headerPc].Where(pc => pc != stopPc && this._dominators[pc].Contains(headerPc)).ToList();
    if (backSources.Count == 0)
      return null;

    var body = new HashSet<int> { headerPc };
    var work = new Stack<int>();
    foreach (var src in backSources)
      if (body.Add(src))
        work.Push(src);

    while (work.Count > 0) {
      var node = work.Pop();
      foreach (var p in this._predecessors[node])
        if (body.Add(p))
          work.Push(p);
    }

    var exits = new HashSet<int>();
    foreach (var node in body)
      foreach (var succ in this._blocks[node].Successors())
        if (!body.Contains(succ))
          exits.Add(succ);

    return (body, exits.OrderBy(x => x).ToList());
  }

  private bool ContainsSwitchExitingLoop(HashSet<int> bodySet, List<int> exits) {
    if (exits.Count != 1)
      return false;

    var exitPc = exits[0];
    foreach (var pc in bodySet) {
      if (this._blocks[pc].Terminator is not JvmSwitchTerm)
        continue;

      var seen = new HashSet<int>();
      var stack = new Stack<int>(this._blocks[pc].Successors());
      while (stack.Count > 0) {
        var cur = stack.Pop();
        if (cur == exitPc)
          return true;

        if (!bodySet.Contains(cur) || !seen.Add(cur))
          continue;

        foreach (var succ in this._blocks[cur].Successors())
          stack.Push(succ);
      }
    }

    return false;
  }

  /// <summary>
  /// Where the ways out of a branch meet again. The end of the region is taken instead where a way reaches it first, as
  /// behind a <c>try</c> one of whose ways out is a <c>break</c>.
  /// </summary>
  private int ChooseMerge(int branchPc, int stopPc, int continueTarget) {
    var merge = this._immediatePostDom[branchPc];
    if (merge < 0 || merge == stopPc || stopPc < 0 || stopPc == continueTarget)
      return merge < 0 ? stopPc : merge;

    var seen = new HashSet<int> { merge };
    var work = new Stack<int>([branchPc]);
    while (work.TryPop(out var pc)) {
      if (pc == stopPc)
        return stopPc;

      if (seen.Add(pc) && this._blocks.TryGetValue(pc, out var block))
        foreach (var succ in block.Successors())
          work.Push(succ);
    }

    return merge;
  }

  /// <summary>The blocks before each block. Every block of a <c>try</c> range is before the range's handlers.</summary>
  private Dictionary<int, List<int>> ComputePredecessors() {
    var preds = this._blocks.Keys.ToDictionary(pc => pc, _ => new List<int>());
    foreach (var (pc, block) in this._blocks)
      foreach (var succ in block.Successors().Concat(this._tryRegions.Where(region => region.Contains(pc)).SelectMany(region => region.Handlers, (_, handler) => handler.HandlerPc)).Distinct())
        if (preds.TryGetValue(succ, out var list))
          list.Add(pc);

    return preds;
  }

  private Dictionary<int, HashSet<int>> ComputeDominators() {
    var all = this._blocks.Keys.ToHashSet();
    var preds = this._predecessors;
    var dom = new Dictionary<int, HashSet<int>>();
    foreach (var pc in all)
      dom[pc] = pc == 0 || preds[pc].Count == 0 ? [pc] : [.. all];

    var changed = true;
    while (changed) {
      changed = false;
      foreach (var pc in all) {
        if (pc == 0 || preds[pc].Count == 0)
          continue;

        HashSet<int>? next = null;
        foreach (var p in preds[pc])
          if (next is null)
            next = [.. dom[p]];
          else
            next.IntersectWith(dom[p]);

        next!.Add(pc);
        if (!next.SetEquals(dom[pc])) {
          dom[pc] = next;
          changed = true;
        }
      }
    }

    return dom;
  }

  private static Dictionary<int, int> ComputeImmediatePostDominators(Dictionary<int, JvmBasicBlock> blocks) {
    const int virtualExit = -1;
    var all = blocks.Keys.Append(virtualExit).ToHashSet();
    var postDom = new Dictionary<int, HashSet<int>>();
    foreach (var pc in all)
      postDom[pc] = pc == virtualExit ? [virtualExit] : [.. all];

    var changed = true;
    while (changed) {
      changed = false;
      foreach (var (pc, block) in blocks) {
        var succs = block.Successors().Where(blocks.ContainsKey).ToList();
        if (succs.Count == 0)
          succs.Add(virtualExit);

        HashSet<int>? next = null;
        foreach (var s in succs)
          if (next is null)
            next = [.. postDom[s]];
          else
            next.IntersectWith(postDom[s]);

        next!.Add(pc);
        if (!next.SetEquals(postDom[pc])) {
          postDom[pc] = next;
          changed = true;
        }
      }
    }

    var ipdom = new Dictionary<int, int>();
    foreach (var pc in blocks.Keys) {
      var strict = postDom[pc].Where(d => d != pc).ToList();
      var best = strict[0];
      var bestCount = postDom[best].Count;
      for (var i = 1; i < strict.Count; ++i) {
        var candidate = strict[i];
        var count = postDom[candidate].Count;
        if (count > bestCount) {
          best = candidate;
          bestCount = count;
        }
      }

      ipdom[pc] = best;
    }

    return ipdom;
  }

}
