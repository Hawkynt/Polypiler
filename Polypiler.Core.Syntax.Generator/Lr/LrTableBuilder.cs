using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Syntax.Generator.Lr;

/// <summary>An action of a state on a terminal: a shift to a state, or a reduction by a production.</summary>
/// <param name="IsShift">Whether it shifts.</param>
/// <param name="Target">The state shifted to, or the production reduced by.</param>
public readonly record struct LrAction(bool IsShift, int Target) {

  /// <inheritdoc />
  public override string ToString() => this.IsShift ? $"shift {this.Target}" : $"reduce {this.Target}";

}

/// <summary>A conflict the precedence declarations left open: a state, the terminal and the actions it has on it.</summary>
/// <param name="State">The state.</param>
/// <param name="Terminal">The terminal.</param>
/// <param name="Actions">The actions, the shift first, then the reductions by production.</param>
public sealed record LrConflict(int State, LrSymbol Terminal, IReadOnlyList<LrAction> Actions) {

  /// <summary>Whether a shift is among the actions: a shift/reduce conflict, else a reduce/reduce one.</summary>
  public bool IsShiftReduce => this.Actions[0].IsShift;

}

/// <summary>The automaton of a grammar and its actions: what the emitter packs into tables.</summary>
public sealed class LrAutomaton {

  /// <summary>The grammar.</summary>
  public required LrGrammar Grammar { get; init; }

  /// <summary>The number of states.</summary>
  public int StateCount => this.Actions.Count;

  /// <summary>The actions of each state by terminal; more than one where a conflict stays open.</summary>
  public required IReadOnlyList<IReadOnlyDictionary<int, IReadOnlyList<LrAction>>> Actions { get; init; }

  /// <summary>The successor of each state by nonterminal.</summary>
  public required IReadOnlyList<IReadOnlyDictionary<int, int>> Gotos { get; init; }

  /// <summary>
  /// The production each state reduces by without reading a token, or -1: the states whose only action is
  /// one reduction (Bison's consistent states), so the reduction's side effects run before the lexer is
  /// asked for the next token.
  /// </summary>
  public required IReadOnlyList<int> DefaultReductions { get; init; }

  /// <summary>The conflicts the precedence declarations left open.</summary>
  public required IReadOnlyList<LrConflict> Conflicts { get; init; }

  /// <summary>The shift/reduce conflicts precedence and associativity resolved, as Bison counts them in its report.</summary>
  public int Resolved { get; init; }

  /// <summary>The shift/reduce conflicts left open.</summary>
  public int ShiftReduce => this.Conflicts.Count(conflict => conflict.IsShiftReduce);

  /// <summary>The reduce/reduce conflicts left open.</summary>
  public int ReduceReduce => this.Conflicts.Count - this.ShiftReduce;

}

/// <summary>
/// Builds the LR automaton of a grammar: the canonical LR(1) construction (Knuth 1965) with states of
/// equal items merged as <see cref="LrType"/> says - always (LALR(1), the result of DeRemer and
/// Pennello's construction), where Pager's weak compatibility holds (Pager 1977, "A Practical General
/// Method for Constructing LR(k) Parsers"), or only where the look-ahead sets are equal (canonical
/// LR(1)). The look-aheads are propagated once more over the finished automaton, so a state carries no
/// look-ahead of a predecessor that a later merge redirected. Conflicts are resolved by precedence and
/// associativity as Bison resolves them (the Bison manual, "Shift/Reduce Conflicts" and "Operator
/// Precedence"): the rule's precedence is that of its <c>%prec</c> or of its last terminal.
/// </summary>
public sealed class LrTableBuilder {

  private readonly LrGrammar _grammar;
  private readonly int _terminals;
  private readonly int _words;
  private readonly int[] _itemOffset;
  private readonly int[] _itemProduction;
  private readonly int[] _itemDot;
  private readonly List<int>[] _productionsOf;
  private readonly bool[] _nullable;
  private readonly ulong[][] _first;
  private readonly ulong[]?[] _restFirst;
  private readonly bool[] _restNullable;

  private sealed class State(int[] kernel, ulong[][] lookaheads) {

    public int[] Kernel { get; } = kernel;

    public ulong[][] Lookaheads { get; } = lookaheads;

    public SortedDictionary<int, State> Gotos { get; } = [];

    public bool Queued { get; set; }

