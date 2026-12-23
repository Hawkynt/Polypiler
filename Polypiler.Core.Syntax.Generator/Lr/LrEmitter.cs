using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Syntax.Generator.Lr;

/// <summary>The packed tables of an automaton, as <see cref="LrTables"/> takes them.</summary>
/// <param name="ActionBase">The row of each state in the action comb.</param>
/// <param name="ActionCheck">The state of each entry, -1 where none.</param>
/// <param name="ActionValue">The action of each entry.</param>
/// <param name="GotoBase">The column of each nonterminal in the goto comb.</param>
/// <param name="GotoCheck">The nonterminal of each entry, -1 where none.</param>
/// <param name="GotoValue">The state of each entry.</param>
/// <param name="DefaultGoto">The state of each nonterminal where its column has no entry.</param>
/// <param name="ConflictStart">Where each conflict's actions start, one more than conflicts.</param>
/// <param name="ConflictActions">The actions of the conflicts.</param>
public sealed record LrPacked(int[] ActionBase, int[] ActionCheck, int[] ActionValue, int[] GotoBase, int[] GotoCheck, int[] GotoValue,
  int[] DefaultGoto, int[] ConflictStart, int[] ConflictActions);

/// <summary>
/// Writes the C# half of an LR parser: the tables packed into combs (yacc's row displacement, first fit,
/// the longest rows first), a constant per terminal, and one method per action with <c>$$</c>, <c>$n</c> and
/// <c>$name</c> replaced by the value stack, cast to the symbols' <c>%type</c>s. The methods are reached
/// through a switch on the action's number, which the JIT compiles to a jump table; a grammar without
/// actions reduces to <see langword="null"/>.
/// </summary>
public static class LrEmitter {

  /// <summary>The first action that stands for a conflict, as <c>LrTables.ConflictBase</c> of the runtime reads it.</summary>
  public const int ConflictBase = 1 << 30;

  private static readonly Regex _references = new(@"([$@])(?:\$|(-?\d+)|\[([A-Za-z_][A-Za-z_0-9]*)\]|([A-Za-z_][A-Za-z_0-9]*))|\$<");

  /// <summary>Packs the actions and gotos of an automaton.</summary>
  /// <param name="automaton">The automaton.</param>
  public static LrPacked Pack(LrAutomaton automaton) {
    ArgumentNullException.ThrowIfNull(automaton);
    var conflictStart = new List<int> { 0 };
    var conflictActions = new List<int>();
    var rows = new List<(int Key, int Value)>[automaton.StateCount];
    for (var state = 0; state < automaton.StateCount; state++) {
      rows[state] = [];
      foreach (var (terminal, actions) in automaton.Actions[state]) {
        if (actions.Count == 1) {
          rows[state].Add((terminal, Encode(actions[0])));
          continue;
        }

        rows[state].Add((terminal, ConflictBase + conflictStart.Count - 1));
        conflictActions.AddRange(actions.Select(Encode));
        conflictStart.Add(conflictActions.Count);
      }
    }

    var (actionBase, actionCheck, actionValue) = Comb(rows);
    var nonterminals = automaton.Grammar.Symbols.Count - automaton.Grammar.TerminalCount;
    var columns = new List<(int Key, int Value)>[nonterminals];
    var defaultGoto = new int[nonterminals];
    for (var nonterminal = 0; nonterminal < nonterminals; nonterminal++) {
      var symbol = nonterminal + automaton.Grammar.TerminalCount;
      var column = new List<(int Key, int Value)>();
      for (var state = 0; state < automaton.StateCount; state++)
        if (automaton.Gotos[state].ContainsKey(symbol))
          column.Add((state, Bypass(automaton, state, symbol)));

      // The most frequent target is the default; on a tie the smallest state, so the tables stay stable.
      var frequent = column.GroupBy(entry => entry.Value).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).FirstOrDefault();
      defaultGoto[nonterminal] = frequent?.Key ?? 0;
      columns[nonterminal] = [.. column.Where(entry => entry.Value != defaultGoto[nonterminal])];
    }

