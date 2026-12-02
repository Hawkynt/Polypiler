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
  private int[] _states = new int[InitialDepth];
  private object?[] _values = new object?[InitialDepth];
  private int[] _locations = new int[InitialDepth];
  private int _top = -1;
  private int[] _lookahead = [];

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
  protected int LocationAt(int index) => this._locations[index];

  /// <summary>Where the production being reduced starts: <c>@$</c>.</summary>
  protected int ReductionLocation { get; private set; }

  /// <summary>Runs the action of a reduction: the generated half dispatches to its action methods.</summary>
  /// <param name="action">The action's number.</param>
  /// <param name="values">The value stack.</param>
  /// <param name="bottom">The index of the production's first symbol in <paramref name="values"/>.</param>
  protected abstract object? Reduce(int action, object?[] values, int bottom);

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
    if (this._lookahead.Length < this._states.Length)
      this._lookahead = new int[this._states.Length];

    Array.Copy(this._states, this._lookahead, this._top + 1);
    var top = this._top;
    while (true) {
      var state = this._lookahead[top];
      var production = this._tables.DefaultReduction[state];
      var action = production > 0 ? -production - 1 : this._tables.Action(state, terminal);
      if (action == 0)
        return false;

      if (action > 0)
        return true;

      production = -action - 1;
      top -= this._tables.RuleLength[production];
      var next = this._tables.Goto(this._lookahead[top], this._tables.RuleLhs[production]);
      if (++top == this._lookahead.Length)
        Array.Resize(ref this._lookahead, top * 2);

      this._lookahead[top] = next;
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
    try {
      this.Push(0, null, this.TokenLocation);
      var terminal = -1;
      object? value = null;
      var location = 0;
      while (true) {
        var state = this._states[this._top];
        var production = this._tables.DefaultReduction[state];
        if (production == 0)
          return this._values[this._top - 1];

        if (production > 0) {
          this.ReduceBy(production);
          continue;
        }

        if (terminal < 0) {
          terminal = this.Lex(state, out value);
          location = this.TokenLocation;
        }

        var action = this._tables.Action(state, terminal);
        if (action >= LrTables.ConflictBase) {
          this.Split(floor, terminal, value, location);
          terminal = -1;
          value = null;
          continue;
        }

        if (action > 0) {
          this.Push(action - 1, value, location);
          terminal = -1;
          value = null;
          continue;
        }

        if (action < 0) {
          this.ReduceBy(-action - 1);
          continue;
        }

        throw this.SyntaxError(state, terminal, value);
      }
    } finally {
      Array.Clear(this._values, floor, this._top - floor + 1);
      this._top = floor - 1;
    }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private void Push(int state, object? value, int location) {
    if (++this._top == this._states.Length)
      this.Grow();

    this._states[this._top] = state;
    this._values[this._top] = value;
    this._locations[this._top] = location;
  }

  private void Grow() {
    Array.Resize(ref this._states, this._states.Length * 2);
    Array.Resize(ref this._values, this._values.Length * 2);
    Array.Resize(ref this._locations, this._locations.Length * 2);
  }

  private void ReduceBy(int production) {
    var bottom = this._top - this._tables.RuleLength[production] + 1;
    var location = this._locations[bottom - (bottom > this._top ? 1 : 0)];
    var result = this.Run(production, this._values, bottom, location);
    this._top = bottom - 1;
    this.Push(this._tables.Goto(this._states[this._top], this._tables.RuleLhs[production]), result, location);
  }

  /// <summary>The value of a reduction: its action, or the default <c>$$ = $1</c> (nothing for an empty production).</summary>
  private object? Run(int production, object?[] values, int bottom, int location) {
    var action = this._tables.RuleAction[production];
    if (action >= 0) {
      this.ReductionLocation = location;
      return this.Reduce(action, values, bottom);
    }

    return this._tables.RuleLength[production] > 0 ? values[bottom] : null;
  }

}
