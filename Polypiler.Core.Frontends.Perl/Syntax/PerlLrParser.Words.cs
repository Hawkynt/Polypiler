using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

internal sealed partial class PerlLrParser {

  private bool IsKnownSub(string name) => this._subs.ContainsKey(this.Qualify(name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name));

  private KnownSub? FindSub(string name) {
    var qualified = this.Qualify(name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name);
    if (this._subs.TryGetValue(qualified, out var known))
      return known;
    if (!name.Contains("::", StringComparison.Ordinal))
      return null;
    var split = qualified.LastIndexOf("::", StringComparison.Ordinal);
    var module = qualified[..split];
    if (!this._usedModules.Contains(module))
      return null;
    var shortName = qualified[(split + 2)..];
    if (PerlPragmas.ExportedPrototype(module, shortName) is { } prototype)
      return new KnownSub(prototype, true);
    return PerlPragmas.DefaultExports(module) is { } exports && System.Linq.Enumerable.Contains(exports, shortName) ? new KnownSub(null, true) : null;
  }

  /// <summary>Whether a builtin is a keyword where it stands: feature keywords only with their feature.</summary>
  private bool IsActiveBuiltin(string name, bool core) {
    if (core)
      return true;
    return !PerlWordSets.FeatureKeywords.TryGetValue(name, out var feature) || this.Feature(feature);
  }

  // ---- declarations ----

  private PerlVariable DeclareVariable(PerlToken token, PerlDeclarator kind) {
    if (token.Kind == PerlTokenKind.Cast && token.Text == "\\")
      throw new PerlUnsupportedException("declared references", token.Line);
    if (token.Kind != PerlTokenKind.Variable || token.Sigil is not ('$' or '@' or '%'))
      throw this.Unexpected(token, "a variable to declare");
    if (!IsLexicalName(token.Text) && !(kind == PerlDeclarator.Our && token.Text.Length > 0))
      throw this.Error($"Can't use global {token.Sigil}{token.Text} in \"{kind.ToString().ToLowerInvariant()}\"", token.Line);
    var lexical = this.Declare(token.Sigil, token.Text, kind);
    return new PerlVariable(token.Sigil, token.Text, lexical) { Line = token.Line };
  }

  // ---- builtins ----

  private void SkipEmptyParens() {
    if (this._lexer.At(this._lexer.SkipSpace(this._lexer.Position)) == '(' && this._lexer.At(this._lexer.SkipSpace(this._lexer.SkipSpace(this._lexer.Position) + 1)) == ')') {
      this.NextTerm();
      this.NextTerm();
    }
  }

  /// <summary>
  /// Refuses a comma after the word that follows <c>print</c>, <c>printf</c>, <c>say</c> or <c>sort</c> (perl's
  /// <c>checkcomma</c>): such a word is a filehandle or a sort sub unless it is a keyword or a known sub.
  /// </summary>
  private void CheckCommaAfterWord(string what, int line) {
    var start = this._lexer.SkipSpace(this._lexer.Position);
    if (this._lexer.At(start) == '(')
      start = this._lexer.SkipSpace(start + 1);
    if (!PerlLexer.IsIdentifierStart(this._lexer.At(start), this._scope.Utf8))
      return;
    var end = start;
    while (PerlLexer.IsWordChar(this._lexer.At(end), this._scope.Utf8))
      ++end;
    if (this._lexer.At(this._lexer.SkipSpace(end)) != ',')
      return;
    var word = this._lexer.Text.Value[start..end];
    if (!PerlBuiltins.IsBuiltin(word) && !_statementKeywords.Contains(word) && !this.IsKnownSub(word))
      throw this.Error($"No comma allowed after {what}", line);
  }

  private bool IsHandleWord(PerlToken token) {
    if (PerlBuiltins.IsBuiltin(token.Text) && this.IsActiveBuiltin(token.Text, false) || this.IsKnownSub(token.Text) || token.Text.StartsWith("CORE::", StringComparison.Ordinal))
      return false;
    var after = this._lexer.SkipSpace(token.End);
    var c = this._lexer.At(after);
    if (c is ';' or ')' or '\0' or '}')
      return IsUpperIdentifier(token.Text);
    if ("(,=.?:[{".Contains(c) || c == '-' && this._lexer.At(after + 1) == '>')
      return false;
    if (after == token.End)
      return false;
    return "\"'`$@\\<-+%&".Contains(c) || char.IsAsciiLetterOrDigit(c) || c == '_';
  }