    var (gotoBase, gotoCheck, gotoValue) = Comb(columns);
    return new(actionBase, actionCheck, actionValue, gotoBase, gotoCheck, gotoValue, defaultGoto, [.. conflictStart], [.. conflictActions]);
  }

  /// <summary>
  /// The state a goto leads to once the unit reductions it would make at once are made: where the state
  /// reached on a nonterminal <c>B</c> is consistent and reduces by <c>A: B</c> without an action, the parser
  /// would pop that state and go on with <c>A</c> before reading a token, so the goto leads to the state of
  /// <c>A</c> instead (chain-rule elimination). The value and the location stay those of <c>B</c>, which the
  /// default action <c>$$ = $1</c> would pass on, and nothing is lexed in between, so the parse is the same with
  /// one stack push less per unit rule. A GLR grammar keeps every reduction, since its stacks merge on them.
  /// </summary>
  private static int Bypass(LrAutomaton automaton, int state, int symbol) {
    var target = automaton.Gotos[state][symbol];
    if (automaton.Grammar.Glr)
      return target;

    while (automaton.DefaultReductions[target] is > 0 and var reduced
      && automaton.Grammar.Productions[reduced] is { Action: null, Rhs.Count: 1 } unit && unit.Rhs[0].Index == symbol) {
      symbol = unit.Lhs.Index;
      target = automaton.Gotos[state][symbol];
    }

    return target;
  }

  private static int Encode(LrAction action) => action.IsShift ? action.Target + 1 : -(action.Target + 1);

  /// <summary>Row displacement: each row's entries go at its base plus their key, where no other row's entry is.</summary>
  private static (int[] Base, int[] Check, int[] Value) Comb(List<(int Key, int Value)>[] rows) {
    var bases = new int[rows.Length];
    var check = new List<int>();
    var value = new List<int>();
    var firstFree = 0;
    foreach (var row in Enumerable.Range(0, rows.Length).OrderByDescending(index => rows[index].Count).ThenBy(index => index)) {
      var entries = rows[row];
      if (entries.Count == 0)
        continue;

      var low = entries.Min(entry => entry.Key);
      for (var candidate = firstFree - low; ; candidate++) {
        if (!entries.TrueForAll(entry => candidate + entry.Key >= check.Count || check[candidate + entry.Key] < 0))
          continue;

        bases[row] = candidate;
        foreach (var (key, entryValue) in entries) {
          while (check.Count <= candidate + key) {
            check.Add(-1);
            value.Add(0);
          }

          check[candidate + key] = row;
          value[candidate + key] = entryValue;
        }

        break;
      }

      while (firstFree < check.Count && check[firstFree] >= 0)
        firstFree++;
    }

    return (bases, [.. check], [.. value]);
  }

  /// <summary>Writes the generated half of a grammar's parser.</summary>
  /// <param name="automaton">The automaton.</param>
  /// <param name="grammarName">The file name of the grammar, for the header.</param>
  /// <param name="sha256">The SHA-256 of the grammar's text.</param>
  /// <param name="className">The class.</param>
  /// <param name="ns">The namespace.</param>
  /// <exception cref="GrammarException">An action uses a reference the grammar cannot give.</exception>
  public static string Emit(LrAutomaton automaton, string grammarName, string sha256, string className, string? ns) {
    ArgumentNullException.ThrowIfNull(automaton);
    var grammar = automaton.Grammar;
    var packed = Pack(automaton);
    var text = new StringBuilder();
    text.Append("// <auto-generated>\n");
    text.Append(CultureInfo.InvariantCulture, $"// Generated by polypiler-tooling grammar generate from {grammarName}; edit the grammar, not this file.\n");
    text.Append(CultureInfo.InvariantCulture, $"// grammar sha256: {sha256}\n");
    text.Append("// </auto-generated>\n");
    text.Append(CultureInfo.InvariantCulture, $"// {grammar.Type.ToString().ToLowerInvariant()} tables: {automaton.StateCount} states, {grammar.Productions.Count} productions, ");
    text.Append(CultureInfo.InvariantCulture, $"{automaton.Resolved} conflicts resolved by precedence, {automaton.ShiftReduce} shift/reduce and {automaton.ReduceReduce} reduce/reduce left to GLR\n");
    text.Append("#nullable enable\n");
    foreach (var import in grammar.Imports)
      text.Append(import).Append('\n');

    text.Append("using System;\nusing Polypiler.Core.Syntax;\n\n");
    if (ns is not null)
      text.Append(CultureInfo.InvariantCulture, $"namespace {ns};\n\n");

    // A dotted class is nested in the classes before its last dot, so its actions reach their private members.
    var outer = className.Split('.');
    foreach (var name in outer.Take(outer.Length - 1))
      text.Append(CultureInfo.InvariantCulture, $"partial class {name} {{\n\n");

    var simple = outer[outer.Length - 1];
    text.Append(CultureInfo.InvariantCulture, $"partial class {simple} : LrParser {{\n\n");
    text.Append("  /// <summary>The terminals by number, as the lexer callback returns them.</summary>\n");
    text.Append("  internal static class Terminals {\n");
    for (var i = 0; i < grammar.TerminalCount; i++)
      text.Append(CultureInfo.InvariantCulture, $"    public const int {ConstantName(grammar.Symbols[i])} = {i};\n");

    text.Append("  }\n\n");
    text.Append("  /// <summary>The tables of the grammar.</summary>\n");
    text.Append("  private static LrTables ParserTables { get; } = new(\n");
    Array(text, "symbolNames", grammar.Symbols.Select(DisplayName).Select(Literal), "string");
    text.Append(CultureInfo.InvariantCulture, $"    terminalCount: {grammar.TerminalCount},\n");
    Ints(text, "actionBase", packed.ActionBase);
    Ints(text, "actionCheck", packed.ActionCheck);
    Ints(text, "actionValue", packed.ActionValue);
    Ints(text, "defaultReduction", automaton.DefaultReductions);
    Ints(text, "gotoBase", packed.GotoBase);
    Ints(text, "gotoCheck", packed.GotoCheck);
    Ints(text, "gotoValue", packed.GotoValue);
    Ints(text, "defaultGoto", packed.DefaultGoto);
    Ints(text, "ruleLhs", grammar.Productions.Select(production => production.Lhs.Index - grammar.TerminalCount));
    Ints(text, "ruleLength", grammar.Productions.Select(production => production.Rhs.Count));
    var actions = grammar.Productions.Where(production => production.Action is not null).ToList();
    var numbers = actions.Select((production, index) => (production, index)).ToDictionary(pair => pair.production.Index, pair => pair.index);
    Ints(text, "ruleAction", grammar.Productions.Select(production => numbers.GetValueOrDefault(production.Index, -1)));
    Ints(text, "ruleDynamicPrecedence", grammar.Productions.Select(production => production.DynamicPrecedence));
    Ints(text, "conflictStart", packed.ConflictStart);
    Ints(text, "conflictActions", packed.ConflictActions, last: true);
    text.Append("  );\n\n");
    text.Append("  /// <inheritdoc />\n");
    if (actions.Count == 0) {
      text.Append("  protected override object? Reduce(int action, Slot[] stack, int bottom) => null;\n");
    } else {
      // The actions are the arms of one switch, a call fewer per reduction than a method each; the last
      // is the default arm, so the switch has no arm that cannot be reached.
      text.Append("  protected override object? Reduce(int action, Slot[] stack, int bottom) {\n");
      text.Append("    switch (action) {\n");
      foreach (var (production, index) in actions.Select((production, index) => (production, index))) {
        text.Append(CultureInfo.InvariantCulture, $"      // {production} (line {production.Line})\n");
        text.Append(index == actions.Count - 1 ? "      default: {\n" : $"      case {index.ToString(CultureInfo.InvariantCulture)}: {{\n");
        text.Append(CultureInfo.InvariantCulture, $"        {production.Lhs.Type ?? "object"}? yyval = default;\n");
        text.Append("        {").Append(Translate(production)).Append("}\n");
        text.Append("        return yyval;\n");
        text.Append("      }\n");
      }

      text.Append("    }\n");
      text.Append("  }\n");
    }

    text.Append("\n}\n");
    foreach (var _ in outer.Take(outer.Length - 1))
      text.Append("\n}\n");

    return text.ToString();
  }

  /// <summary>The name of a terminal's constant: its own, or <c>Char_</c> and the character's code for a literal.</summary>
  /// <param name="symbol">The terminal.</param>
  public static string ConstantName(LrSymbol symbol) {
    ArgumentNullException.ThrowIfNull(symbol);
    if (symbol.Index == 0)
      return "EndOfInput";

    return symbol.Name[0] == '\'' ? $"Char_{(int)CharOf(symbol.Name):X2}" : symbol.Name;
  }

  private static char CharOf(string name) => name.Length == 3 ? name[1] : name[2] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', var c => c };

  private static string DisplayName(LrSymbol symbol) => symbol.Alias is null ? symbol.Name : symbol.Index == 0 ? symbol.Alias : $"\"{symbol.Alias}\"";

  private static string Literal(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

  private static void Ints(StringBuilder text, string name, IEnumerable<int> values, bool last = false)
    => Array(text, name, values.Select(value => value.ToString(CultureInfo.InvariantCulture)), "int", last);

  private static void Array(StringBuilder text, string name, IEnumerable<string> values, string type, bool last = false) {
    text.Append(CultureInfo.InvariantCulture, $"    {name}: new {type}[] {{");
    var count = 0;
    foreach (var value in values) {
      text.Append(count % 20 == 0 ? "\n      " : " ").Append(value).Append(',');
      count++;
    }

    text.Append(count == 0 ? "}" : "\n    }").Append(last ? "\n" : ",\n");
  }

  /// <summary>
  /// An action's code with its references replaced by reads of the stacks: <c>$$</c> by the result,
  /// <c>$n</c>, <c>$name</c> and <c>$[name]</c> by the value of the symbol, cast to its type, <c>@$</c>
  /// and <c>@n</c> by the location of the reduction and of the symbol. Strings, characters and
  /// comments keep their text, and one still open at the end of the code keeps the rest.
  /// </summary>
  /// <param name="production">The production; its action is the code.</param>
  /// <exception cref="GrammarException">A reference names no symbol of the rule, or is not supported.</exception>
  public static string Translate(LrProduction production) {
    ArgumentNullException.ThrowIfNull(production);
    var symbols = production.Before.Concat(production.Rhs).ToList();
    var aliases = production.BeforeAliases.Concat(production.Aliases).ToList();
    var offset = production.Before.Count;
    var code = production.Action!;
    var text = new StringBuilder(code.Length);
    var at = 0;
    while (at < code.Length) {
      var end = LiteralEnd(code, at);
      if (end > at) {
        text.Append(code, at, end - at);
        at = end;
        continue;
      }

      end = at + 1;
      while (end < code.Length && LiteralEnd(code, end) == end)
        end++;

      text.Append(_references.Replace(code.Substring(at, end - at), Reference));
      at = end;
    }

    return text.ToString();

    string Reference(Match match) {
      if (match.Value == "$<")
        throw new GrammarException($"line {production.Line}: '$<' is not supported: explicit types are left out of the subset");

      var sigil = match.Groups[1].Value;
      if (match.Value.Length == 2 && match.Value[1] == '$')
        return sigil == "$" ? "yyval" : "this.ReductionLocation";

      int position;
      if (match.Groups[2].Success) {
        position = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (position < 1 || position > symbols.Count)
          throw new GrammarException($"line {production.Line}: {sigil}{position} is out of the rule's {symbols.Count} symbols");
      } else {
        var name = match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
        var found = Enumerable.Range(0, symbols.Count).Where(i => aliases[i] == name || aliases[i] is null && symbols[i].Name == name).ToList();
        if (found.Count != 1)
          throw new GrammarException($"line {production.Line}: {sigil}{name} names {(found.Count == 0 ? "no" : "more than one")} symbol of the rule");

        position = found[0] + 1;
      }

      var symbol = symbols[position - 1];
      var index = position - 1 - offset;
      var at = $"bottom{(index < 0 ? " - " : " + ")}{Math.Abs(index)}";
      if (sigil == "@")
        return $"this.LocationAt({at})";

      var read = $"stack[{at}].Value";
      return symbol.Type is null ? read : $"(({symbol.Type}){read}!)";
    }
  }

  /// <summary>
  /// Where a C# string, character literal or comment that starts at <paramref name="at"/> ends, or
  /// <paramref name="at"/> where none starts there: their text keeps its <c>$</c> and <c>@</c> as written.
  /// </summary>
  private static int LiteralEnd(string code, int at) {
    var c = code[at];
    var next = at + 1 < code.Length ? code[at + 1] : '\0';
    if (c == '/' && next is '/' or '*') {
      var close = next == '/' ? code.IndexOf('\n', at) : code.IndexOf("*/", at + 2, StringComparison.Ordinal) + 1;
      return close <= 0 ? code.Length : close + 1;
    }

    var verbatim = c == '@' && next == '"';
    if (!verbatim && c is not ('"' or '\''))
      return at;

    var quote = verbatim ? '"' : c;
    var i = at + (verbatim ? 2 : 1);
    while (i < code.Length) {
      if (code[i] == quote && !(verbatim && i + 1 < code.Length && code[i + 1] == '"'))
        return i + 1;

      i += verbatim && code[i] == '"' || !verbatim && code[i] == '\\' ? 2 : 1;
    }

    return code.Length;
  }

}
