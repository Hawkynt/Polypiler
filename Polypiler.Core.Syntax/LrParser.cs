using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The runtime of a generated LR parser (<c>polypiler-tooling grammar generate</c> on a <c>.y</c>
/// grammar): a table-driven shift/reduce loop over an array stack of states and values that grows by
/// doubling, with the reductions as generated methods that build the frontend's own nodes. The lexer is
/// a callback, <see cref="Lex"/>, that receives the state the parser is in, so a hand-written lexer that
/// tokenizes by context (Perl's term or operator, JavaScript's regular expression or division) reads the
/// position in the mode the grammar expects there, and every position is lexed exactly once. A state
/// whose only action is one reduction reduces without asking the lexer (Bison's consistent states), so
/// the side effects of that reduction - a declaration, a pragma - are in place before the next token is
/// read. Where the table marks a conflict the precedence declarations left open (<c>%glr-parser</c>), the
/// parser follows every action with a graph-structured stack (Tomita 1985), defers the reductions' actions
/// while the stacks are split, and runs them once, in the deterministic order, when one stack is left;
/// everywhere else it stays on the deterministic path. Parses nest: an action may parse embedded code
/// with the same parser, whose stack it shares.
/// </summary>
public abstract partial class LrParser {

  private const int InitialDepth = 64;

  private readonly LrTables _tables;
  private Slot[] _stack = new Slot[InitialDepth];
  private int _top = -1;
  private int[] _lookahead = [];

  /// <summary>
  /// An entry of the stack: a state, the value of the symbol that led to it and where that symbol starts.
  /// One array of them, not three, so a push is one bounds check and one cache line, and storing a value
  /// is a plain store: an element of an <see cref="object"/> array is checked against the array's type.
  /// </summary>
  protected struct Slot {

    /// <summary>The state.</summary>
    internal int State { readonly get; set; }

    /// <summary>Where the symbol starts, as the lexer counts it.</summary>
    internal int Location { readonly get; set; }

    /// <summary>The value of the symbol: what the reductions see as <c>$n</c>.</summary>
    public object? Value { readonly get; internal set; }

  }

  /// <summary>Starts a parser on the tables of its grammar.</summary>
  /// <param name="tables">The tables the generated half declares.</param>
  protected LrParser(LrTables tables) => this._tables = tables;

  /// <summary>The tables.</summary>
  protected LrTables Tables => this._tables;

  /// <summary>
  /// Reads the next token: the lexer callback. <paramref name="state"/> is the state the parser reads it in;
  /// <see cref="Accepts"/> tells which terminals it takes there.
  /// </summary>
  /// <param name="state">The state.</param>
  /// <param name="value">The token's value: what the reductions see as <c>$n</c> of the terminal.</param>
  /// <returns>The terminal, by its number in the generated half; 0 is the end of the input.</returns>
  protected abstract int Lex(int state, out object? value);

  /// <summary>
  /// Where the token <see cref="Lex"/> read last starts, as the hand-written half counts it (an offset, a
  /// line): the lexer sets it, and the reductions read it as <c>@n</c>. A nonterminal starts where its first
  /// symbol starts; an empty one where the symbol before it starts (Bison's default location, by start only).
  /// </summary>
  protected int TokenLocation { get; set; }

  /// <summary>Where the symbol at an index of the value stack starts: <c>@n</c> of a reduction.</summary>
  /// <param name="index">The index, <c>bottom</c> plus the symbol's offset.</param>
  protected int LocationAt(int index) => this._stack[index].Location;

  /// <summary>Where the production being reduced starts: <c>@$</c>.</summary>
  protected int ReductionLocation { get; private set; }

  /// <summary>Runs the action of a reduction: the generated half dispatches to its action methods.</summary>
  /// <param name="action">The action's number.</param>
  /// <param name="stack">The stack.</param>
  /// <param name="bottom">The index of the production's first symbol in <paramref name="stack"/>.</param>
  protected abstract object? Reduce(int action, Slot[] stack, int bottom);

  /// <summary>Whether a state has an action on a terminal: a shift, a reduction or a conflict.</summary>
  /// <param name="state">The state.</param>
  /// <param name="terminal">The terminal.</param>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  protected bool Accepts(int state, int terminal) => this._tables.Action(state, terminal) != 0;

  /// <summary>
  /// Whether the parser, at its current stack, would shift a terminal: the reductions it would make first
  /// are simulated on a copy of the states, without their actions (Bison's lookahead correction, LAC).
  /// <see cref="Accepts"/> answers for one state, where a default or merged lookahead may promise a
  /// reduction that a state further down refuses; a lexer that inserts a token, as perl's inserts a
  /// <c>;</c> before a <c>}</c>, asks here. A conflict counts as a shift.
  /// </summary>
  /// <param name="terminal">The terminal.</param>
  protected bool Shifts(int terminal) {
    var tables = this._tables;
    var top = this._top;
    var state = this._stack[top].State;
    var copied = false;
    while (true) {
      var production = tables.DefaultReduction[state];
      var action = production > 0 ? -production - 1 : tables.Action(state, terminal);
      if (action >= 0)
        return action > 0;

      // The states are copied at the first reduction only: where the top state shifts or refuses the
      // terminal itself, the answer costs one lookup.
      if (!copied) {
        if (this._lookahead.Length <= top + 1)
          this._lookahead = new int[this._stack.Length + 1];

        for (var i = 0; i <= top; i++)
          this._lookahead[i] = this._stack[i].State;

        copied = true;
      }

      production = -action - 1;
      top -= tables.RuleLength[production];
      state = tables.Goto(this._lookahead[top], tables.RuleLhs[production]);
      Room(ref this._lookahead, ++top)[top] = state;
    }
  }

  /// <summary>The terminals a state has an action on, by number.</summary>
  /// <param name="state">The state.</param>
  protected IReadOnlyList<int> Expected(int state) {
    var expected = new List<int>();
    for (var terminal = 0; terminal < this._tables.TerminalCount; terminal++)
      if (this.Accepts(state, terminal))
        expected.Add(terminal);

    return expected;
  }

  /// <summary>
  /// The message of a syntax error as Bison's verbose errors word it: <c>syntax error, unexpected X</c>,
  /// with <c>, expecting A or B</c> where at most four terminals would have been taken. A state that
  /// finds an error has an action on some terminal: one without any reduces by default and never errs.
  /// </summary>
  /// <param name="state">The state the error is found in.</param>
  /// <param name="terminal">The terminal read.</param>
  protected string ErrorMessage(int state, int terminal) {
    var text = new StringBuilder("syntax error, unexpected ").Append(this._tables.SymbolNames[terminal]);
    var expected = this.Expected(state);
    if (expected.Count <= 4) {
      text.Append(", expecting ");
      for (var i = 0; i < expected.Count; i++)
        text.Append(i == 0 ? "" : " or ").Append(this._tables.SymbolNames[expected[i]]);
    }

    return text.ToString();
  }

  /// <summary>The error a parse stops with where a state has no action on the token read.</summary>
  /// <param name="state">The state.</param>
  /// <param name="terminal">The terminal read.</param>
  /// <param name="value">Its value, as the lexer gave it.</param>
  protected virtual Exception SyntaxError(int state, int terminal, object? value)
    => new SyntaxErrorException(new SyntaxError(this.PositionOf(value), this.ErrorMessage(state, terminal)));

  /// <summary>The error a GLR parse stops with where two parses of one span remain and no <c>%dprec</c> decides.</summary>
  /// <param name="value">The value of the token read when the ambiguity had to be decided.</param>
  protected virtual Exception Ambiguity(object? value) => new SyntaxErrorException(new SyntaxError(this.PositionOf(value), "syntax is ambiguous"));

  /// <summary>Where a token starts, for the errors; the default knows no position.</summary>
  /// <param name="value">The token's value.</param>
  protected virtual SourcePosition PositionOf(object? value) => default;

  /// <summary>Parses from the first state to the end of the input and gives the start symbol's value.</summary>
  /// <exception cref="SyntaxErrorException">The input is not in the language, unless <see cref="SyntaxError"/> throws another error.</exception>
  protected object? Parse() {
    var floor = this._top + 1;
    // The tables in locals: the lexer and the actions are calls the JIT cannot see through, after which it
    // would load every array from its field again.
    var tables = this._tables;
    var defaultReduction = tables.DefaultReduction;
    var actionBase = tables.ActionBase;
    var actionCheck = tables.ActionCheck;
    var actionValue = tables.ActionValue;
    var ruleLength = tables.RuleLength;
    var ruleAction = tables.RuleAction;
    var ruleLhs = tables.RuleLhs;
    var gotoBase = tables.GotoBase;
    var gotoCheck = tables.GotoCheck;
    var gotoValue = tables.GotoValue;
    var defaultGoto = tables.DefaultGoto;
    // The stack and its top in locals as well: the field is written before each call into the hand-written
    // half, which may ask about the stack (Accepts, Shifts) or parse embedded code on top of it, and the
    // array is read back after it, which that parse may have grown. The top itself comes back unchanged.
    this.Push(0, null, this.TokenLocation);
    var stack = this._stack;
    var top = this._top;
    try {
      var terminal = -1;
      object? value = null;
      var location = 0;
      while (true) {
        var state = stack[top].State;
        var production = defaultReduction[state];
        if (production == 0)
          return stack[top - 1].Value;

        if (production < 0) {
          if (terminal < 0) {
            this._top = top;
            terminal = this.Lex(state, out value);
            location = this.TokenLocation;
            stack = this._stack;
          }

          var at = actionBase[state] + terminal;
          var action = (uint)at < (uint)actionCheck.Length && actionCheck[at] == state ? actionValue[at] : 0;
          if (action > 0) {
            if (action >= LrTables.ConflictBase) {
              this._top = top;
              this.Split(floor, terminal, value, location);
              stack = this._stack;
              top = this._top;
            } else {
              stack = Room(ref this._stack, ++top);

              ref var shifted = ref stack[top];
              shifted.State = action - 1;
              shifted.Value = value;
              shifted.Location = location;
            }

            terminal = -1;
            value = null;
            continue;
          }

          if (action == 0) {
            this._top = top;
            throw this.SyntaxError(state, terminal, value);
          }

          production = -action - 1;
        }

        // The reduction: the action over the handle, then the goto of the state below it, both looked up inline.
        var length = ruleLength[production];
        var bottom = top - length + 1;
        var start = stack[length == 0 ? bottom - 1 : bottom].Location;
        object? result;
        var number = ruleAction[production];
        if (number >= 0) {
          this.ReductionLocation = start;
          this._top = top;
          result = this.Reduce(number, stack, bottom);
          stack = this._stack;
        } else {
          result = DefaultValue(stack, length, bottom);
        }

        top = bottom - 1;
        var lhs = ruleLhs[production];
        var column = gotoBase[lhs] + stack[top].State;
        var target = (uint)column < (uint)gotoCheck.Length && gotoCheck[column] == lhs ? gotoValue[column] : defaultGoto[lhs];
        stack = Room(ref this._stack, ++top);

        ref var reduced = ref stack[top];
        reduced.State = target;
        reduced.Value = result;
        reduced.Location = start;
      }
    } finally {
      // What the loop pushed since the field was last written lies above it: the clearing takes the larger.
      this._top = Math.Max(this._top, top);
      Array.Clear(this._stack, floor, this._top - floor + 1);
      this._top = floor - 1;
    }
  }

  /// <summary>The array with room at an index one past its last use: doubled where the index is its length.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static T[] Room<T>(ref T[] array, int index) {
    if (index == array.Length)
      Array.Resize(ref array, index * 2);

    return array;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private void Push(int state, object? value, int location) {
    var top = ++this._top;
    ref var slot = ref Room(ref this._stack, top)[top];
    slot.State = state;
    slot.Value = value;
    slot.Location = location;
  }

  /// <summary>The value of a reduction: its action, or the default <c>$$ = $1</c> (nothing for an empty production).</summary>
  private object? Run(int production, int bottom, int location) {
    var action = this._tables.RuleAction[production];
    if (action >= 0) {
      this.ReductionLocation = location;
      return this.Reduce(action, this._stack, bottom);
    }

    return DefaultValue(this._stack, this._tables.RuleLength[production], bottom);
  }

  /// <summary>The value of a production without an action: <c>$$ = $1</c>, nothing for an empty one.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static object? DefaultValue(Slot[] stack, int length, int bottom) => length > 0 ? stack[bottom].Value : null;

}
