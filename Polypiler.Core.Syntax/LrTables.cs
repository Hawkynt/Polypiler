using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Polypiler.Core.Syntax;

/// <summary>
/// The tables of a generated LR parser, packed as yacc packs them: the actions of a state are a row of
/// a comb (<c>base</c>, <c>check</c>, <c>value</c>: the entry of state <c>s</c> and terminal <c>t</c> is at
/// <c>base[s] + t</c> where <c>check</c> holds <c>s</c>), the gotos a comb by nonterminal with a default per
/// nonterminal. An action is 0 for an error, <c>n + 1</c> for a shift to state <c>n</c>, <c>-(p + 1)</c> for a
/// reduction by production <c>p</c>, and <see cref="ConflictBase"/><c> + c</c> for the actions of conflict
/// <c>c</c>, which the parser follows with a graph-structured stack.
/// </summary>
public sealed class LrTables {

  /// <summary>The first action value that names a conflict rather than one action.</summary>
  public const int ConflictBase = 1 << 30;

  private readonly int[] _actionBase;
  private readonly int[] _actionCheck;
  private readonly int[] _actionValue;
  private readonly int[] _gotoBase;
  private readonly int[] _gotoCheck;
  private readonly int[] _gotoValue;
  private readonly int[] _defaultGoto;

  /// <summary>Creates the tables of a grammar; the generator writes the call.</summary>
  /// <param name="symbolNames">The names of the symbols as error messages show them, terminals first.</param>
  /// <param name="terminalCount">The number of terminals.</param>
  /// <param name="actionBase">The row of each state in the action comb.</param>
  /// <param name="actionCheck">The state each entry of the action comb belongs to, -1 where none.</param>
  /// <param name="actionValue">The action of each entry.</param>
  /// <param name="defaultReduction">The production each state reduces by without a token, or -1; 0 accepts.</param>
  /// <param name="gotoBase">The column of each nonterminal in the goto comb.</param>
  /// <param name="gotoCheck">The nonterminal each entry of the goto comb belongs to, -1 where none.</param>
  /// <param name="gotoValue">The state of each entry.</param>
  /// <param name="defaultGoto">The state a nonterminal goes to where its column has no entry.</param>
  /// <param name="ruleLhs">The nonterminal of each production, counted from the first nonterminal.</param>
  /// <param name="ruleLength">The number of symbols of each production.</param>
  /// <param name="ruleAction">The action of each production, or -1 for the default <c>$$ = $1</c>.</param>
  /// <param name="ruleDynamicPrecedence">The <c>%dprec</c> of each production.</param>
  /// <param name="conflictStart">Where the actions of each conflict start in <paramref name="conflictActions"/>, one more entry than conflicts.</param>
  /// <param name="conflictActions">The actions of the conflicts, encoded as single actions are.</param>
  public LrTables(string[] symbolNames, int terminalCount, int[] actionBase, int[] actionCheck, int[] actionValue, int[] defaultReduction,
    int[] gotoBase, int[] gotoCheck, int[] gotoValue, int[] defaultGoto, int[] ruleLhs, int[] ruleLength, int[] ruleAction,
    int[] ruleDynamicPrecedence, int[] conflictStart, int[] conflictActions) {
    this.SymbolNames = symbolNames;
    this.TerminalCount = terminalCount;
    this._actionBase = actionBase;
    this._actionCheck = actionCheck;
    this._actionValue = actionValue;
    this.DefaultReduction = defaultReduction;
    this._gotoBase = gotoBase;
    this._gotoCheck = gotoCheck;
    this._gotoValue = gotoValue;
    this._defaultGoto = defaultGoto;
    this.RuleLhs = ruleLhs;
    this.RuleLength = ruleLength;
    this.RuleAction = ruleAction;
    this.RuleDynamicPrecedence = ruleDynamicPrecedence;
    this.ConflictStart = conflictStart;
    this.ConflictActions = conflictActions;
  }

  /// <summary>The row of each state in the action comb, for the parse loop's own lookups.</summary>
  internal int[] ActionBase => this._actionBase;

  /// <summary>The state each entry of the action comb belongs to.</summary>
  internal int[] ActionCheck => this._actionCheck;

  /// <summary>The action of each entry of the action comb.</summary>
  internal int[] ActionValue => this._actionValue;

  /// <summary>The column of each nonterminal in the goto comb.</summary>
  internal int[] GotoBase => this._gotoBase;

  /// <summary>The nonterminal each entry of the goto comb belongs to.</summary>
  internal int[] GotoCheck => this._gotoCheck;

  /// <summary>The state of each entry of the goto comb.</summary>
  internal int[] GotoValue => this._gotoValue;

  /// <summary>The state a nonterminal goes to where its column has no entry.</summary>
  internal int[] DefaultGoto => this._defaultGoto;

  /// <summary>The names of the symbols, terminals first.</summary>
  public IReadOnlyList<string> SymbolNames { get; }

  /// <summary>The number of terminals.</summary>
  public int TerminalCount { get; }

  /// <summary>The number of states.</summary>
  public int StateCount => this._actionBase.Length;

  /// <summary>The production each state reduces by without reading a token, or -1; production 0 accepts.</summary>
  public int[] DefaultReduction { get; }

  /// <summary>The nonterminal of each production, counted from the first nonterminal.</summary>
  public int[] RuleLhs { get; }

  /// <summary>The number of symbols of each production.</summary>
  public int[] RuleLength { get; }

  /// <summary>The action of each production, or -1 for the default.</summary>
  public int[] RuleAction { get; }

  /// <summary>The <c>%dprec</c> of each production.</summary>
  public int[] RuleDynamicPrecedence { get; }

  /// <summary>Where the actions of each conflict start.</summary>
  public int[] ConflictStart { get; }

  /// <summary>The actions of the conflicts.</summary>
  public int[] ConflictActions { get; }

  /// <summary>The action of a state on a terminal, encoded as the class summary says.</summary>
  /// <param name="state">The state.</param>
  /// <param name="terminal">The terminal.</param>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public int Action(int state, int terminal) {
    var at = this._actionBase[state] + terminal;
    return (uint)at < (uint)this._actionCheck.Length && this._actionCheck[at] == state ? this._actionValue[at] : 0;
  }

  /// <summary>The state a nonterminal leads to from a state.</summary>
  /// <param name="state">The state.</param>
  /// <param name="nonterminal">The nonterminal, counted from the first nonterminal.</param>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public int Goto(int state, int nonterminal) {
    var at = this._gotoBase[nonterminal] + state;
    return (uint)at < (uint)this._gotoCheck.Length && this._gotoCheck[at] == nonterminal ? this._gotoValue[at] : this._defaultGoto[nonterminal];
  }

}