    public int Number { get; set; } = -1;

  }

  private readonly Dictionary<string, List<State>> _byCore = new(StringComparer.Ordinal);
  private readonly Queue<State> _queue = new();

  private LrTableBuilder(LrGrammar grammar) {
    this._grammar = grammar;
    this._terminals = grammar.TerminalCount;
    this._words = (this._terminals + 63) / 64;
    var productions = grammar.Productions;
    this._itemOffset = new int[productions.Count];
    var items = 0;
    foreach (var production in productions) {
      this._itemOffset[production.Index] = items;
      items += production.Rhs.Count + 1;
    }

    this._itemProduction = new int[items];
    this._itemDot = new int[items];
    foreach (var production in productions)
      for (var dot = 0; dot <= production.Rhs.Count; dot++) {
        this._itemProduction[this._itemOffset[production.Index] + dot] = production.Index;
        this._itemDot[this._itemOffset[production.Index] + dot] = dot;
      }

    var symbols = grammar.Symbols.Count;
    this._productionsOf = new List<int>[symbols];
    for (var i = 0; i < symbols; i++)
      this._productionsOf[i] = [];

    foreach (var production in productions)
      this._productionsOf[production.Lhs.Index].Add(production.Index);

    this._nullable = new bool[symbols];
    this._first = new ulong[symbols][];
    for (var i = 0; i < symbols; i++) {
      this._first[i] = new ulong[this._words];
      if (i < this._terminals)
        Set(this._first[i], i);
    }

    for (var changed = true; changed;) {
      changed = false;
      foreach (var production in productions) {
        var lhs = production.Lhs.Index;
        var all = true;
        foreach (var symbol in production.Rhs) {
          changed |= Or(this._first[lhs], this._first[symbol.Index]);
          if (!this._nullable[symbol.Index]) {
            all = false;
            break;
          }
        }

        if (all && !this._nullable[lhs]) {
          this._nullable[lhs] = true;
          changed = true;
        }
      }
    }

    this._restFirst = new ulong[items][];
    this._restNullable = new bool[items];
    for (var item = 0; item < items; item++) {
      var production = productions[this._itemProduction[item]];
      var dot = this._itemDot[item];
      if (dot == production.Rhs.Count || production.Rhs[dot].IsTerminal)
        continue;

      var first = new ulong[this._words];
      var nullable = true;
      for (var i = dot + 1; i < production.Rhs.Count && nullable; i++) {
        Or(first, this._first[production.Rhs[i].Index]);
        nullable = this._nullable[production.Rhs[i].Index];
      }

      this._restFirst[item] = first;
      this._restNullable[item] = nullable;
    }
  }

  /// <summary>Builds the automaton of a grammar.</summary>
  /// <param name="grammar">The grammar.</param>
  /// <exception cref="GrammarException">A nonterminal derives no string of terminals or cannot be reached from the start symbol.</exception>
  public static LrAutomaton Build(LrGrammar grammar) {
    ArgumentNullException.ThrowIfNull(grammar);
    Check(grammar);
    return new LrTableBuilder(grammar).Run();
  }

  /// <summary>Refuses the nonterminals Bison calls useless: unreachable from the start symbol, or deriving no string of terminals.</summary>
  private static void Check(LrGrammar grammar) {
    var productive = new bool[grammar.Symbols.Count];
    for (var i = 0; i < grammar.TerminalCount; i++)
      productive[i] = true;

    for (var changed = true; changed;) {
      changed = false;
      foreach (var production in grammar.Productions)
        if (!productive[production.Lhs.Index] && production.Rhs.All(symbol => productive[symbol.Index])) {
          productive[production.Lhs.Index] = true;
          changed = true;
        }
    }

    foreach (var symbol in grammar.Nonterminals)
      if (!productive[symbol.Index])
        throw new GrammarException($"line {symbol.Line}: the nonterminal {symbol.Name} derives no string of tokens");

    var reachable = new bool[grammar.Symbols.Count];
    var pending = new Stack<LrSymbol>([grammar.Productions[0].Lhs]);
    while (pending.Count > 0) {
      var symbol = pending.Pop();
      if (reachable[symbol.Index])
        continue;

      reachable[symbol.Index] = true;
      foreach (var production in grammar.Productions.Where(production => production.Lhs == symbol))
        foreach (var next in production.Rhs.Where(next => !next.IsTerminal))
          pending.Push(next);
    }

    foreach (var symbol in grammar.Nonterminals)
      if (!reachable[symbol.Index])
        throw new GrammarException($"line {symbol.Line}: the nonterminal {symbol.Name} cannot be reached from the start symbol {grammar.Start.Name}");
  }

