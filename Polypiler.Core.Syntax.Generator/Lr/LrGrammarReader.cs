using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.Syntax.Generator.Lr;

/// <summary>
/// Reads the subset of Bison's grammar file format (the Bison manual, "Bison Grammar Files") an LR
/// grammar of Polypiler is written in: the declarations <c>%token</c>, <c>%type</c>, <c>%left</c>,
/// <c>%right</c>, <c>%nonassoc</c>, <c>%precedence</c>, <c>%start</c>, <c>%expect</c>, <c>%expect-rr</c>,
/// <c>%glr-parser</c>, <c>%define</c> and <c>%code imports</c>; then, after <c>%%</c>, the rules with
/// character literals, string aliases, named references (<c>expr[lhs]</c>), mid-rule actions,
/// <c>%prec</c>, <c>%dprec</c> and <c>%empty</c>. Actions are C#; the reader keeps them as written.
/// Anything else of Bison's format is refused by name, so an unsupported feature never passes silently.
/// </summary>
public static class LrGrammarReader {

  private enum Kind { Identifier, Char, String, Type, Code, Directive, Percents, Colon, Bar, Semicolon, Alias, Number, End }

  private readonly record struct Lexeme(Kind Kind, string Text, int Line);

  /// <summary>The <c>%define</c> keys a grammar may set.</summary>
  public static IReadOnlyList<string> DefineKeys { get; } = ["api.namespace", "api.parser.class", "lr.type"];

  /// <summary>Reads a grammar.</summary>
  /// <param name="text">The text of the <c>.y</c> file.</param>
  /// <exception cref="GrammarException">The text is not a grammar of the subset; the message names the line.</exception>
  public static LrGrammar Read(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return new Reader(Lex(text)).Grammar();
  }

  // ---------------------------------------------------------------------------------------------
  // Lexing

  private static List<Lexeme> Lex(string text) {
    var lexemes = new List<Lexeme>();
    var line = 1;
    var i = 0;
    while (i < text.Length) {
      var c = text[i];
      if (c == '\n') {
        line++;
        i++;
        continue;
      }

      if (char.IsWhiteSpace(c)) {
        i++;
        continue;
      }

      var start = line;
      if (c == '/' && At(text, i + 1) == '/') {
        while (i < text.Length && text[i] != '\n')
          i++;

        continue;
      }

      if (c == '/' && At(text, i + 1) == '*') {
        var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
        if (close < 0)
          throw Problem(start, "unterminated comment");

        line += Count(text, i, close + 2);
        i = close + 2;
        continue;
      }

      if (c == '%') {
        if (At(text, i + 1) == '%') {
          lexemes.Add(new(Kind.Percents, "%%", start));
          i += 2;
          continue;
        }

        if (At(text, i + 1) == '{')
          throw Problem(start, "a prologue '%{ … %}' is not supported: write the code in the hand-written half");

        var end = i + 1;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_'))
          end++;

        if (end == i + 1)
          throw Problem(start, "a '%' that starts no directive");

        lexemes.Add(new(Kind.Directive, text.Substring(i, end - i), start));
        i = end;
        continue;
      }

      if (char.IsAsciiLetter(c) || c == '_') {
        var end = i;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '.' or '-'))
          end++;

        lexemes.Add(new(Kind.Identifier, text.Substring(i, end - i), start));
        i = end;
        continue;
      }

      if (char.IsAsciiDigit(c)) {
        var end = i;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
          end++;

        lexemes.Add(new(Kind.Number, text.Substring(i, end - i), start));
        i = end;
        continue;
      }

