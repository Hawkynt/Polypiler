using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Batch;

public static partial class BatchFrontend {

  private sealed class Script(IReadOnlyList<Instruction> instructions, IReadOnlyDictionary<string, int> labels,
    IReadOnlyDictionary<string, IrLocal> locals, Action<int[][], int[]>? validate = null,
    IReadOnlySet<IrLocal>? preassigned = null, IReadOnlySet<IrLocal>? scopedLocals = null, bool initialDelayedExpansion = false) {

    /// <summary>
    /// Lifts the reachable statements: their label graph goes to the shared structurer (<see cref="DirToTree"/>) as
    /// DIR, one block per statement, and comes back as loops, ifs and blocks, or as one dispatch loop with
    /// <c>PLY4103</c> where the graph is irreducible. DIR has no strings, so a block carries what its statement
    /// does as a call of a name of its own, a void call for its statements and a call with the value for a
    /// GOTO's condition or an EXIT's status; the structured tree gets them back in those places.
    /// </summary>
    public IrModule Lift(string name, ICollection<Diagnostic> diagnostics) {
      var edges = Enumerable.Range(0, instructions.Count).Select(this.Successors).ToArray();
      var reachable = this.Reachable(edges);
      var (entryDepths, entryAssigned) = this.CheckAssignments(edges, reachable);
      validate?.Invoke(edges, reachable);

      var used = reachable.SelectMany(index => References(instructions[index])).ToHashSet();
      foreach (var index in reachable)
        if (instructions[index] is Assignment { Value: not (IrConst or IrStrConst) } assignment)
          used.Add(assignment.Destination);

      var backups = this.BuildScopeBackups(reachable, entryDepths, entryAssigned, used);
      var storage = locals.Values.Where(used.Contains).Concat(backups.Values).Distinct().ToArray();
      var bodies = reachable.ToDictionary(index => index, index => this.Statements(index, used, entryDepths, entryAssigned, backups));
      CheckDecimalTextOperands(instructions, edges, reachable, bodies, storage);

      var carried = new Carried();
      var structured = DirToTree.Structure(this.Graph(edges, reachable, bodies, carried), diagnostics);

      // Definite assignment proves these storage initializers are never observable (except preassigned state like errorlevel).
      IrStmt[] statements = [.. storage.Select(local => new IrDeclare(local, local.Type.IsString ? new IrStrConst("") : Number(0))),
        .. carried.Restore(structured.Body).Statements];
      IrFunction run = new("Run", true, IrType.I32, [], [.. storage, .. structured.Locals], new(statements));
      return new(name, [run]);
    }

    /// <summary>
    /// The label graph as DIR: an entry block, then one block per run of statements that only follow each
    /// other (a statement that one edge reaches, from a statement with that one edge), in source order.
    /// </summary>
    private DirFunction Graph(int[][] edges, int[] reachable, Dictionary<int, IrStmt[]> bodies, Carried carried) {
      var predecessors = reachable.ToDictionary(index => index, _ => 0);
      foreach (var from in reachable)
        foreach (var to in edges[from])
          ++predecessors[to];

      var followed = reachable.Where(from => edges[from].Length == 1).Select(from => edges[from][0]).ToHashSet();
      var function = new DirFunction("Run", IrType.I32, "entry");
      var blocks = new Dictionary<int, DirBlock>();
      foreach (var index in reachable)
        if (index == 0 || predecessors[index] != 1 || !followed.Contains(index))
          blocks.Add(index, function.AddBlock($"s{index.ToString(CultureInfo.InvariantCulture)}"));

      function.SetTerminator(function.Entry, new DirJump(DirEdge.To(blocks[0])));
      foreach (var (leader, block) in blocks) {
        var last = leader;
        var statements = new List<IrStmt>(bodies[leader]);
        while (edges[last] is [var next] && !blocks.ContainsKey(next)) {
          last = next;
          statements.AddRange(bodies[last]);
        }

        if (statements.Count > 0)
          function.Append(block, new DirCall(carried.Add([.. statements])), IrType.Void, []);
        DirEdge To(int successor) => DirEdge.To(blocks[edges[last][successor]]);
        function.SetTerminator(block, instructions[last] switch {
          Jump { Condition: { } condition } => new DirBranch(
            function.Append(block, new DirCall(carried.Add(condition)), condition.Type, [], "batchTest"), To(0), To(1)),
          Exit exit => new DirReturn(function.Append(block, new DirCall(carried.Add(exit.Status)), exit.Status.Type, [], "batchStatus")),
          _ => new DirJump(To(0))
        });
      }
      return function;
    }

    /// <summary>What the blocks of the label graph carry, by the name of the call that stands for it.</summary>
    private sealed class Carried {

      private readonly Dictionary<string, IrStmt[]> _statements = new(StringComparer.Ordinal);
      private readonly Dictionary<string, IrExpr> _values = new(StringComparer.Ordinal);

      public string Add(IrStmt[] statements) {
        var name = this.Name();
        this._statements.Add(name, statements);
        return name;
      }

      public string Add(IrExpr value) {
        var name = this.Name();
        this._values.Add(name, value);
        return name;
      }

      private string Name() => "batch:" + (this._statements.Count + this._values.Count).ToString(CultureInfo.InvariantCulture);

      public IrBlock Restore(IrBlock block) => block with {
        Statements = [.. block.Statements.SelectMany(statement => statement is IrExprStmt { Expression: IrCall call } && this._statements.TryGetValue(call.Function, out var carried)
          ? carried : [this.Restore(statement)])]
      };

      // The structured form has no bare block: each of its blocks is the body of a loop, an if or a switch section.
      private IrStmt Restore(IrStmt statement)
        => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Restore)], [.. IrTree.Blocks(statement).Select(this.Restore)]);

      private IrExpr Restore(IrExpr expression) => expression is IrCall call && this._values.TryGetValue(call.Function, out var carried)
        ? carried : IrTree.With(expression, [.. IrTree.Operands(expression).Select(this.Restore)]);

    }

    private int[] Successors(int index) => instructions[index] switch {
      Exit => [],
      Jump { Condition: null } jump => [this.Target(jump)],
      Jump jump => [this.Target(jump), index + 1],
      _ => [index + 1]
    };

    private int Target(Jump jump) => labels.TryGetValue(jump.Target, out var index) ? index
      : throw new Refusal(jump.Line, $"unknown label {jump.Target}", malformed: true);

    private int[] Reachable(int[][] edges) {
      var visited = new HashSet<int> { 0 };
      var pending = new Queue<int>([0]);
      while (pending.TryDequeue(out var index))
        foreach (var target in edges[index]) {
          if (target == instructions.Count)
            throw new Refusal(instructions[index].Line, "reachable control flow falls off the end", malformed: true);
          if (visited.Add(target))
            pending.Enqueue(target);
        }
      return [.. visited.Order()];
    }

    private sealed class ScopeFrame(int frameId, HashSet<IrLocal> assigned, bool? delayedExpansion) {
      public int FrameId { get; } = frameId;
      public HashSet<IrLocal> Assigned { get; } = assigned;
      public bool? DelayedExpansion { get; set; } = delayedExpansion;
      public ScopeFrame Clone() => new(this.FrameId, new(this.Assigned), this.DelayedExpansion);
    }

    private sealed class ScopeState(List<ScopeFrame> frames) {
      public List<ScopeFrame> Frames { get; } = frames;
      public int Depth => this.Frames.Count - 1;
      public ScopeFrame Current => this.Frames[^1];

      public ScopeState Clone() => new([.. this.Frames.Select(frame => frame.Clone())]);
    }

    private (Dictionary<int, int> Depths, Dictionary<int, List<(int FrameId, HashSet<IrLocal> Assigned)>> Assigned)
      CheckAssignments(int[][] edges, int[] reachable) {
      var scoped = scopedLocals ?? locals.Values.ToHashSet();
      var initial = preassigned is null ? new HashSet<IrLocal>() : new HashSet<IrLocal>(preassigned);
      var entry = new Dictionary<int, ScopeState> { [0] = new([new(-1, initial, initialDelayedExpansion)]) };
      var pending = new Queue<int>([0]);

      while (pending.TryDequeue(out var index)) {
        var state = entry[index].Clone();
        switch (instructions[index]) {
          case Assignment assignment:
            state.Current.Assigned.Add(assignment.Destination);
            if (!scoped.Contains(assignment.Destination))
              foreach (var frame in state.Frames)
                frame.Assigned.Add(assignment.Destination);
            break;
          case ScopePush push:
            state.Frames.Add(new(push.FrameId, new(state.Current.Assigned), push.DelayedExpansion ?? state.Current.DelayedExpansion));
            break;
          case ScopePop pop:
            if (state.Frames.Count <= 1 || state.Frames[^1].FrameId != pop.FrameId)
              throw new Refusal(pop.Line, "unmatched ENDLOCAL");
            state.Frames.RemoveAt(state.Frames.Count - 1);
            break;
          case FrameUnwind unwind:
            while (state.Frames.Count > 1 && state.Frames[^1].FrameId == unwind.FrameId)
              state.Frames.RemoveAt(state.Frames.Count - 1);
            break;
        }

        foreach (var target in edges[index]) {
          if (!entry.TryGetValue(target, out var existing)) {
            entry.Add(target, state.Clone());
            pending.Enqueue(target);
          } else {
            if (existing.Frames.Count != state.Frames.Count
                || !Enumerable.Range(0, existing.Frames.Count).All(level => existing.Frames[level].FrameId == state.Frames[level].FrameId))
              throw new Refusal(instructions[target].Line, "unbalanced SETLOCAL/ENDLOCAL scope");
            var changed = false;
            for (var level = 0; level < existing.Frames.Count; ++level) {
              var incoming = state.Frames[level];
              var merged = existing.Frames[level];
              if (!merged.Assigned.IsSubsetOf(incoming.Assigned)) {
                merged.Assigned.IntersectWith(incoming.Assigned);
                changed = true;
              }
              if (merged.DelayedExpansion is not null && merged.DelayedExpansion != incoming.DelayedExpansion) {
                merged.DelayedExpansion = null;
                changed = true;
              }
            }
            if (changed)
              pending.Enqueue(target);
          }
        }
      }

      var names = locals.ToDictionary(pair => pair.Value, pair => pair.Key);
      foreach (var index in reachable) {
        var current = entry[index].Current;
        var instruction = instructions[index];
        if (instruction is Assignment { ReadsDelayedExpansion: true } or Jump { ReadsDelayedExpansion: true } or Exit { ReadsDelayedExpansion: true }
            && current.DelayedExpansion is not true)
          throw new Refusal(instruction.Line, "delayed expansion must be enabled on every path to this read");
        foreach (var local in References(instruction))
          if (!current.Assigned.Contains(local))
            throw new Refusal(instruction.Line, $"read of {names.GetValueOrDefault(local, local.Name)} before assignment");
      }

      return (entry.ToDictionary(pair => pair.Key, pair => pair.Value.Depth),
        entry.ToDictionary(pair => pair.Key, pair => pair.Value.Frames.Select(frame => (frame.FrameId, frame.Assigned)).ToList()));
    }

    private Dictionary<(int Depth, IrLocal Local), IrLocal> BuildScopeBackups(
      int[] reachable, Dictionary<int, int> entryDepths,
      Dictionary<int, List<(int FrameId, HashSet<IrLocal> Assigned)>> entryAssigned, HashSet<IrLocal> used) {
      var scoped = scopedLocals ?? locals.Values.ToHashSet();
      var backups = new Dictionary<(int Depth, IrLocal Local), IrLocal>();
      foreach (var index in reachable) {
        if (instructions[index] is not ScopePush)
          continue;
        var depth = entryDepths[index] + 1;
        foreach (var local in entryAssigned[index][^1].Assigned) {
          if (!scoped.Contains(local))
            continue;
          var key = (depth, local);
          if (!backups.ContainsKey(key)) {
            var backup = new IrLocal($"s{depth.ToString(CultureInfo.InvariantCulture)}_{local.Name}", local.Type);
            backups.Add(key, backup);
            used.Add(local);
          }
        }
      }
      return backups;
    }

    private static IEnumerable<IrLocal> References(Instruction instruction) {
      var expression = instruction switch {
        Assignment assignment => assignment.Value,
        WriteLine write => write.Text,
        Jump jump => jump.Condition,
        Exit exit => exit.Status,
        _ => null
      };
      return expression is null ? [] : IrTree.Nodes(expression).OfType<IrLocalRef>().Select(reference => reference.Local);
    }

    private IrStmt[] Statements(int index, IReadOnlySet<IrLocal> used, Dictionary<int, int> entryDepths,
      Dictionary<int, List<(int FrameId, HashSet<IrLocal> Assigned)>> entryAssigned, Dictionary<(int Depth, IrLocal Local), IrLocal> backups)
      => instructions[index] switch {
        Assignment assignment when used.Contains(assignment.Destination) => [new IrAssign(assignment.Destination, assignment.Value)],
        WriteLine write => [new IrWriteLine(write.Text)],
        ScopePush => [.. SaveStatements(entryDepths[index] + 1, entryAssigned[index][^1].Assigned, backups)],
        ScopePop => [.. RestoreStatements(entryDepths[index], entryAssigned[index][^2].Assigned, backups)],
        FrameUnwind unwind => [.. UnwindStatements(entryAssigned[index], unwind.FrameId, backups)],
        _ => []
      };

    private static IEnumerable<IrStmt> SaveStatements(int depth, HashSet<IrLocal> outerAssigned,
      Dictionary<(int Depth, IrLocal Local), IrLocal> backups) {
      foreach (var local in outerAssigned)
        if (backups.TryGetValue((depth, local), out var backup))
          yield return new IrAssign(backup, new IrLocalRef(local));
    }

    private static IEnumerable<IrStmt> RestoreStatements(int depth, HashSet<IrLocal> outerAssigned,
      Dictionary<(int Depth, IrLocal Local), IrLocal> backups) {
      foreach (var local in outerAssigned)
        if (backups.TryGetValue((depth, local), out var backup))
          yield return new IrAssign(local, new IrLocalRef(backup));
    }

    private static IEnumerable<IrStmt> UnwindStatements(List<(int FrameId, HashSet<IrLocal> Assigned)> frames, int frameId,
      Dictionary<(int Depth, IrLocal Local), IrLocal> backups) {
      for (var level = frames.Count - 1; level > 0 && frames[level].FrameId == frameId; --level)
        foreach (var statement in RestoreStatements(level, frames[level - 1].Assigned, backups))
          yield return statement;
    }

    private static IrConst Number(int value) => new(IrType.I32, value);

  }

}