  private LrAutomaton Run() {
    var initial = this.Find([this._itemOffset[0]], [new ulong[this._words]]);
    while (this._queue.Count > 0) {
      var state = this._queue.Dequeue();
      state.Queued = false;
      this.Expand(state);
    }

    var states = Number(initial);
    this.Propagate(states);
    return this.Actions(states);
  }

  // ---------------------------------------------------------------------------------------------
  // Construction

  private static string Core(int[] kernel) => string.Join(",", kernel);

  private State Find(int[] kernel, ulong[][] lookaheads) {
    var core = Core(kernel);
    if (!this._byCore.TryGetValue(core, out var candidates))
      this._byCore[core] = candidates = [];

    foreach (var candidate in candidates) {
      if (!this.Compatible(candidate.Lookaheads, lookaheads))
        continue;

      var grown = false;
      for (var i = 0; i < kernel.Length; i++)
        grown |= Or(candidate.Lookaheads[i], lookaheads[i]);

      if (grown)
        this.Enqueue(candidate);

      return candidate;
    }

    var state = new State(kernel, [.. lookaheads.Select(set => (ulong[])set.Clone())]);
    candidates.Add(state);
    this.Enqueue(state);
    return state;
  }

  private void Enqueue(State state) {
    if (state.Queued)
      return;

    state.Queued = true;
    this._queue.Enqueue(state);
  }

  private bool Compatible(ulong[][] a, ulong[][] b) {
    switch (this._grammar.Type) {
      case LrType.Lalr:
        return true;
      case LrType.Canonical:
        for (var i = 0; i < a.Length; i++)
          if (!a[i].AsSpan().SequenceEqual(b[i]))
            return false;

        return true;
      default:
        // Pager's weak compatibility: merging may not let a look-ahead of one item meet another item's,
        // unless the two items already share a look-ahead in one of the states.
        for (var i = 0; i < a.Length; i++)
          for (var j = i + 1; j < a.Length; j++)
            if ((Meets(a[i], b[j]) | Meets(b[i], a[j])) & !(Meets(a[i], a[j]) | Meets(b[i], b[j])))
              return false;

        return true;
    }
  }

  private void Expand(State state) {
    var (items, lookaheads) = this.Closure(state.Kernel, state.Lookaheads);
    var next = new SortedDictionary<int, List<(int Item, ulong[] Lookahead)>>();
    foreach (var item in items) {
      var production = this._grammar.Productions[this._itemProduction[item]];
      var dot = this._itemDot[item];
      if (dot == production.Rhs.Count)
        continue;

      var symbol = production.Rhs[dot].Index;
      if (!next.TryGetValue(symbol, out var kernel))
        next[symbol] = kernel = [];

      kernel.Add((item + 1, lookaheads[item]));
    }

    foreach (var (symbol, kernel) in next) {
      kernel.Sort((x, y) => x.Item.CompareTo(y.Item));
      state.Gotos[symbol] = this.Find([.. kernel.Select(entry => entry.Item)], [.. kernel.Select(entry => entry.Lookahead)]);
    }
  }

  /// <summary>The LR(1) closure of a kernel: every item and its look-ahead set, the kernel's first.</summary>
  private (List<int> Items, Dictionary<int, ulong[]> Lookaheads) Closure(int[] kernel, ulong[][] kernelLookaheads) {
    var items = new List<int>(kernel);
    var lookaheads = new Dictionary<int, ulong[]>();
    var pending = new Stack<int>();
    for (var i = 0; i < kernel.Length; i++) {
      lookaheads[kernel[i]] = (ulong[])kernelLookaheads[i].Clone();
      pending.Push(kernel[i]);
    }

    while (pending.Count > 0) {
      var item = pending.Pop();
      var first = this._restFirst[item];
      if (first is null)
        continue;

      var production = this._grammar.Productions[this._itemProduction[item]];
      var symbol = production.Rhs[this._itemDot[item]].Index;
      var inherited = this._restNullable[item] ? lookaheads[item] : null;
      foreach (var derived in this._productionsOf[symbol]) {
        var start = this._itemOffset[derived];
        if (!lookaheads.TryGetValue(start, out var set)) {
          lookaheads[start] = set = new ulong[this._words];
          items.Add(start);
          Or(set, first);
          if (inherited is not null)
            Or(set, inherited);

          pending.Push(start);
          continue;
        }

        var grown = Or(set, first);
        if (inherited is not null)
          grown |= Or(set, inherited);

        if (grown)
          pending.Push(start);
      }
    }

    return (items, lookaheads);
  }