  private static bool IsUpperIdentifier(string text) {
    foreach (var c in text)
      if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '_' or ':'))
        return false;
    return true;
  }

  private bool IsHandleVariable(PerlToken token) {
    if (!IsLexicalName(token.Text) && !char.IsAsciiLetter(token.Text[0]) && token.Text[0] != '_')
      return false;
    var end = token.End;
    var after = this._lexer.SkipSpace(end);
    if (after == end)
      return false;
    var c = this._lexer.At(after);
    var c1 = this._lexer.At(after + 1);
    if (c is '"' or '\'' or '`' or '$' or '@' or '\\' or '(')
      return true;
    if (char.IsAsciiDigit(c))
      return true;
    if (c == '<')
      return c1 == '<' ? PerlLexer.IsIdentifierStart(this._lexer.At(after + 2), false) || "\"'~".Contains(this._lexer.At(after + 2)) : c1 is '$' or '>' || PerlLexer.IsIdentifierStart(c1, false);
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8)) {
      var wordEnd = this._lexer.ScanIdentifier(after);
      var word = this._lexer.Text.Value[after..wordEnd];
      return !PerlWordSets.IsOperatorWord(word, true);
    }
    return false;
  }

  private bool StartsTermAfter(int position) {
    var after = this._lexer.SkipSpace(position);
    if (after == position)
      return false;
    var c = this._lexer.At(after);
    return "$@(%\"'".Contains(c) || char.IsAsciiDigit(c) || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !(c == 'x' && !PerlLexer.IsWordChar(this._lexer.At(after + 1)));
  }

  // ---- user subs and barewords ----

  /// <summary>
  /// Whether <c>word $var</c> can only be an indirect method call: the variable is followed by a
  /// parenthesized list or a term, which no call of a sub <c>word</c> could take.
  /// </summary>
  private bool IndirectInvocant(PerlToken variable) {
    var after = this._lexer.SkipSpace(variable.End);
    if (after == variable.End)
      return false;
    var c = this._lexer.At(after);
    if (c is '(' or '"' or '\'' or '$' or '@' || char.IsAsciiDigit(c))
      return true;
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8)) {
      var end = this._lexer.ScanIdentifier(after);
      return !PerlWordSets.IsOperatorWord(this._lexer.Text.Value[after..end], true);
    }
    return false;
  }

  private bool IndirectClass(PerlToken token) {
    var text = token.Text;
    if (PerlBuiltins.IsBuiltin(text) || this.IsKnownSub(text) || _statementKeywords.Contains(text) || text is "isa")
      return false;
    var after = this._lexer.SkipSpace(token.End);
    var c = this._lexer.At(after);
    if (c is '(' or ';' or ')' or ',' or '}' or '\0')
      return true;
    return after > token.End && ("$@\"'".Contains(c) || char.IsAsciiDigit(c) || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !this.IsOperatorAfterBareword(c, after));
  }

  /// <summary>Whether what follows a bareword is an operator perl would read as one after a word it does not know as a sub.</summary>
  private bool IsOperatorAfterBareword(char c, int at) {
    var c1 = this._lexer.At(at + 1);
    switch (c) {
      case '\0' or ';' or ')' or ']' or '}' or ',' or ':' or '=' or '.' or '|' or '^' or '>' or '?':
        return true;
      case '!' when c1 is '=' or '~':
        return true;
      case '~' when c1 == '~':
        return true;
      case '<' when c1 is '=' or '<' && !"\"'~".Contains(this._lexer.At(at + 2)) && !PerlLexer.IsIdentifierStart(this._lexer.At(at + 2), false):
        return true;
      case '&' when c1 == '&':
        return true;
      case '*' when c1 == '*':
        return true;
      case '|' or '/' when c1 == c:
        return true;
    }
    if (PerlLexer.IsIdentifierStart(c, false)) {
      var end = this._lexer.ScanIdentifier(at);
      var word = this._lexer.Text.Value[at..end];
      return PerlWordSets.IsOperatorWord(word, this.Feature("isa"));
    }
    return false;
  }

  /// <summary>
  /// Whether the <c>{</c> before <paramref name="after"/> opens an anonymous hash rather than a block,
  /// guessed as perl guesses (perlfunc, map; perlref): an empty pair of braces is a hash after
  /// <c>map</c> and a block at a statement; a first word or string followed by <c>=&gt;</c>, or by a
  /// comma unless the word is lower case, makes a hash.
  /// </summary>
  private bool LooksLikeAnonHash(int after, bool statement) {
    var at = this._lexer.SkipSpace(after);
    var c = this._lexer.At(at);
    if (c == '}')
      return !statement;
    var first = c;
    var t = at;
    var quoted = false;
    if (c is '\'' or '"' or '`') {
      ++t;
      while (t < this._lexer.End && this._lexer.At(t) != c) {
        if (this._lexer.At(t) == '\\')
          ++t;
        ++t;
      }
      ++t;
      quoted = true;
    } else if (c == 'q' && !PerlLexer.IsWordChar(this._lexer.At(t + 1)) || c == 'q' && this._lexer.At(t + 1) is 'q' && !PerlLexer.IsWordChar(this._lexer.At(t + 2))) {
      var open = this._lexer.SkipSpace(t + (this._lexer.At(t + 1) == 'q' ? 2 : 1));
      if (!"=,\0}".Contains(this._lexer.At(open))) {
        try {
          var (_, end) = this._lexer.ScanDelimited(open);
          t = end;
          quoted = true;
        } catch (PerlSyntaxException) {
          return false;
        }
      }
    }
    if (!quoted) {
      if (!PerlLexer.IsWordChar(c, this._scope.Utf8))
        return false;
      while (PerlLexer.IsWordChar(this._lexer.At(t), this._scope.Utf8))
        ++t;
    }
    t = this._lexer.SkipSpace(t);
    var next = this._lexer.At(t);
    if (next == '=' && this._lexer.At(t + 1) == '>')
      return true;
    return next == ',' && (quoted || !char.IsAsciiLetterLower(first));
  }

}
