using System;
using System.Collections.Generic;

namespace Polypiler.Core.Syntax.Generator.Lr;

/// <summary>How the table builder merges LR(1) states that have the same items.</summary>
public enum LrType {

  /// <summary>Every two states with the same items merge: LALR(1), DeRemer's tables, Bison's default.</summary>
  Lalr,

  /// <summary>
  /// States merge where Pager's weak compatibility says the merge adds no conflict (Pager 1977): as
  /// small as LALR(1) on an LALR grammar, as strong as canonical LR(1) on any other. The default.
  /// </summary>
  Pager,

  /// <summary>States merge only where their look-ahead sets are equal: Knuth's canonical LR(1).</summary>
  Canonical

}

/// <summary>The associativity a precedence declaration gives its symbols.</summary>
public enum LrAssociativity {

  /// <summary><c>%left</c>: of an operator against itself, the reduction wins.</summary>
  Left,

  /// <summary><c>%right</c>: of an operator against itself, the shift wins.</summary>
  Right,

  /// <summary><c>%nonassoc</c>: an operator against itself is a syntax error.</summary>
  NonAssoc,

  /// <summary><c>%precedence</c>: a level and no associativity; a conflict within the level stays one.</summary>
  Precedence

}

/// <summary>A symbol of an LR grammar: a terminal (token) or a nonterminal.</summary>
/// <param name="Index">The number the tables use: terminals first, from 0 (<c>$end</c>), then nonterminals.</param>
/// <param name="Name">The name as the grammar writes it: <c>NAME</c>, <c>'+'</c>, <c>expr</c>.</param>
/// <param name="IsTerminal">Whether it is a terminal.</param>
public sealed record LrSymbol(int Index, string Name, bool IsTerminal) {

  /// <summary>The C# type of its value (<c>%token &lt;T&gt;</c>, <c>%type &lt;T&gt;</c>); <see langword="null"/> where it has none.</summary>
  public string? Type { get; set; }

  /// <summary>The level of its precedence, from 1 for the first declaration; 0 where it has none.</summary>
  public int Precedence { get; set; }

  /// <summary>The associativity of its level.</summary>
  public LrAssociativity Associativity { get; set; }

  /// <summary>The name an error message shows: a string alias (<c>"=="</c>) where the grammar gives one.</summary>
  public string? Alias { get; set; }

  /// <summary>The line it was first declared or used on.</summary>
  public int Line { get; init; }

}

/// <summary>A production: a nonterminal, the symbols it derives and the action of its reduction.</summary>
/// <param name="Index">Its number; 0 is <c>$accept: start $end</c>.</param>
/// <param name="Lhs">The nonterminal it derives.</param>
/// <param name="Rhs">The symbols, in order.</param>
/// <param name="Line">The line it starts on.</param>
public sealed record LrProduction(int Index, LrSymbol Lhs, IReadOnlyList<LrSymbol> Rhs, int Line) {

  /// <summary>The C# code of its action, without the braces; <see langword="null"/> for the default <c>$$ = $1</c>.</summary>
  public string? Action { get; init; }

  /// <summary>The names the action may use for the symbols: <c>expr[lhs]</c> gives <c>$lhs</c>, by position from 0.</summary>
  public IReadOnlyList<string?> Aliases { get; init; } = [];

  /// <summary>
  /// For the production of a mid-rule action (<c>$@n</c>), the symbols before it in the rule it was cut
  /// from, which its action reads below its own empty right side; empty for every other production.
  /// </summary>
  public IReadOnlyList<LrSymbol> Before { get; init; } = [];

  /// <summary>The aliases of <see cref="Before"/>.</summary>
  public IReadOnlyList<string?> BeforeAliases { get; init; } = [];

  /// <summary>The precedence symbol: <c>%prec</c>, or else its last terminal with a precedence.</summary>
  public LrSymbol? PrecedenceSymbol { get; init; }

  /// <summary>Its <c>%dprec</c>: which of two ambiguous parses GLR keeps, the larger; 0 where none is given.</summary>
  public int DynamicPrecedence { get; init; }

  /// <inheritdoc />
  public override string ToString() => $"{this.Lhs.Name}: {(this.Rhs.Count == 0 ? "%empty" : string.Join(" ", System.Linq.Enumerable.Select(this.Rhs, symbol => symbol.Name)))}";

}

/// <summary>An LR grammar as read from its <c>.y</c> file: symbols, productions, precedence and the options of its output.</summary>
public sealed class LrGrammar {

  /// <summary>The symbols, terminals first; index 0 is <c>$end</c>.</summary>
  public List<LrSymbol> Symbols { get; } = [];

  /// <summary>The productions; index 0 is <c>$accept: start $end</c>.</summary>
  public List<LrProduction> Productions { get; } = [];

  /// <summary>The number of terminals; nonterminals follow them.</summary>
  public int TerminalCount { get; set; }

  /// <summary>The start symbol.</summary>
  public LrSymbol Start { get; set; } = null!;

  /// <summary>How states merge.</summary>
  public LrType Type { get; set; } = LrType.Pager;

  /// <summary>Whether unresolved conflicts are parsed with GLR rather than refused (<c>%glr-parser</c>).</summary>
  public bool Glr { get; set; }

  /// <summary>The shift/reduce conflicts the grammar expects (<c>%expect</c>); <see langword="null"/> where it says nothing.</summary>
  public int? ExpectedShiftReduce { get; set; }

  /// <summary>The reduce/reduce conflicts the grammar expects (<c>%expect-rr</c>); <see langword="null"/> where it says nothing.</summary>
  public int? ExpectedReduceReduce { get; set; }

  /// <summary>The <c>%define</c> settings by key.</summary>
  public Dictionary<string, string> Defines { get; } = new(StringComparer.Ordinal);

  /// <summary>The code of <c>%code imports { … }</c>: written before the namespace of the output.</summary>
  public List<string> Imports { get; } = [];

  /// <summary>The parser class, <c>%define api.parser.class</c>; <see langword="null"/> where the grammar generates nothing.</summary>
  public string? ClassName => this.Defines.GetValueOrDefault("api.parser.class");

  /// <summary>The namespace, <c>%define api.namespace</c>.</summary>
  public string? Namespace => this.Defines.GetValueOrDefault("api.namespace");

  /// <summary>The nonterminals, in the order of their numbers.</summary>
  public IEnumerable<LrSymbol> Nonterminals {
    get {
      for (var i = this.TerminalCount; i < this.Symbols.Count; i++)
        yield return this.Symbols[i];
    }
  }

}