  /// <summary>Numbers the states reachable from the first, breadth first and by symbol, so equal grammars give equal tables.</summary>
  private static List<State> Number(State initial) {
    var states = new List<State> { initial };
    initial.Number = 0;
    for (var i = 0; i < states.Count; i++)
      foreach (var target in states[i].Gotos.Values)
        if (target.Number < 0) {
          target.Number = states.Count;
          states.Add(target);
        }

    return states;
  }

  /// <summary>Recomputes every look-ahead set from the first state over the finished transitions.</summary>
  private void Propagate(List<State> states) {
    foreach (var state in states)
      foreach (var set in state.Lookaheads)
        Array.Clear(set, 0, set.Length);

    var pending = new Queue<State>([states[0]]);
    var queued = new bool[states.Count];
    queued[0] = true;
    while (pending.Count > 0) {
      var state = pending.Dequeue();
      queued[state.Number] = false;
      var (items, lookaheads) = this.Closure(state.Kernel, state.Lookaheads);
      foreach (var item in items) {
        var production = this._grammar.Productions[this._itemProduction[item]];
        var dot = this._itemDot[item];
        if (dot == production.Rhs.Count)
          continue;

        var target = state.Gotos[production.Rhs[dot].Index];
        var at = Array.IndexOf(target.Kernel, item + 1);
        if (Or(target.Lookaheads[at], lookaheads[item]) && !queued[target.Number]) {
          queued[target.Number] = true;
          pending.Enqueue(target);
        }
      }
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Actions and conflicts

  private LrAutomaton Actions(List<State> states) {
    var grammar = this._grammar;
    var actions = new List<IReadOnlyDictionary<int, IReadOnlyList<LrAction>>>();
    var gotos = new List<IReadOnlyDictionary<int, int>>();
    var defaults = new List<int>();
    var conflicts = new List<LrConflict>();
    var resolved = 0;
    foreach (var state in states) {
      var row = new SortedDictionary<int, List<LrAction>>();
      var stateGotos = new SortedDictionary<int, int>();
      foreach (var (symbol, target) in state.Gotos)
        if (symbol < this._terminals)
          row[symbol] = [new LrAction(true, target.Number)];
        else
          stateGotos[symbol] = target.Number;

      var (items, lookaheads) = this.Closure(state.Kernel, state.Lookaheads);
      foreach (var item in items.Order()) {
        var production = this._itemProduction[item];
        if (this._itemDot[item] != grammar.Productions[production].Rhs.Count)
          continue;

        foreach (var terminal in Members(lookaheads[item])) {
          if (!row.TryGetValue(terminal, out var list))
            row[terminal] = list = [];

          list.Add(new LrAction(false, production));
        }
      }

      var final = new SortedDictionary<int, IReadOnlyList<LrAction>>();
      var explicitError = false;
      foreach (var (terminal, list) in row) {
        var kept = this.Resolve(list, terminal, ref resolved);
        if (kept.Count == 0) {
          // %nonassoc: the operator against itself is an error, which no default reduction may hide.
          explicitError = true;
          continue;
        }

        if (kept.Count > 1) {
          var conflict = new LrConflict(state.Number, grammar.Symbols[terminal], kept);
          conflicts.Add(conflict);
          if (!grammar.Glr)
            kept = [kept[0]];
        }

        final[terminal] = kept;
      }

      var distinct = final.Values.SelectMany(list => list).Distinct().ToList();
      var accepts = state.Kernel.Contains(this._itemOffset[0] + 2);
      defaults.Add(accepts ? 0 : !explicitError && distinct.Count == 1 && distinct[0] is { IsShift: false } only ? only.Target : -1);
      actions.Add(final);
      gotos.Add(stateGotos);
    }

    var automaton = new LrAutomaton {
      Grammar = grammar,
      Actions = actions,
      Gotos = gotos,
      DefaultReductions = defaults,
      Conflicts = conflicts,
      Resolved = resolved
    };
    if (!grammar.Glr && (automaton.ShiftReduce != (grammar.ExpectedShiftReduce ?? 0) || automaton.ReduceReduce != (grammar.ExpectedReduceReduce ?? 0)))
      throw new GrammarException($"{automaton.ShiftReduce} shift/reduce, {automaton.ReduceReduce} reduce/reduce conflicts, "
        + $"expected {grammar.ExpectedShiftReduce ?? 0} and {grammar.ExpectedReduceReduce ?? 0}: declare precedence, %expect them, or use %glr-parser\n"
        + string.Join("\n", conflicts.Select(conflict => Describe(grammar, conflict))));

    return automaton;
  }

  /// <summary>
  /// The actions of a state on a terminal after precedence: a shift against a reduction is decided by
  /// the levels of the terminal and the rule, and on one level by associativity; what stays is in order,
  /// the shift first and then the reductions by production, so the first is Bison's default choice.
  /// </summary>
  private List<LrAction> Resolve(List<LrAction> actions, int terminal, ref int resolved) {
    if (actions.Count == 1)
      return actions;

    var shift = actions.Where(action => action.IsShift).ToList();
    var reductions = actions.Where(action => !action.IsShift).OrderBy(action => action.Target).ToList();
    if (shift.Count == 0)
      return reductions;

    var token = this._grammar.Symbols[terminal];
    var keepShift = true;
    var kept = new List<LrAction>();
    foreach (var reduction in reductions) {
      var rule = this._grammar.Productions[reduction.Target].PrecedenceSymbol;
      if (token.Precedence == 0 || rule is null || rule.Precedence == 0) {
        kept.Add(reduction);
        continue;
      }

      if (rule.Precedence == token.Precedence && token.Associativity == LrAssociativity.Precedence) {
        kept.Add(reduction);
        continue;
      }

      resolved++;
      if (rule.Precedence > token.Precedence || rule.Precedence == token.Precedence && token.Associativity == LrAssociativity.Left) {
        keepShift = false;
        kept.Add(reduction);
      } else if (rule.Precedence == token.Precedence && token.Associativity == LrAssociativity.NonAssoc) {
        keepShift = false;
      }
    }

    return keepShift ? [.. shift, .. kept] : kept;
  }

  /// <summary>A conflict as the generator reports it: the state, the terminal and each action with its production.</summary>
  /// <param name="grammar">The grammar.</param>
  /// <param name="conflict">The conflict.</param>
  public static string Describe(LrGrammar grammar, LrConflict conflict) {
    ArgumentNullException.ThrowIfNull(grammar);
    ArgumentNullException.ThrowIfNull(conflict);
    var actions = conflict.Actions.Select(action => action.IsShift ? $"shift to {action.Target}" : $"reduce by {grammar.Productions[action.Target]} (line {grammar.Productions[action.Target].Line})");
    return $"  state {conflict.State} on {conflict.Terminal.Name}: {string.Join("; ", actions)}";
  }

  // ---------------------------------------------------------------------------------------------
  // Bit sets of terminals

  private static void Set(ulong[] set, int bit) => set[bit >> 6] |= 1UL << (bit & 63);

  private static bool Or(ulong[] target, ulong[] source) {
    var grown = false;
    for (var i = 0; i < target.Length; i++) {
      var merged = target[i] | source[i];
      grown |= merged != target[i];
      target[i] = merged;
    }

    return grown;
  }

  private static bool Meets(ulong[] a, ulong[] b) {
    for (var i = 0; i < a.Length; i++)
      if ((a[i] & b[i]) != 0)
        return true;

    return false;
  }

  private static IEnumerable<int> Members(ulong[] set) {
    for (var word = 0; word < set.Length; word++)
      for (var bits = set[word]; bits != 0; bits &= bits - 1)
        yield return word * 64 + TrailingZeroCount(bits);
  }

  /// <summary>The zero bits below the lowest set bit of a word that is not zero.</summary>
  private static int TrailingZeroCount(ulong bits) {
    var count = 0;
    for (; (bits & 0xFFFF_FFFF) == 0; bits >>= 32)
      count += 32;

    for (; (bits & 1) == 0; bits >>= 1)
      count++;

    return count;
  }

}
