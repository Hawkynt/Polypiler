using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Whether the variables of one array are ever written while two of them may hold it at once (#3183): asymmetric/cross.js's
/// <c>vBar = new Uint16Array(n); fill vBar; vPacked = vBar;</c>, read by both afterwards until the next round gives each a
/// new array. Where none is, each variable may hold a copy of its own - nothing tells the copies apart - and the one array
/// of the IR needs no two owners in Rust. A forward walk of the body tracks which two variables may hold one array:
/// <c>x = y</c> makes them a pair, a variable declared or given anything else leaves its pairs, and the two branches of a
/// condition and every way round a loop are joined.
/// </summary>
internal static class SharedReads {

  /// <summary>
  /// Whether a statement writes one of the variables while it may share its array with another, or the walk cannot tell:
  /// the group is then left to the refusal of two owners.
  /// </summary>
  /// <param name="function">The function.</param>
  /// <param name="members">The variables of the group.</param>
  /// <param name="writtenBy">The variables of the group each statement writes the array of, by its own expressions.</param>
  /// <param name="writesElsewhere">Whether a statement's own expressions may write an array of the group's type through something else: a field, a list's element, a callee that reaches one.</param>
  /// <param name="givesNew">Whether a value other than a variable gives a new array, as a call that makes its result does.</param>
  /// <param name="byName">The functions of the module, for whether a callee keeps an array it is given.</param>
  public static bool WrittenWhileShared(IrFunction function, IReadOnlyCollection<IrLocal> members, IReadOnlyDictionary<IrStmt, HashSet<IrLocal>> writtenBy, Func<IrStmt, bool> writesElsewhere, Func<IrExpr, bool> givesNew, IReadOnlyDictionary<string, IrFunction> byName) {
    var group = new HashSet<IrLocal>(members, ReferenceEqualityComparer.Instance);
    var walk = new Walk(members, writtenBy, writesElsewhere, givesNew, statement => Escaping(statement, group.Contains, byName));
    if (IrTree.Nodes(function.Body).Any(node => node is IrLambda lambda && lambda.Captures.Any(walk.IsMember) || node is IrBind bind && (walk.IsMember(bind.Local) || walk.Names(bind.Value))))
      return true;

    walk.Block(function.Body, []);
    return walk.Unknown || walk.Shared;
  }

  /// <summary>
  /// The variables a statement's own expressions hand their array to something that keeps it: a list, a map or a set, a
  /// field, an element, a global, an object made, a callee that keeps it, or a value the walk does not follow. Reading it,
  /// an element, the length, a callee that only reads or writes it in place, does not.
  /// </summary>
  public static IEnumerable<IrLocal> Escaping(IrStmt statement, Func<IrLocal, bool> isMember, IReadOnlyDictionary<string, IrFunction> byName)
    => Escaping(statement, isMember, byName, new HashSet<(string, int)>());

  private static IEnumerable<IrLocal> Escaping(IrStmt statement, Func<IrLocal, bool> isMember, IReadOnlyDictionary<string, IrFunction> byName, HashSet<(string, int)> visiting) {
    IrLocal? Member(IrExpr value) => value is IrLocalRef reference && isMember(reference.Local) ? reference.Local : null;
    var kept = new List<IrLocal>();
    void Keep(IrExpr value) {
      if (Member(value) is { } local)
        kept.Add(local);
    }

    switch (statement) {
      case IrFieldStore store:
        Keep(store.Value);
        break;
      case IrStore store:
        Keep(store.Value);
        break;
      case IrGlobalAssign global:
        Keep(global.Value);
        break;
    }

    foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
      var operands = IrTree.Operands(node);
      for (var index = 0; index < operands.Count; ++index) {
        if (Member(operands[index]) is not { } local)
          continue;
        var read = node switch {
          IrArrayLoad or IrArrayLength or IrIntrinsic => true,
          IrCollection collection => !Stores(collection.Op),
          IrCall call => byName.TryGetValue(call.Function, out var callee) && !Keeps(callee, index, byName, visiting),
          _ => false
        };
        if (!read)
          kept.Add(local);
      }
    }

    return kept;
  }

  /// <summary>The operations that put a value into a collection.</summary>
  private static bool Stores(IrCollectionOp op) => op is IrCollectionOp.ListAdd or IrCollectionOp.SetAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListSet
    or IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd or IrCollectionOp.ListOf;

  /// <summary>Whether a function keeps the array of a parameter, or gives it to one that does; one that calls itself on the way does.</summary>
  private static bool Keeps(IrFunction callee, int index, IReadOnlyDictionary<string, IrFunction> byName, HashSet<(string, int)> visiting) {
    if (index >= callee.Parameters.Count || !visiting.Add((callee.Name, index)))
      return true;

    var parameter = callee.Parameters[index];
    bool IsParameter(IrLocal local) => ReferenceEquals(local, parameter);
    // A parameter given to another variable, or a lambda that captures it, is not followed.
    var keeps = ArrayOwnership.Statements(callee.Body).Any(statement => Escaping(statement, IsParameter, byName, visiting).Any()
        || statement is IrDeclare { Initializer: IrLocalRef { Local: var from } } && IsParameter(from)
        || statement is IrAssign { Value: IrLocalRef { Local: var source } } && IsParameter(source))
      || IrTree.Nodes(callee.Body).Any(node => node is IrLambda lambda && lambda.Captures.Any(IsParameter));
    visiting.Remove((callee.Name, index));
    return keeps;
  }

  /// <summary>Where a break or a continue takes the pairs it holds: the loop, or the switch a break leaves.</summary>
  private sealed record Frame(bool IsLoop, HashSet<(int, int)> Breaks, HashSet<(int, int)> Continues);

  private sealed class Walk(IReadOnlyCollection<IrLocal> members, IReadOnlyDictionary<IrStmt, HashSet<IrLocal>> writtenBy, Func<IrStmt, bool> writesElsewhere, Func<IrExpr, bool> givesNew, Func<IrStmt, IEnumerable<IrLocal>> escaping) {

    // What keeps an array a variable of the group handed on: it never lets go, so its pairs outlive the variable's (#3183).
    private readonly int _kept = members.Count;

    private readonly Dictionary<IrLocal, int> _ids = members.Select((local, index) => (local, index)).ToDictionary<(IrLocal local, int index), IrLocal, int>(pair => pair.local, pair => pair.index, ReferenceEqualityComparer.Instance);

    private readonly Stack<Frame> _frames = new();

    public bool Shared { get; private set; }

    public bool Unknown { get; private set; }

    public bool IsMember(IrLocal local) => this._ids.ContainsKey(local);

    public bool Names(IrExpr expression) => IrTree.Nodes(expression).Any(node => node is IrLocalRef reference && this.IsMember(reference.Local));

    public HashSet<(int, int)> Block(IrBlock block, HashSet<(int, int)> state) {
      foreach (var statement in block.Statements)
        state = this.Statement(statement, state);
      return state;
    }

    /// <summary>A statement's own expressions writing a variable that is one of a pair.</summary>
    private void Writes(IrStmt statement, HashSet<(int, int)> state) {
      if (writtenBy.TryGetValue(statement, out var written) && written.Any(local => this._ids.TryGetValue(local, out var id) && state.Any(pair => pair.Item1 == id || pair.Item2 == id)))
        this.Shared = true;
    }

    /// <summary>A statement's own expressions writing an array through something else, while something keeps one of the variables' (#3183).</summary>
    private void WritesKept(IrStmt statement, HashSet<(int, int)> state) {
      if (state.Any(pair => pair.Item2 == this._kept) && writesElsewhere(statement))
        this.Shared = true;
    }

    private HashSet<(int, int)> Statement(IrStmt statement, HashSet<(int, int)> state) {
      // The writes of a statement's own expressions come before what it gives a variable.
      this.Writes(statement, state);
      state = this.Kept(statement, state);
      this.WritesKept(statement, state);
      switch (statement) {
        case IrBlock inner:
          return this.Block(inner, state);
        case IrDeclare declare:
          return this.Given(declare.Local, declare.Initializer, state);
        case IrAssign assign:
          return this.Given(assign.Local, assign.Value, state);
        case IrIf choice: {
          var after = this.Block(choice.Then, [.. state]);
          after.UnionWith(choice.Else is null ? state : this.Block(choice.Else, [.. state]));
          return after;
        }
        case IrWhile loop:
          return this.Loop(statement, state, loop.Body, null, true);
        case IrDoWhile loop:
          return this.Loop(statement, state, loop.Body, null, false);
        case IrFor loop:
          return this.Loop(statement, state, loop.Body, loop.Step, true);
        case IrSwitch choice: {
          var frame = new Frame(false, [], []);
          this._frames.Push(frame);
          HashSet<(int, int)> after = choice.Sections.Any(section => section.IsDefault) ? [] : [.. state];
          foreach (var section in choice.Sections)
            after.UnionWith(this.Block(section.Body, [.. state]));
          this._frames.Pop();
          after.UnionWith(frame.Breaks);
          return after;
        }
        case IrBreak:
          if (this._frames.TryPeek(out var left))
            left.Breaks.UnionWith(state);
          return [];
        case IrContinue:
          this.Continue(state);
          return [];
        case IrReturn or IrThrow or IrRethrow:
          return [];
        default:
          // A statement of blocks the walk does not follow, a try or a foreach, is not told apart where it names the variables.
          if (IrTree.Blocks(statement).Any(block => IrTree.Nodes(block).Any(node => node is IrLocalRef reference && this.IsMember(reference.Local)) || this.Gives(block)))
            this.Unknown = true;
          // One that a break or a continue leaves takes its pairs past what follows it.
          if (state.Count > 0 && statement is IrTry or IrUsing or IrAlternativeStmt && IrTree.Blocks(statement).Any(block => Leaves(block, false)))
            this.Unknown = true;
          foreach (var inner in IrTree.Blocks(statement).SelectMany(ArrayOwnership.Statements))
            this.WritesKept(inner, state);
          return state;
      }
    }

    /// <summary>Whether a block holds a break or a continue of a loop or a switch around it.</summary>
    private static bool Leaves(IrBlock block, bool inSwitch) => block.Statements.Any(statement => statement switch {
      IrBreak => !inSwitch,
      IrContinue => true,
      IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
      _ => IrTree.Blocks(statement).Any(inner => Leaves(inner, inSwitch || statement is IrSwitch))
    });

    /// <summary>The array a statement hands on paired with what keeps it, and with every variable that holds it too.</summary>
    private HashSet<(int, int)> Kept(IrStmt statement, HashSet<(int, int)> state) {
      var handed = escaping(statement).Select(local => this._ids[local]).ToList();
      if (handed.Count == 0)
        return state;

      HashSet<(int, int)> next = [.. state];
      foreach (var id in handed) {
        next.Add((id, this._kept));
        foreach (var pair in state.Where(pair => (pair.Item1 == id || pair.Item2 == id) && pair.Item2 != this._kept))
          next.Add((pair.Item1 == id ? pair.Item2 : pair.Item1, this._kept));
      }

      return next;
    }

    /// <summary>A continue's pairs, taken to the loop around it, through a switch it stands in.</summary>
    private void Continue(HashSet<(int, int)> state) {
      foreach (var frame in this._frames)
        if (frame.IsLoop) {
          frame.Continues.UnionWith(state);
          return;
        }
    }

    /// <summary>Whether a block, or one within it, declares a variable of the group or gives one a value.</summary>
    private bool Gives(IrBlock block) => block.Statements.Any(statement => statement is IrDeclare { Local: var local } && this.IsMember(local)
      || statement is IrAssign { Local: var target } && this.IsMember(target) || statement is not IrBlock && IrTree.Blocks(statement).Any(this.Gives) || statement is IrBlock inner && this.Gives(inner));

    /// <summary>
    /// A loop walked until the pairs at its head hold still: those before it, at the end of its body and step and where a
    /// continue leaves; after it, those at the head, where its condition fails, and where a break leaves. A loop whose
    /// condition comes after its body reaches it with the pairs at the end of the body.
    /// </summary>
    private HashSet<(int, int)> Loop(IrStmt loop, HashSet<(int, int)> state, IrBlock body, IrBlock? step, bool testsFirst) {
      HashSet<(int, int)> head = [.. state];
      while (true) {
        var frame = new Frame(true, [], []);
        this._frames.Push(frame);
        var end = this.Block(body, [.. head]);
        this._frames.Pop();
        end.UnionWith(frame.Continues);
        if (step is not null)
          end = this.Block(step, end);
        // The condition runs again with whatever the body leaves.
        this.Writes(loop, end);
        end = this.Kept(loop, end);
        this.WritesKept(loop, end);
        HashSet<(int, int)> next = [.. head, .. end];
        if (next.SetEquals(head)) {
          HashSet<(int, int)> after = testsFirst ? [.. head] : [.. end];
          after.UnionWith(frame.Breaks);
          return after;
        }

        // The pairs only grow, and there are finitely many: the walk ends.
        head = next;
      }
    }

    /// <summary>
    /// A variable given a value: it leaves its pairs; given another of the group it pairs with it and with whatever that one
    /// is paired with. A value the walk cannot follow, a choice of two of them or a call that hands one back, is not told apart.
    /// </summary>
    private HashSet<(int, int)> Given(IrLocal local, IrExpr? value, HashSet<(int, int)> state) {
      if (!this._ids.TryGetValue(local, out var id))
        return state;

      if (value is IrLocalRef { Local: var from } && this._ids.TryGetValue(from, out var source)) {
        if (source == id)
          return state;
        HashSet<(int, int)> joined = [.. state.Where(pair => pair.Item1 != id && pair.Item2 != id), Ordered(id, source)];
        foreach (var pair in state.Where(pair => pair.Item1 == source || pair.Item2 == source)) {
          var other = pair.Item1 == source ? pair.Item2 : pair.Item1;
          if (other != id)
            joined.Add(Ordered(id, other));
        }

        return joined;
      }

      if (value is not null && !givesNew(value) && this.Names(value))
        this.Unknown = true;
      return [.. state.Where(pair => pair.Item1 != id && pair.Item2 != id)];
    }

    private static (int, int) Ordered(int a, int b) => a < b ? (a, b) : (b, a);

  }

}