      switch (c) {
        case '\'': {
          var end = QuotedEnd(text, i, '\'', start);
          var body = Unescape(text.Substring(i + 1, end - i - 2));
          if (body.Length != 1)
            throw Problem(start, $"the character literal {text.Substring(i, end - i)} is not one character");

          lexemes.Add(new(Kind.Char, body, start));
          i = end;
          continue;
        }

        case '"': {
          var end = QuotedEnd(text, i, '"', start);
          lexemes.Add(new(Kind.String, Unescape(text.Substring(i + 1, end - i - 2)), start));
          i = end;
          continue;
        }

        case '<': {
          var depth = 0;
          var end = i;
          do {
            if (end == text.Length || text[end] == '\n')
              throw Problem(start, "unterminated type tag '<…>'");

            depth += text[end] switch { '<' => 1, '>' => -1, _ => 0 };
            end++;
          } while (depth > 0);

          lexemes.Add(new(Kind.Type, text.Substring(i + 1, end - i - 2).Trim(), start));
          i = end;
          continue;
        }

        case '{': {
          var end = CodeEnd(text, i, start);
          lexemes.Add(new(Kind.Code, text.Substring(i + 1, end - i - 2), start));
          line += Count(text, i, end);
          i = end;
          continue;
        }

        case '[': {
          var end = text.IndexOf(']', i);
          if (end < 0 || !GrammarText.IsIdentifier(text.Substring(i + 1, end - i - 1)))
            throw Problem(start, "a named reference '[name]' needs an identifier and its ']'");

          lexemes.Add(new(Kind.Alias, text.Substring(i + 1, end - i - 1), start));
          i = end + 1;
          continue;
        }

        case ':':
          lexemes.Add(new(Kind.Colon, ":", start));
          i++;
          continue;
        case '|':
          lexemes.Add(new(Kind.Bar, "|", start));
          i++;
          continue;
        case ';':
          lexemes.Add(new(Kind.Semicolon, ";", start));
          i++;
          continue;
      }

      throw Problem(start, $"unexpected character '{c}'");
    }

    lexemes.Add(new(Kind.End, "", line));
    return lexemes;
  }

  private static char At(string text, int i) => i < text.Length ? text[i] : '\0';

  private static int Count(string text, int from, int to) {
    var lines = 0;
    for (var i = from; i < to; i++)
      if (text[i] == '\n')
        lines++;

    return lines;
  }

  private static int QuotedEnd(string text, int i, char quote, int line) {
    var end = i + 1;
    while (true) {
      if (end >= text.Length || text[end] == '\n')
        throw Problem(line, $"unterminated literal {quote}…{quote}");

      if (text[end] == '\\') {
        end += 2;
        continue;
      }

      if (text[end] == quote)
        return end + 1;

      end++;
    }
  }

  private static string Unescape(string body) {
    var text = new StringBuilder(body.Length);
    for (var i = 0; i < body.Length; i++) {
      if (body[i] != '\\') {
        text.Append(body[i]);
        continue;
      }

      // A body never ends in a lone backslash: the backslash would have escaped the closing quote.
      var next = body[++i];
      text.Append(next switch {
        'n' => '\n',
        't' => '\t',
        'r' => '\r',
        '0' => '\0',
        _ => next
      });
    }

    return text.ToString();
  }

  /// <summary>The index after the brace that closes the code at <paramref name="i"/>, C# strings, characters and comments skipped.</summary>
  private static int CodeEnd(string text, int i, int line) {
    var depth = 0;
    var at = i;
    while (at < text.Length) {
      var c = text[at];
      switch (c) {
        case '{':
          depth++;
          break;
        case '}':
          if (--depth == 0)
            return at + 1;

          break;
        case '"' when at > 0 && text[at - 1] == '@': {
          at++;
          while (at < text.Length && !(text[at] == '"' && At(text, at + 1) != '"'))
            at += text[at] == '"' ? 2 : 1;

          break;
        }

        case '"' or '\'': {
          at++;
          while (at < text.Length && text[at] != c && text[at] != '\n')
            at += text[at] == '\\' ? 2 : 1;

          break;
        }

        case '/' when At(text, at + 1) == '/':
          while (at < text.Length && text[at] != '\n')
            at++;

          continue;
        case '/' when At(text, at + 1) == '*': {
          var close = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
          at = close < 0 ? text.Length : close + 1;
          break;
        }
      }

      at++;
    }

    throw Problem(line, "unterminated action '{ … }'");
  }

  private static GrammarException Problem(int line, string message) => new($"line {line}: {message}");

  // ---------------------------------------------------------------------------------------------
  // Parsing

  private sealed class RawItem {

    public string? Name { get; init; }

    public char? Char { get; init; }

    public string? Alias { get; set; }

    public string? Code { get; init; }

    public int Line { get; init; }

  }

  private sealed class RawAlternative {

    public List<RawItem> Items { get; } = [];

    public string? Precedence { get; set; }

    public char? PrecedenceChar { get; set; }

    public int DynamicPrecedence { get; set; }

    public bool Empty { get; set; }

    public int Line { get; init; }

  }

  private sealed class Reader(List<Lexeme> lexemes) {

    private int _at;
    private readonly LrGrammar _grammar = new();
    private readonly Dictionary<string, LrSymbol> _terminals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LrSymbol> _aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _typeLines = new(StringComparer.Ordinal);
    private readonly List<(string Name, int Line, List<RawAlternative> Alternatives)> _rules = [];
    private string? _start;
    private int _startLine;
    private int _level;

    private Lexeme Current => lexemes[this._at];

    private Lexeme Take() => lexemes[this._at++];

    public LrGrammar Grammar() {
      this._grammar.Symbols.Add(new(0, "$end", true) { Alias = "end of file" });
      this._terminals["$end"] = this._grammar.Symbols[0];
      this.Declarations();
      this.Rules();
      return this.Build();
    }

    // ---- declarations ----

    private void Declarations() {
      while (true) {
        var lexeme = this.Take();
        switch (lexeme.Kind) {
          case Kind.Percents:
            return;
          case Kind.End:
            throw Problem(lexeme.Line, "the grammar has no '%%' and no rules");
          case Kind.Directive:
            this.Directive(lexeme);
            break;
          default:
            throw Problem(lexeme.Line, $"'{lexeme.Text}' outside a declaration");
        }
      }
    }

    private bool AtArgument => this.Current.Kind is not (Kind.Directive or Kind.Percents or Kind.End);

    private void Directive(Lexeme directive) {
      switch (directive.Text) {
        case "%token":
          this.TokenDeclaration(directive);
          return;
        case "%left" or "%right" or "%nonassoc" or "%precedence":
          this.PrecedenceDeclaration(directive);
          return;
        case "%type":
          this.TypeDeclaration(directive);
          return;
        case "%start": {
          var name = this.Take();
          if (name.Kind != Kind.Identifier)
            throw Problem(directive.Line, "%start needs a nonterminal");

          if (this._start is not null)
            throw Problem(directive.Line, "%start is given twice");

          this._start = name.Text;
          this._startLine = name.Line;
          return;
        }

        case "%expect" or "%expect-rr": {
          var count = this.Take();
          if (count.Kind != Kind.Number)
            throw Problem(directive.Line, $"{directive.Text} needs a count");

          var value = int.Parse(count.Text, CultureInfo.InvariantCulture);
          if (directive.Text == "%expect")
            this._grammar.ExpectedShiftReduce = value;
          else
            this._grammar.ExpectedReduceReduce = value;

          return;
        }

        case "%glr-parser":
          this._grammar.Glr = true;
          return;
        case "%define":
          this.Define(directive);
          return;
        case "%code": {
          var qualifier = this.Take();
          var code = this.Take();
          if (qualifier is not { Kind: Kind.Identifier, Text: "imports" } || code.Kind != Kind.Code)
            throw Problem(directive.Line, "only '%code imports { … }' is supported");

          this._grammar.Imports.Add(code.Text.Trim());
          return;
        }

        default:
          throw Problem(directive.Line, $"the directive {directive.Text} is not supported");
      }
    }

    private void Define(Lexeme directive) {
      var key = this.Take();
      if (key.Kind != Kind.Identifier)
        throw Problem(directive.Line, "%define needs a key");

      if (!DefineKeys.Contains(key.Text))
        throw Problem(directive.Line, $"%define {key.Text} is not supported: one of {string.Join(", ", DefineKeys)}");

      var value = this.Take();
      if (value.Kind is not (Kind.Code or Kind.String or Kind.Identifier))
        throw Problem(directive.Line, $"%define {key.Text} needs a value");

      var text = value.Text.Trim();
      if (!this._grammar.Defines.TryAdd(key.Text, text))
        throw Problem(directive.Line, $"%define {key.Text} is given twice");

      if (key.Text == "lr.type")
        this._grammar.Type = text switch {
          "lalr" => LrType.Lalr,
          "pager" => LrType.Pager,
          "canonical-lr" => LrType.Canonical,
          _ => throw Problem(directive.Line, $"lr.type '{text}' is not lalr, pager or canonical-lr")
        };
    }

    private string? OptionalType() => this.Current.Kind == Kind.Type ? this.Take().Text : null;

    private void TokenDeclaration(Lexeme directive) {
      var type = this.OptionalType();
      var any = false;
      while (this.AtArgument) {
        var lexeme = this.Take();
        if (lexeme.Kind == Kind.Type) {
          type = lexeme.Text;
          continue;
        }

        if (lexeme.Kind is not (Kind.Identifier or Kind.Char))
          throw Problem(lexeme.Line, $"%token declares names, not '{lexeme.Text}'");

        var symbol = this.Terminal(lexeme);
        if (type is not null)
          symbol.Type = type;

        if (this.Current.Kind == Kind.String) {
          var alias = this.Take();
          if (!this._aliases.TryAdd(alias.Text, symbol))
            throw Problem(alias.Line, $"the alias \"{alias.Text}\" is given twice");

          symbol.Alias = alias.Text;
        }

        any = true;
      }

      if (!any)
        throw Problem(directive.Line, "%token declares nothing");
    }

    private void PrecedenceDeclaration(Lexeme directive) {
      var associativity = directive.Text switch {
        "%left" => LrAssociativity.Left,
        "%right" => LrAssociativity.Right,
        "%nonassoc" => LrAssociativity.NonAssoc,
        _ => LrAssociativity.Precedence
      };
      var type = this.OptionalType();
      this._level++;
      var any = false;
      while (this.AtArgument) {
        var lexeme = this.Take();
        if (lexeme.Kind == Kind.Type) {
          type = lexeme.Text;
          continue;
        }

        LrSymbol symbol;
        if (lexeme.Kind == Kind.String)
          symbol = this._aliases.TryGetValue(lexeme.Text, out var aliased) ? aliased : throw Problem(lexeme.Line, $"the alias \"{lexeme.Text}\" names no token");
        else if (lexeme.Kind is Kind.Identifier or Kind.Char)
          symbol = this.Terminal(lexeme);
        else
          throw Problem(lexeme.Line, $"{directive.Text} declares tokens, not '{lexeme.Text}'");

        if (symbol.Precedence != 0)
          throw Problem(lexeme.Line, $"the precedence of {symbol.Name} is given twice");

        symbol.Precedence = this._level;
        symbol.Associativity = associativity;
        if (type is not null)
          symbol.Type = type;

        any = true;
      }

      if (!any)
        throw Problem(directive.Line, $"{directive.Text} declares nothing");
    }

    private void TypeDeclaration(Lexeme directive) {
      var type = this.OptionalType() ?? throw Problem(directive.Line, "%type needs a <type>");
      var any = false;
      while (this.AtArgument) {
        var lexeme = this.Take();
        if (lexeme.Kind == Kind.Type) {
          type = lexeme.Text;
          continue;
        }

        if (lexeme.Kind == Kind.Char) {
          this.Terminal(lexeme).Type = type;
        } else if (lexeme.Kind == Kind.Identifier) {
          if (!this._types.TryAdd(lexeme.Text, type))
            throw Problem(lexeme.Line, $"the type of {lexeme.Text} is given twice");

          this._typeLines[lexeme.Text] = lexeme.Line;
        } else {
          throw Problem(lexeme.Line, $"%type names symbols, not '{lexeme.Text}'");
        }

        any = true;
      }

      if (!any)
        throw Problem(directive.Line, "%type names nothing");
    }

    private LrSymbol Terminal(Lexeme lexeme) {
      var name = lexeme.Kind == Kind.Char ? CharName(lexeme.Text[0]) : lexeme.Text;
      if (this._terminals.TryGetValue(name, out var existing))
        return existing;

      var symbol = new LrSymbol(this._grammar.Symbols.Count, name, true) { Line = lexeme.Line };
      this._grammar.Symbols.Add(symbol);
      this._terminals[name] = symbol;
      return symbol;
    }

    private static string CharName(char c) => c switch {
      '\\' => "'\\\\'",
      '\'' => "'\\''",
      '\n' => "'\\n'",
      '\t' => "'\\t'",
      '\r' => "'\\r'",
      '\0' => "'\\0'",
      _ => $"'{c}'"
    };

    // ---- rules ----

    private void Rules() {
      while (true) {
        var lexeme = this.Take();
        switch (lexeme.Kind) {
          case Kind.End:
            if (this._rules.Count == 0)
              throw Problem(lexeme.Line, "the grammar has no rules");

            return;
          case Kind.Percents:
            if (this.Current.Kind != Kind.End)
              throw Problem(lexeme.Line, "an epilogue after the second '%%' is not supported: write the code in the hand-written half");

            continue;
          case Kind.Identifier when this.Current.Kind == Kind.Colon:
            this.Take();
            this.Rule(lexeme);
            break;
          default:
            throw Problem(lexeme.Line, $"a rule must start with 'name:', not '{lexeme.Text}'");
        }
      }
    }

    private void Rule(Lexeme name) {
      if (this._terminals.ContainsKey(name.Text))
        throw Problem(name.Line, $"the token {name.Text} cannot have rules");

      var alternatives = new List<RawAlternative>();
      var index = this._rules.FindIndex(rule => rule.Name == name.Text);
      if (index >= 0)
        alternatives = this._rules[index].Alternatives;
      else
        this._rules.Add((name.Text, name.Line, alternatives));

      var alternative = new RawAlternative { Line = name.Line };
      alternatives.Add(alternative);
      while (true) {
        var lexeme = this.Current;
        switch (lexeme.Kind) {
          case Kind.Semicolon:
            this.Take();
            return;
          case Kind.End or Kind.Percents:
            return;
          case Kind.Identifier when this.Next(1).Kind == Kind.Colon:
            return;
          case Kind.Bar:
            this.Take();
            alternative = new RawAlternative { Line = lexeme.Line };
            alternatives.Add(alternative);
            continue;
        }

        this.Take();
        switch (lexeme.Kind) {
          case Kind.Identifier:
            alternative.Items.Add(new RawItem { Name = lexeme.Text, Line = lexeme.Line });
            break;
          case Kind.Char:
            this.Terminal(lexeme);
            alternative.Items.Add(new RawItem { Char = lexeme.Text[0], Line = lexeme.Line });
            break;
          case Kind.String:
            alternative.Items.Add(new RawItem {
              Name = this._aliases.TryGetValue(lexeme.Text, out var aliased) ? aliased.Name : throw Problem(lexeme.Line, $"the alias \"{lexeme.Text}\" names no token"),
              Line = lexeme.Line
            });
            break;
          case Kind.Code:
            alternative.Items.Add(new RawItem { Code = lexeme.Text, Line = lexeme.Line });
            break;
          case Kind.Alias:
            if (alternative.Items.Count == 0 || alternative.Items[alternative.Items.Count - 1].Alias is not null)
              throw Problem(lexeme.Line, $"the reference [{lexeme.Text}] names no symbol");

            alternative.Items[alternative.Items.Count - 1].Alias = lexeme.Text;
            break;
          case Kind.Directive:
            this.RuleDirective(alternative, lexeme);
            break;
          default:
            throw Problem(lexeme.Line, $"'{lexeme.Text}' inside a rule");
        }
      }
    }

    private Lexeme Next(int ahead) => lexemes[Math.Min(this._at + ahead, lexemes.Count - 1)];

    private void RuleDirective(RawAlternative alternative, Lexeme directive) {
      switch (directive.Text) {
        case "%empty":
          alternative.Empty = true;
          return;
        case "%prec": {
          var symbol = this.Take();
          if (symbol.Kind == Kind.Identifier) {
            alternative.Precedence = symbol.Text;
          } else if (symbol.Kind == Kind.Char) {
            this.Terminal(symbol);
            alternative.PrecedenceChar = symbol.Text[0];
          } else {
            throw Problem(directive.Line, "%prec needs a token");
          }

          return;
        }

        case "%dprec": {
          var count = this.Take();
          if (count.Kind != Kind.Number)
            throw Problem(directive.Line, "%dprec needs a number");

          alternative.DynamicPrecedence = int.Parse(count.Text, CultureInfo.InvariantCulture);
          return;
        }

        default:
          throw Problem(directive.Line, $"{directive.Text} inside a rule is not supported");
      }
    }

    // ---- symbols and productions ----

    private LrGrammar Build() {
      var grammar = this._grammar;
      grammar.TerminalCount = grammar.Symbols.Count;
      var nonterminals = new Dictionary<string, LrSymbol>(StringComparer.Ordinal);
      var accept = new LrSymbol(grammar.Symbols.Count, "$accept", false);
      grammar.Symbols.Add(accept);
      foreach (var (name, line, _) in this._rules) {
        var symbol = new LrSymbol(grammar.Symbols.Count, name, false) { Line = line, Type = this._types.GetValueOrDefault(name) };
        grammar.Symbols.Add(symbol);
        nonterminals[name] = symbol;
      }

      foreach (var (name, line) in this._typeLines)
        if (!nonterminals.ContainsKey(name) && !this._terminals.ContainsKey(name))
          throw Problem(line, $"%type names {name}, which has no rules and is no token");
        else if (this._terminals.TryGetValue(name, out var terminal))
          terminal.Type = this._types[name];

      var startName = this._start ?? this._rules[0].Name;
      grammar.Start = nonterminals.TryGetValue(startName, out var start) ? start : throw Problem(this._startLine, $"the start symbol {startName} has no rules");
      grammar.Productions.Add(new(0, accept, [start, grammar.Symbols[0]], 0));
      var midRules = 0;
      foreach (var (name, _, alternatives) in this._rules) {
        var lhs = nonterminals[name];
        foreach (var alternative in alternatives) {
          var rhs = new List<LrSymbol>();
          var aliases = new List<string?>();
          string? action = null;
          for (var i = 0; i < alternative.Items.Count; i++) {
            var item = alternative.Items[i];
            if (item.Code is not null && i == alternative.Items.Count - 1) {
              if (item.Alias is not null)
                throw Problem(item.Line, $"the final action cannot be named [{item.Alias}]");

              action = item.Code;
              continue;
            }

            if (item.Code is not null) {
              var mid = new LrSymbol(grammar.Symbols.Count, $"$@{++midRules}", false) { Line = item.Line };
              grammar.Symbols.Add(mid);
              grammar.Productions.Add(new(grammar.Productions.Count, mid, [], item.Line) {
                Action = item.Code,
                Before = [.. rhs],
                BeforeAliases = [.. aliases]
              });
              rhs.Add(mid);
              aliases.Add(item.Alias);
              continue;
            }

            rhs.Add(this.Resolve(item.Name, item.Char, nonterminals, item.Line));
            aliases.Add(item.Alias);
          }

          if (alternative.Empty && rhs.Count > 0)
            throw Problem(alternative.Line, $"%empty in a rule of {name} that is not empty");

          var precedence = alternative.Precedence is not null || alternative.PrecedenceChar is not null
            ? this.Resolve(alternative.Precedence, alternative.PrecedenceChar, nonterminals, alternative.Line)
            : rhs.LastOrDefault(symbol => symbol.IsTerminal);
          if (precedence is { IsTerminal: false })
            throw Problem(alternative.Line, $"%prec {precedence.Name} names no token");

          grammar.Productions.Add(new(grammar.Productions.Count, lhs, rhs, alternative.Line) {
            Action = action,
            Aliases = aliases,
            PrecedenceSymbol = precedence,
            DynamicPrecedence = alternative.DynamicPrecedence
          });
        }
      }

      return grammar;
    }

    private LrSymbol Resolve(string? name, char? c, Dictionary<string, LrSymbol> nonterminals, int line) {
      if (c is { } literal)
        return this._terminals[CharName(literal)];

      if (nonterminals.TryGetValue(name!, out var nonterminal))
        return nonterminal;

      return this._terminals.TryGetValue(name!, out var terminal)
        ? terminal
        : throw Problem(line, $"the symbol {name} is no token and has no rules");
    }

  }

}
