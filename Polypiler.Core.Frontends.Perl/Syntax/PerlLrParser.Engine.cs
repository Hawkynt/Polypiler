using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The LR reading of Perl (#1676): the tables of <c>perl.y</c> drive the parse, the shared lexer reads the
/// tokens, and this parser's scopes, declarations, pragmas and known subs stay where they are. What toke.c
/// decides in perl - a term or an operator, a block or a hash, what a word is - is decided here on the
/// token as it is read; the tree is the frontend's (<see cref="PerlGrammarParser"/>).
/// </summary>
internal sealed partial class PerlLrParser {

  /// <summary>Parses a file into its tree and the constants its <c>use constant</c> and constant subs declare.</summary>
  /// <exception cref="PerlSyntaxException">The file is not valid Perl.</exception>
  /// <exception cref="PerlUnsupportedException">The file uses a construct the parser does not decide.</exception>
  public static (PerlDocument Document, IReadOnlyDictionary<string, PerlExpr?> Constants) ParseWithConstants(string file, string source) {
    RefuseSwitches(source);
    var parser = new PerlLrParser(file, source);
    var statements = new LrEngine(parser, LrEngine.Terminals.GRAMPROG).Program();
    return (new PerlDocument(statements, parser._unit) { Line = 1, Subs = parser._defined }, parser.Constants);
  }

  /// <summary>A word the lexer classified: a call, an operator or a declaration, with what its reduction needs.</summary>
  private sealed record Word(string Name, int Line) {

    /// <summary>The invocant of an indirect method call by a class name.</summary>
    public PerlExpr? Invocant { get; init; }

    /// <summary>The variable that holds the invocant of an indirect call, or the method of <c>-&gt;$name</c>: looked up where the call reduces.</summary>
    public PerlToken? Variable { get; init; }

    /// <summary>Whether the call is of a builtin.</summary>
    public bool Builtin { get; init; }

    /// <summary>Whether a call in parentheses records them: <c>do</c>, <c>eval</c> and <c>require</c> do not.</summary>
    public bool MarksParentheses { get; init; } = true;

    /// <summary>Whether a <c>use</c> is a <c>no</c>.</summary>
    public bool No { get; init; }

  }

  /// <summary>What a statement takes from where it starts: its package, <c>use integer</c>, its line.</summary>
  private sealed record Begun(string Package, bool Integer, int Line);

  /// <summary>The variables of a <c>foreach</c>, their declarator, the line of the first.</summary>
  private sealed record Loop(List<PerlVariable> Variables, PerlDeclarator? Declarator, int Line);

  /// <summary>The arguments of <c>sort</c>, <c>map</c>, <c>print</c> and their kin: a block or a handle, then a list.</summary>
  private sealed record SortArguments(PerlBlock? Block, PerlExpr? Handle, List<PerlExpr> Arguments);

  /// <summary>
  /// A term the lexer read whose lookups or declarations wait for its reduction: the lexer reads a token
  /// ahead, and the reductions that close a scope run after that token is read.
  /// </summary>
  private sealed record Deferred(Func<PerlExpr> Build);

  /// <summary>A sub being read: its unit, its scope, what its head declared.</summary>
  private sealed class SubFrame(string name, bool named, int line, PerlUnit saved) {

    public string Name { get; } = name;

    public bool Named { get; } = named;

    public int Line { get; } = line;

    public PerlUnit Saved { get; } = saved;

    public PerlUnit Unit { get; } = new(name, saved);

    public List<string> Attributes { get; } = [];

    public string? Prototype { get; set; }

    public List<PerlParameter>? Signature { get; set; }

  }

  private sealed partial class LrEngine : LrParser, IQuoteHost {

    private static readonly Dictionary<string, int> _symbols = Symbols();

    private readonly PerlLrParser _host;
    private readonly Queue<(int Terminal, object? Value, int Line)> _queue = new();
    private readonly Stack<SubFrame> _subs = new();
    private readonly Stack<PerlUnit> _units = new();
    private int _start;
    private PerlToken? _token;
    private int _last = -1;
    private int _beforeLast = -1;
    private bool _insertedSemicolon;
    private (string Name, bool Named)? _pendingSub;
    private bool _signatureNext;
    private int _signatureDepth;
    private bool _parameterNext;
    private bool _parenthesized;
    private readonly Stack<int> _listBlocks = new();
    private int _braces;
    private bool _blockClosed;

    /// <summary>Starts a parse of the host's lexer at a start token: <c>GRAMPROG</c> or <c>GRAMEXPR</c>.</summary>
    public LrEngine(PerlLrParser host, int start) : base(ParserTables) {
      this._host = host;
      this._start = start;
    }

    /// <summary>The statements a <c>GRAMPROG</c> parse read.</summary>
    public List<PerlStatement> Statements { get; private set; } = [];

    private PerlLexer Lexer => this._host._lexer;

    /// <summary>Parses statements to the end of the text.</summary>
    public List<PerlStatement> Program() {
      this.Parse();
      return this.Statements;
    }

    /// <summary>Parses one expression to the end of the text.</summary>
    public PerlExpr Expression() => (PerlExpr)this.Parse()!;

    // ---- the lexer: perl's toke.c, by the frontend parser's rules ----

    protected override int Lex(int state, out object? value) {
      var terminal = this.Read(state, out value);
      this.Follow(terminal);
      this.FollowBlocks(terminal);
      this._beforeLast = this._last;
      this._last = terminal;
      return terminal;
    }

    /// <summary>
    /// Follows the braces, to refuse a comma after the block of <c>map</c>, <c>grep</c> or <c>sort</c> as
    /// the frontend's parser does: the grammar would read <c>map { … } , …</c> as a list whose first item is the call.
    /// </summary>
    private void FollowBlocks(int terminal) {
      var closed = this._blockClosed;
      this._blockClosed = false;
      switch (terminal) {
        case Terminals.LBRACE when this._last is Terminals.MAPOP or Terminals.SORTOP
          || this._last == Terminals.LPAREN && this._beforeLast is Terminals.MAPPAREN or Terminals.SORTPAREN:
          this._listBlocks.Push(this._braces++);
          break;
        case Terminals.LBRACE or Terminals.HASHBRACK or Terminals.SUBBRACE:
          ++this._braces;
          break;
        case Terminals.RBRACE:
          --this._braces;
          if (this._listBlocks.Count > 0 && this._listBlocks.Peek() == this._braces) {
            this._listBlocks.Pop();
            this._blockClosed = true;
          }

          break;
        case Terminals.COMMA when closed:
          throw this._host.Unexpected(this._token!, "the list after the block");
      }
    }

    /// <summary>Follows a signature's parentheses, where a sigil alone is a placeholder parameter.</summary>
    private void Follow(int terminal) {
      if (this._signatureNext) {
        this._signatureNext = false;
        this._signatureDepth = 1;
        this._parameterNext = true;
        return;
      }

      if (this._signatureDepth == 0)
        return;

      this._parameterNext = false;
      switch (terminal) {
        case Terminals.LPAREN or Terminals.LBRACKET or Terminals.LBRACE or Terminals.HASHBRACK or Terminals.SUBBRACE:
          ++this._signatureDepth;
          break;
        case Terminals.RPAREN or Terminals.RBRACKET or Terminals.RBRACE:
          --this._signatureDepth;
          break;
        case Terminals.COMMA when this._signatureDepth == 1:
          this._parameterNext = true;
          break;
      }
    }

    private void Queue(int terminal, object? value, int line) => this._queue.Enqueue((terminal, value, line));

    private int Read(int state, out object? value) {
      if (this._queue.Count > 0) {
        var (queued, queuedValue, line) = this._queue.Dequeue();
        value = queuedValue;
        this.TokenLocation = line;
        return queued;
      }

      if (this._start > 0) {
        var start = this._start;
        this._start = 0;
        value = null;
        this.TokenLocation = this.Lexer.Line;
        return start;
      }

      if (this._parameterNext) {
        while (this.Lexer.At(this.Lexer.SkipSpace(this.Lexer.Position)) == ',' && this._last == Terminals.COMMA)
          this.Lexer.Position = this.Lexer.SkipSpace(this.Lexer.Position) + 1;
      }

      if (this._parameterNext && this.Placeholder(out value) is var placeholder and > 0)
        return placeholder;

      var term = this.Accepts(state, Terminals.THING) || this.Accepts(state, Terminals.SCALAR);
      var token = this.Lexer.Peek(term);
      this._token = token;
      this.TokenLocation = token.Line;
      value = token;
      if (token.Kind == PerlTokenKind.End || token.Is("}")) {
        var closing = token.Kind == PerlTokenKind.End ? Terminals.EndOfInput : Terminals.RBRACE;
        if (!this._insertedSemicolon && !this.Shifts(closing) && this.Shifts(Terminals.SEMI)) {
          this._insertedSemicolon = true;
          return Terminals.SEMI;
        }

        this._insertedSemicolon = false;
        if (closing == Terminals.RBRACE)
          this.Lexer.Next(term);

        return closing;
      }

      this._insertedSemicolon = false;
      switch (token.Kind) {
        case PerlTokenKind.Variable:
          this.Lexer.Next(term);
          return this.Variable(token);
        case PerlTokenKind.Cast:
          this.Lexer.Next(term);
          return Terminals.CAST;
        case PerlTokenKind.Number:
          this.Lexer.Next(term);
          value = new PerlNumber(token.Number) { Line = token.Line };
          return Terminals.THING;
        case PerlTokenKind.Version:
          this.Lexer.Next(term);
          value = new PerlString(VersionString(token.Text)) { Line = token.Line };
          return Terminals.THING;
        case PerlTokenKind.ReadLine:
          this.Lexer.Next(term);
          value = new PerlReadLine(token.Text, false) { Line = token.Line };
          return Terminals.THING;
        case PerlTokenKind.FileTest:
          this.Lexer.Next(term);
          return this.FileTest(token, out value);
        case PerlTokenKind.Word:
          return term ? this.TermWord(state, token, out value) : this.OperatorWord(token);
        case PerlTokenKind.Operator:
          return this.Symbol(state, token, term, out value);
        default: {
          var quoted = this.Lexer.Next(term);
          value = quoted;
          return quoted.Kind == PerlTokenKind.Quote && quoted.Keyword == "qw" ? Terminals.QWLIST : Terminals.QUOTE;
        }
      }
    }

    /// <summary>A sigil alone in a signature, before <c>,</c>, <c>)</c> or <c>=</c>: an unnamed parameter.</summary>
    private int Placeholder(out object? value) {
      value = null;
      var at = this.Lexer.SkipSpace(this.Lexer.Position);
      var sigil = this.Lexer.At(at);
      var follow = this.Lexer.At(this.Lexer.SkipSpace(at + 1));
      if (sigil is not ('$' or '@' or '%') || follow is not (',' or ')' or '='))
        return 0;

      this.Lexer.Position = at + 1;
      var token = new PerlToken(PerlTokenKind.Variable, "", at, at + 1, this.Lexer.LineAt(at)) { Sigil = sigil };
      this._token = token;
      this.TokenLocation = token.Line;
      value = token;
      return sigil == '$' ? Terminals.SCALAR : sigil == '@' ? Terminals.ARRAY : Terminals.HASH;
    }

    private int Variable(PerlToken token) {
      switch (token.Sigil) {
        case '$':
          return Terminals.SCALAR;
        case '@':
          return Terminals.ARRAY;
        case '%': {
          var next = this.Lexer.Peek(term: false);
          return (next.Is("[") || next.Is("{")) && !next.SpaceBefore ? Terminals.KVHASH : Terminals.HASH;
        }
        case '#':
          return Terminals.ARYLEN;
        case '&':
          return Terminals.AMPER;
        default: {
          var next = this.Lexer.Peek(term: false);
          return next.Is("{") && !next.SpaceBefore ? Terminals.GLOBSUB : Terminals.GLOB;
        }
      }
    }

    private int FileTest(PerlToken token, out object? value) {
      var next = this.Lexer.Peek(term: true);
      if (next.Kind == PerlTokenKind.Word && next.Text == "_" && !next.AutoQuoted) {
        this.Lexer.Next(term: true);
        value = new PerlUnary(token.Text, new PerlString("_") { Line = next.Line, Bareword = true }) { Line = token.Line };
        return Terminals.THING;
      }

      if (!this._host.CanStartTerm(next)) {
        value = new PerlUnary(token.Text, null) { Line = token.Line };
        return Terminals.THING;
      }

      value = token;
      return Terminals.FILETEST;
    }

    private int Symbol(int state, PerlToken token, bool term, out object? value) {
      value = token;
      if (token.Text == "{") {
        this.Lexer.Next(term);
        if (!term)
          return this.Accepts(state, Terminals.SUBBRACE) ? this.SubscriptBrace() : Terminals.LBRACE;

        return this.Brace(state, token) ? Terminals.HASHBRACK : Terminals.LBRACE;
      }

      if (term) {
        switch (token.Text) {
          case "-": {
            this.Lexer.Next(term);
            var next = this.Lexer.Peek(term: true);
            if (next.Kind == PerlTokenKind.Word && !next.SpaceBefore && !this._host.IsKnownSub(next.Text) && !PerlBuiltins.IsBuiltin(next.Text)
              && !next.Text.StartsWith("CORE::", StringComparison.Ordinal) && !this._host.FollowedByCallParen(next)) {
              this.Lexer.Next(term: true);
              value = new PerlString("-" + next.Text) { Line = token.Line, Bareword = true };
              return Terminals.THING;
            }

            return Terminals.ADDOP;
          }
          case "...":
            this.Lexer.Next(term);
            return Terminals.YADA;
          case "\\" when this.Accepts(state, Terminals.MY):
            throw new PerlUnsupportedException("foreach with a reference alias (refaliasing)", token.Line);
          case "<<>>":
            this.Lexer.Next(term);
            value = new PerlReadLine("<<>>", false) { Line = token.Line };
            return Terminals.THING;
        }
      }

      this.Lexer.Next(term);
      if (token.Text == "->")
        return this.Arrow(token);

      return _symbols.TryGetValue(token.Text, out var terminal) ? terminal : _assignments.Contains(token.Text) ? Terminals.ASSIGNOP : Terminals.UNKNOWN;
    }

    private static Dictionary<string, int> Symbols() {
      var symbols = new Dictionary<string, int>(StringComparer.Ordinal) {
        [";"] = Terminals.SEMI, [","] = Terminals.COMMA, ["=>"] = Terminals.COMMA, ["("] = Terminals.LPAREN, [")"] = Terminals.RPAREN,
        ["["] = Terminals.LBRACKET, ["]"] = Terminals.RBRACKET, ["?"] = Terminals.QUESTION, [":"] = Terminals.COLON,
        [".."] = Terminals.DOTDOT, ["..."] = Terminals.DOTDOT, ["!"] = Terminals.NOT, ["~"] = Terminals.TILDE, ["~."] = Terminals.TILDE,
        ["\\"] = Terminals.REFGEN, ["**"] = Terminals.POWOP, ["++"] = Terminals.INCOP, ["--"] = Terminals.INCOP
      };
      foreach (var (text, level) in _binaryLevels)
        symbols[text] = level switch {
          8 => Terminals.OROR,
          9 => Terminals.ANDAND,
          10 => Terminals.BITOROP,
          11 => Terminals.BITANDOP,
          12 => Terminals.NCEQOP,
          13 => Terminals.CHRELOP,
          14 => Terminals.ISA,
          16 => Terminals.SHIFTOP,
          17 => text == "." ? Terminals.CONCAT : Terminals.ADDOP,
          18 => Terminals.MULOP,
          _ => Terminals.MATCHOP
        };

      return symbols;
    }

    /// <summary>
    /// A <c>{</c> read as a term: a block or an anonymous hash, where the state takes both, as the frontend's parser
    /// guesses - at a statement, after <c>map</c> and <c>grep</c> by what follows, after <c>sort</c> and
    /// <c>print</c> always a block, elsewhere always a hash.
    /// </summary>
    private bool Brace(int state, PerlToken token) {
      var hash = this.Accepts(state, Terminals.HASHBRACK);
      if (!hash || !this.Accepts(state, Terminals.LBRACE))
        return hash;

      if (this.Accepts(state, Terminals.PACKAGE))
        return this._host.LooksLikeAnonHash(token.End, statement: true);

      var opener = this._last == Terminals.LPAREN ? this._beforeLast : -1;
      if (this._last == Terminals.MAPOP || opener == Terminals.MAPPAREN)
        return this._host.LooksLikeAnonHash(token.End, statement: false);

      return !(this._last is Terminals.SORTOP or Terminals.PRINTOP || opener is Terminals.SORTPAREN or Terminals.PRINTPAREN);
    }

    /// <summary>The <c>{</c> of a subscript: a bareword key (also <c>-word</c>) alone before the <c>}</c> is a string.</summary>
    private int SubscriptBrace() {
      var lexer = this.Lexer;
      var at = lexer.SkipSpace(lexer.Position);
      var start = at;
      if (lexer.At(at) == '-')
        ++at;

      if (PerlLexer.IsIdentifierStart(lexer.At(at), this._host._scope.Utf8)) {
        var end = at;
        while (PerlLexer.IsWordChar(lexer.At(end), this._host._scope.Utf8))
          ++end;

        var close = lexer.SkipSpace(end);
        if (lexer.At(close) == '}') {
          lexer.Position = close;
          this.Queue(Terminals.THING, new PerlString(lexer.Text.Value[start..end]) { Line = lexer.LineAt(start), Bareword = true }, lexer.LineAt(start));
        }
      }

      return Terminals.SUBBRACE;
    }

    /// <summary>What follows <c>-&gt;</c>, read from the text as the frontend's parser reads it.</summary>
    private int Arrow(PerlToken arrow) {
      var lexer = this.Lexer;
      var line = arrow.Line;
      var at = lexer.SkipSpace(lexer.Position);
      var c = lexer.At(at);
      var c1 = lexer.At(at + 1);
      switch (c) {
        case '[' or '{' or '(':
          break;
        case '@' or '%' or '$' or '&' or '*' when c1 == '*':
          lexer.Position = at + 2;
          this.Queue(Terminals.POSTDEREF, new Word(c.ToString(), line), line);
          break;
        case '$' when c1 == '#' && lexer.At(at + 2) == '*':
          lexer.Position = at + 3;
          this.Queue(Terminals.POSTLASTIDX, new Word("#", line), line);
          break;
        case '@' or '%' when c1 is '[' or '{':
          lexer.Position = at + 1;
          this.Queue(Terminals.POSTSLICE, new Word(c.ToString(), line), line);
          break;
        case '$': {
          var name = lexer.Next(term: true);
          if (name.Kind == PerlTokenKind.Cast && name.Text == "$") {
            this.Queue(Terminals.METHCAST, name, name.Line);
            break;
          }

          if (name.Kind != PerlTokenKind.Variable || name.Sigil != '$')
            throw this._host.Unexpected(name, "a method name");

          this.Queue(this.CallParen() ? Terminals.METHVARPAREN : Terminals.METHVAR, new Word("", line) { Variable = name }, line);
          break;
        }
        default: {
          var name = this._host.ReadIdentifier() ?? throw this._host.Unexpected(lexer.Peek(term: true), "a method name or subscript");
          this.Queue(this.CallParen() ? Terminals.METHODPAREN : Terminals.METHOD, new Word(name, line), line);
          break;
        }
      }

      return Terminals.ARROW;
    }

    /// <summary>Whether a <c>(</c> follows in the text: the arguments of a call that takes them only in parentheses.</summary>
    private bool CallParen() => this.Lexer.At(this.Lexer.SkipSpace(this.Lexer.Position)) == '(';

    private int OperatorWord(PerlToken token) {
      this.Lexer.Next(term: false);
      if (token.AutoQuoted)
        return Terminals.UNKNOWN;

      return token.Text switch {
        "x" => Terminals.MULOP,
        "lt" or "gt" or "le" or "ge" => Terminals.CHRELOP,
        "eq" or "ne" or "cmp" => Terminals.CHEQOP,
        "isa" when this._host.Feature("isa") => Terminals.ISA,
        "and" => Terminals.ANDOP,
        "or" or "xor" => Terminals.OROP,
        "if" => Terminals.IF,
        "unless" => Terminals.UNLESS,
        "while" => Terminals.WHILE,
        "until" => Terminals.UNTIL,
        "for" or "foreach" => Terminals.FOR,
        _ => Terminals.UNKNOWN
      };
    }

    // ---- words where a term belongs ----

    private int TermWord(int state, PerlToken token, out object? value) {
      value = token;
      if (token.AutoQuoted) {
        this.Lexer.Next(term: true);
        value = new PerlString(token.Text) { Line = token.Line, Bareword = true };
        return Terminals.THING;
      }

      if (this._last == Terminals.ISA) {
        this.Lexer.Next(term: true);
        value = new PerlString(token.Text.TrimEnd(':')) { Line = token.Line, Bareword = true };
        return Terminals.ISACLASS;
      }

      var follower = token.Text switch {
        "elsif" => Terminals.ELSIF,
        "else" => Terminals.ELSE,
        "continue" => Terminals.CONTINUE,
        "catch" => Terminals.CATCH,
        "finally" => Terminals.FINALLY,
        _ => -1
      };
      if (follower > 0 && this.Accepts(state, follower)) {
        this.Lexer.Next(term: true);
        return follower;
      }

      if (this.Accepts(state, Terminals.PACKAGE) && this.StatementWord(token, out value) is var keyword and > 0)
        return keyword;

      // A word that is an operator or a statement modifier starts no term: it ends the expression before it.
      if (token.Text != "x" && PerlWordSets.IsOperatorWord(token.Text, this._host.Feature("isa")))
        return this.OperatorWord(token);

      if (token.Text is "my" or "our" or "state" or "CORE::my" or "CORE::our" or "CORE::state" && this.Accepts(state, Terminals.MY)) {
        this.Lexer.Next(term: true);
        value = token;
        return Terminals.MY;
      }

      return this.Word(token, out value);
    }

    /// <summary>A word that starts a statement: a label, or the keyword of a compound or a declaring statement.</summary>
    private int StatementWord(PerlToken token, out object? value) {
      var host = this._host;
      value = token;
      if (host.IsLabel(token)) {
        this.Lexer.Next(term: true);
        return Terminals.LABEL;
      }

      switch (token.Text) {
        case "if":
          this.Lexer.Next(term: true);
          return Terminals.IF;
        case "unless":
          this.Lexer.Next(term: true);
          return Terminals.UNLESS;
        case "while":
          this.Lexer.Next(term: true);
          return Terminals.WHILE;
        case "until":
          this.Lexer.Next(term: true);
          return Terminals.UNTIL;
        case "for" or "foreach":
          this.Lexer.Next(term: true);
          return Terminals.FOR;
        case "sub" when host.NextIsIdentifier(token.End): {
          this.Lexer.Next(term: true);
          var line = host.Line;
          var raw = host.ReadIdentifier()!;
          if (raw is "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" && host.NextIs(this.Lexer.Position, '{')) {
            value = new Word(raw, line);
            return Terminals.PHASE;
          }

          return this.SubName(raw, line, out value);
        }
        case "package": {
          this.Lexer.Next(term: true);
          var name = host.ReadIdentifier() ?? throw host.Error("package name expected", host.Line);
          value = new Word(name, token.Line);
          var version = this.Lexer.Peek(term: true);
          if (version.Kind is PerlTokenKind.Number or PerlTokenKind.Version) {
            this.Lexer.Next(term: true);
            this.Queue(Terminals.PKGVERSION, version, version.Line);
          }

          return Terminals.PACKAGE;
        }
        case "use" or "no":
          return this.Use(token, out value);
        case "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" when host.NextIs(token.End, '{'):
          this.Lexer.Next(term: true);
          value = new Word(token.Text, token.Line);
          return Terminals.PHASE;
        case "AUTOLOAD" or "DESTROY" when host.NextIs(token.End, '{'):
          this.Lexer.Next(term: true);
          return this.SubName(token.Text, token.Line, out value);
        case "format":
          throw new PerlUnsupportedException("format", token.Line);
        case "try" when host.Feature("try"):
          this.Lexer.Next(term: true);
          return Terminals.TRY;
        case "defer" when host.Feature("defer"):
          this.Lexer.Next(term: true);
          return Terminals.DEFER;
        case "given" or "when" or "default" when host.Feature("switch"):
          throw new PerlUnsupportedException($"the switch feature ({token.Text})", token.Line);
        case "class" or "field" or "method" or "ADJUST" when host.Feature("class"):
          throw new PerlUnsupportedException($"the class feature ({token.Text})", token.Line);
        default:
          return 0;
      }
    }

    private int SubName(string raw, int line, out object? value) {
      var qualified = raw.Contains("::", StringComparison.Ordinal) ? raw : this._host.Package + "::" + raw;
      this._pendingSub = (qualified, true);
      value = new Word(qualified, line);
      return Terminals.SUBNAME;
    }

    private int Use(PerlToken keyword, out object? value) {
      var host = this._host;
      this.Lexer.Next(term: true);
      var no = keyword.Text == "no";
      var token = this.Lexer.Peek(term: true);
      if (token.Kind is PerlTokenKind.Number or PerlTokenKind.Version) {
        this.Lexer.Next(term: true);
        value = new Word(token.Text, keyword.Line) { No = no };
        return Terminals.USEVERSION;
      }

      var module = host.ReadIdentifier() ?? throw host.Unexpected(token, "a module name or version");
      if (PerlPragmas.ChangesGrammar(module))
        throw new PerlUnsupportedException($"the module {module}, which changes the grammar of the file", keyword.Line);

      value = new Word(module, keyword.Line) { No = no };
      var version = this.Lexer.Peek(term: true);
      if (version.Kind is PerlTokenKind.Number or PerlTokenKind.Version && !host.FollowedByComma(version.End)) {
        this.Lexer.Next(term: true);
        this.Queue(Terminals.MODVERSION, version, version.Line);
      }

      return Terminals.USE;
    }

    /// <summary>A word in a term: a keyword, a builtin, a call of a known sub, a bareword - decided on the token as it is read.</summary>
    private int Word(PerlToken token, out object? value) {
      this.Lexer.Next(term: true);
      var line = token.Line;
      var name = token.Text;
      var core = false;
      if (name.StartsWith("CORE::", StringComparison.Ordinal) && !name.StartsWith("CORE::GLOBAL::", StringComparison.Ordinal) && !name[6..].Contains("::", StringComparison.Ordinal)) {
        name = name[6..];
        core = true;
        if (!PerlBuiltins.IsBuiltin(name))
          throw this._host.Error($"CORE::{name} is not a keyword", line);

        if (name is "given" or "when" or "default" or "break")
          throw new PerlUnsupportedException($"the switch feature (CORE::{name})", line);

        if (name is "my" or "our" or "state" or "local")
          return this.Declaration(token, name, line, out value);
      }

      if (!core && this.Keyword(token, name, line, out value) is var keyword and > 0)
        return keyword;

      var known = core ? null : this._host.FindSub(name);
      if (PerlBuiltins.IsBuiltin(name) && (core || known is null || PerlBuiltins.IsStrong(name)) && this._host.IsActiveBuiltin(name, core))
        return this.Builtin(token, name, line, out value);

      if (known is not null)
        return this.SubCall(name, known, line, out value);

      return this.Bareword(token, name, line, out value);
    }

    private int Declaration(PerlToken token, string keyword, int line, out object? value) {
      if (keyword == "local") {
        value = token;
        return Terminals.LOCAL;
      }

      var host = this._host;
      var kind = keyword switch { "my" => PerlDeclarator.My, "our" => PerlDeclarator.Our, _ => PerlDeclarator.State };
      var next = this.Lexer.Peek(term: true);
      if (next.Kind == PerlTokenKind.Word && next.Text == "sub")
        throw new PerlUnsupportedException($"lexical subs ({keyword} sub)", line);

      if (next.Is("\\"))
        throw new PerlUnsupportedException("declared references", line);

      if (next.Kind == PerlTokenKind.Word && !next.AutoQuoted) {
        this.Lexer.Next(term: true);
        next = this.Lexer.Peek(term: true);
      }

      var variables = new List<PerlToken>();
      var parenthesized = false;
      if (next.Is("(")) {
        this.Lexer.Next(term: true);
        parenthesized = true;
        while (!this.Lexer.Peek(term: true).Is(")")) {
          if (host.AcceptTerm(","))
            continue;

          variables.Add(this.Lexer.Next(term: true));
          if (!host.AcceptOperator(",") && !host.AcceptOperator("=>"))
            break;
        }

        host.ExpectOperator(")");
      } else {
        variables.Add(this.Lexer.Next(term: true));
      }

      host.ParseAttributes([]);
      value = new Deferred(() => new PerlDeclaration(kind, [.. variables.Select(variable => variable.Kind == PerlTokenKind.Word && variable.Text == "undef"
        ? new PerlVariable('$', "", null) { Line = variable.Line }
        : host.DeclareVariable(variable, kind))], parenthesized) { Line = line });
      return Terminals.THING;
    }

    private int Keyword(PerlToken token, string name, int line, out object? value) {
      var host = this._host;
      value = null;
      switch (name) {
        case "__PACKAGE__":
          value = new PerlString(host.Package) { Line = line };
          return Terminals.THING;
        case "__FILE__":
          value = new PerlString(host._file) { Line = line };
          return Terminals.THING;
        case "__LINE__":
          value = new PerlNumber(PerlNumeric.Of((long)line)) { Line = line };
          return Terminals.THING;
        case "my" or "our" or "local":
        case "state" when host.Feature("state"):
          return this.Declaration(token, name, line, out value);
        case "sub":
          this._pendingSub = ("", false);
          value = new Word("sub", line);
          return Terminals.ANONSUB;
        case "do":
          if (this.Lexer.Peek(term: true).Is("{")) {
            value = new Word("do", line);
            return Terminals.DOBLOCK;
          }

          if (!this.Lexer.Peek(term: true).Is("(") && !host.CanStartTerm(this.Lexer.Peek(term: true)))
            throw host.Unexpected(this.Lexer.Peek(term: true), "a block or a file after do");

          return this.Unary(new Word("do", line) { Builtin = true, MarksParentheses = false }, null, out value);
        case "eval":
          if (this.Lexer.Peek(term: true).Is("{")) {
            value = new Word("eval", line);
            return Terminals.EVALBLOCK;
          }

          return this.Unary(new Word("eval", line) { Builtin = true, MarksParentheses = false }, null, out value);
        case "return":
          if (host.CanStartTerm(this.Lexer.Peek(term: true))) {
            value = new Word("return", line);
            return Terminals.RETURN;
          }

          value = new PerlJump("return", null, null) { Line = line };
          return Terminals.THING;
        case "dump":
          throw host.Error("dump() must be written as CORE::dump() as of Perl 5.30", line);
        case "last" or "next" or "redo":
          return this.LoopJump(name, line, out value);
        case "goto":
          return this.Goto(line, out value);
        case "not":
          if (!host.CanStartTerm(this.Lexer.Peek(term: true)))
            throw host.Unexpected(this.Lexer.Peek(term: true), "an operand of not");

          value = token;
          return Terminals.NOTOP;
        case "if" or "unless" or "while" or "until" or "foreach" or "for" or "else" or "elsif" or "package" or "use" or "no" or "format":
          throw host.Error($"unexpected '{name}'", line);
      }

      return 0;
    }

    private int LoopJump(string keyword, int line, out object? value) {
      var host = this._host;
      var token = this.Lexer.Peek(term: true);
      if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && host.CanStartTerm(token) && !PerlBuiltins.IsBuiltin(token.Text) && !host.IsKnownSub(token.Text) && !host.FollowedByCallParen(token)) {
        this.Lexer.Next(term: true);
        value = new PerlJump(keyword, token.Text, null) { Line = line };
        return Terminals.THING;
      }

      if (host.CanStartTerm(token) && !token.Is("{")) {
        value = new Word(keyword, line);
        return Terminals.LOOPEX;
      }

      value = new PerlJump(keyword, null, null) { Line = line };
      return Terminals.THING;
    }

    private int Goto(int line, out object? value) {
      var host = this._host;
      var token = this.Lexer.Peek(term: true);
      if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && !host.IsKnownSub(token.Text) && !host.FollowedByCallParen(token)) {
        this.Lexer.Next(term: true);
        value = new PerlJump("goto", null, new PerlString(token.Text) { Line = token.Line, Bareword = true }) { Line = line };
        return Terminals.THING;
      }

      if (host.CanStartTerm(token)) {
        value = new Word("goto", line);
        return Terminals.LOOPEX;
      }

      value = new PerlJump("goto", null, null) { Line = line };
      return Terminals.THING;
    }

    private int Builtin(PerlToken token, string name, int line, out object? value) {
      var word = new Word(name, line) { Builtin = true };
      switch (name) {
        case "print" or "printf" or "say" or "exec" or "system":
          return this.Print(word, out value);
        case "sort" or "map" or "grep" or "any" or "all":
          return this.ListWithBlock(word, out value);
        case "require":
          return this.Require(line, out value);
        case "defined" or "undef" or "exists" or "delete" or "scalar" or "pos" or "glob" or "study" or "prototype" or "lock":
          return this.Unary(word, name, out value);
        case "split" or "chomp" or "chop" or "select" or "return" or "local":
          return this.ListOperator(word, out value);
        case "given" or "when" or "default" or "try" or "catch" or "finally" or "defer" or "class" or "field" or "method" or "ADJUST" or "isa"
          or "__DATA__" or "__END__" or "format":
          throw this._host.Error($"unexpected '{name}'", line);
        case "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" or "AUTOLOAD" or "DESTROY":
          return this.Bareword(token, name, line, out value);
      }

      switch (PerlBuiltins.Shape(name)) {
        case PerlBuiltinShape.Term:
          this._parenthesized = false;
          this._host.SkipEmptyParens();
          value = new PerlCall(name, []) { Line = line, Builtin = true };
          return Terminals.THING;
        case PerlBuiltinShape.Unary:
          return this.Unary(word, name, out value);
        default:
          return this.ListOperator(word, out value);
      }
    }

    /// <summary>A named unary operator: its operand in parentheses, a term binding tighter than the comparisons, or none.</summary>
    private int Unary(Word word, string? name, out object? value) {
      if (name is "shift" or "pop" or "getc" or "umask" or "undef") {
        var at = this.Lexer.SkipSpace(this.Lexer.Position);
        if (this.Lexer.At(at) == '/' && this.Lexer.At(at + 1) == '/') {
          this._parenthesized = false;
          value = this.Call(word, [], false);
          return Terminals.THING;
        }
      }

      return this.Arguments(word, Terminals.UNIOP, out value);
    }

    /// <summary>A list operator: its arguments in parentheses, a comma list, or none.</summary>
    private int ListOperator(Word word, out object? value) => this.Arguments(word, Terminals.LSTOP, out value);

    private int Arguments(Word word, int terminal, out object? value) {
      var token = this.Lexer.Peek(term: true);
      value = word;
      this._parenthesized = token.Is("(");
      if (this._parenthesized)
        return Terminals.FUNCPAREN;

      if (this._host.CanStartTerm(token))
        return terminal;

      value = this.Call(word, [], false);
      return Terminals.THING;
    }

    private int Require(int line, out object? value) {
      var token = this.Lexer.Peek(term: true);
      if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && !this._host.IsKnownSub(token.Text)) {
        this.Lexer.Next(term: true);
        value = new PerlCall("require", [new PerlString(token.Text) { Line = token.Line, Bareword = true }]) { Line = line, Builtin = true };
        return Terminals.THING;
      }

      return this.Unary(new Word("require", line) { Builtin = true, MarksParentheses = false }, null, out value);
    }

    /// <summary><c>print</c> and its kin: an optional <c>(</c>, then a file handle - a block, a handle word, a handle variable - if one stands there.</summary>
    private int Print(Word word, out object? value) {
      if (word.Name is "print" or "printf" or "say")
        this._host.CheckCommaAfterWord("filehandle", word.Line);

      value = word;
      var parenthesized = this.OpenParen();
      var token = this.Lexer.Peek(term: true);
      if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && this._host.IsHandleWord(token)) {
        this.Lexer.Next(term: true);
        this.Queue(Terminals.HANDLEWORD, new PerlString(token.Text) { Line = token.Line, Bareword = true }, token.Line);
      } else if (token.Kind == PerlTokenKind.Variable && token.Sigil == '$' && this._host.IsHandleVariable(token)) {
        this.Lexer.Next(term: true);
        this.Queue(Terminals.HANDLEVAR, token, token.Line);
      }

      return parenthesized ? Terminals.PRINTPAREN : Terminals.PRINTOP;
    }

    /// <summary>Takes a <c>(</c> that opens the arguments of the word just read and queues it.</summary>
    private bool OpenParen() {
      if (!this.Lexer.Peek(term: true).Is("("))
        return false;

      var open = this.Lexer.Next(term: true);
      this.Queue(Terminals.LPAREN, open, open.Line);
      return true;
    }

    /// <summary><c>sort</c>, <c>map</c>, <c>grep</c>, <c>any</c>, <c>all</c>: an optional <c>(</c>, then the sub of a sort if a word or a variable names one.</summary>
    private int ListWithBlock(Word word, out object? value) {
      var host = this._host;
      var sort = word.Name is "sort" or "any" or "all";
      if (word.Name == "sort")
        host.CheckCommaAfterWord("subroutine name", word.Line);

      value = word;
      var parenthesized = this.OpenParen();
      var token = this.Lexer.Peek(term: true);
      if (word.Name == "sort" && token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && host.StartsTermAfter(token.End)) {
        this.Lexer.Next(term: true);
        this.Queue(Terminals.SORTHANDLE, token, token.Line);
      } else if (word.Name == "sort" && token.Kind == PerlTokenKind.Variable && token.Sigil == '$' && host.StartsTermAfter(token.End)) {
        this.Lexer.Next(term: true);
        this.Queue(Terminals.SORTHANDLE, token, token.Line);
      }

      return sort ? parenthesized ? Terminals.SORTPAREN : Terminals.SORTOP : parenthesized ? Terminals.MAPPAREN : Terminals.MAPOP;
    }

    private int SubCall(string name, KnownSub known, int line, out object? value) {
      var host = this._host;
      var qualified = name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name;
      var arrow = this.Lexer.Peek(term: false);
      if (arrow.Is("->") && !arrow.SpaceBefore && known.Prototype != "") {
        value = new PerlString(qualified) { Line = line, Bareword = true };
        return Terminals.THING;
      }

      var prototype = known.Prototype;
      var token = this.Lexer.Peek(term: true);
      var word = new Word(qualified, line);
      value = word;
      if (token.Is("("))
        return Terminals.FUNCPAREN;

      if (prototype == "") {
        value = new PerlCall(qualified, []) { Line = line };
        return Terminals.THING;
      }

      if (prototype is not null && prototype.StartsWith('&') && token.Is("{"))
        return Terminals.BLOCKSUB;

      if (prototype is null && known.Imported && token.Is("{"))
        throw new PerlUnsupportedException($"a call of {name} with a block, whose prototype is not known", line);

      if (!host.CanStartTerm(token)) {
        value = new PerlCall(qualified, []) { Line = line };
        return Terminals.THING;
      }

      return prototype is not null && PerlBuiltins.ShapeOf(prototype) == PerlBuiltinShape.Unary && !prototype.StartsWith('&') ? Terminals.UNIOP : Terminals.LSTOP;
    }

    private int Bareword(PerlToken token, string name, int line, out object? value) {
      var host = this._host;
      var lexer = this.Lexer;
      var qualified = name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name;
      value = new PerlString(qualified) { Line = line, Bareword = true };
      if (name.EndsWith("::", StringComparison.Ordinal)) {
        value = new PerlString(name[..^2]) { Line = line, Bareword = true };
        return Terminals.THING;
      }

      var next = lexer.Peek(term: false);
      if (next.Is("->"))
        return Terminals.THING;

      if (next.Is("(")) {
        value = new Word(qualified, line);
        return Terminals.FUNCPAREN;
      }

      if (next.Is("=>") || next.Is(","))
        return Terminals.THING;

      var after = lexer.SkipSpace(token.End);
      var c = lexer.At(after);
      var isQualified = name.Contains("::", StringComparison.Ordinal);
      if (after == token.End || host.IsOperatorAfterBareword(c, after))
        return Terminals.THING;

      if (c is '-' or '+' or '/' or '<' or '*' or '%' or '&' || c == '.' && char.IsAsciiDigit(lexer.At(after + 1))) {
        if (host.MayImport || isQualified)
          throw new PerlUnsupportedException($"'{token.Text} {c}', whose parse depends on whether a module or BEGIN code defines {token.Text}", line);

        return Terminals.THING;
      }

      var term = lexer.Peek(term: true);
      if (term.Kind == PerlTokenKind.Word && !term.AutoQuoted && host.IndirectClass(term) && !host.MayImport && !isQualified) {
        lexer.Next(term: true);
        var className = term.Text.EndsWith("::", StringComparison.Ordinal) ? term.Text[..^2] : term.Text;
        return this.Indirect(new Word(qualified, line) { Invocant = new PerlString(className) { Line = term.Line, Bareword = true } }, list: true, out value);
      }

      if (term.Kind == PerlTokenKind.Variable && term.Sigil == '$' && !isQualified && host.IndirectInvocant(term) is var indirect && (indirect || !host.MayImport)) {
        lexer.Next(term: true);
        return this.Indirect(new Word(qualified, line) { Variable = term }, indirect, out value);
      }

      if (!host.CanStartTerm(term))
        return Terminals.THING;

      if (host.MayImport || isQualified)
        throw new PerlUnsupportedException($"'{name}' followed by a term: a call only if a module or BEGIN code defines {name}", line);

      if (term.Is("{") || term.Is("[") || term.Is("("))
        throw new PerlUnsupportedException($"the bareword {name} followed by '{term.Text}'", line);

      throw host.Error($"bareword \"{name}\" followed by a term (\"{Near(term)}\")", line);
    }

    /// <summary>An indirect method call, <c>new Foo(...)</c>, <c>new $class LIST</c>: its arguments in parentheses, a list, or none.</summary>
    private int Indirect(Word word, bool list, out object? value) {
      value = word;
      if (this.CallParen())
        return Terminals.INDIRPAREN;

      if (list && this._host.CanStartTerm(this.Lexer.Peek(term: true)))
        return Terminals.INDIRMETH;

      value = new Deferred(() => new PerlMethodCall(this.Invocant(word), word.Name, null, []) { Line = word.Line });
      return Terminals.THING;
    }

    /// <summary>The invocant of an indirect call, or the method of <c>-&gt;$name</c>, looked up where the call reduces.</summary>
    private PerlExpr Invocant(Word word) => word.Variable is { } variable ? this.Variable('$', variable) : word.Invocant!;

    /// <summary>The sub a <c>sort</c> names: a word, or a variable looked up where the sort reduces.</summary>
    private PerlExpr SortHandle(PerlToken token)
      => token.Kind == PerlTokenKind.Variable ? this.Variable('$', token) : new PerlString(token.Text) { Line = token.Line, Bareword = true };

    /// <summary>The term a <c>THING</c> holds, built now if it waited for its reduction.</summary>
    private static PerlExpr Resolve(object thing) => thing as PerlExpr ?? ((Deferred)thing).Build();

    // ---- errors ----

    protected override Exception SyntaxError(int state, int terminal, object? value) {
      var token = this._token!;
      if (terminal == Terminals.EndOfInput && this.Shifts(Terminals.RBRACE))
        return this._host.Error("missing right curly bracket", token.Line);

      if (terminal == Terminals.RBRACE && this.Shifts(Terminals.EndOfInput))
        return this._host.Error("unmatched right curly bracket", token.Line);

      return new PerlSyntaxException(this.ErrorMessage(state, terminal), token.Line);
    }

    private PerlSyntaxException Refuse(int line, string wanted) => this._host.Error($"expected {wanted}", line);

    // ---- the quote host: embedded code parses with the engine ----

    bool IQuoteHost.Utf8 => this._host._scope.Utf8;

    bool IQuoteHost.Feature(string name) => this._host.Feature(name);

    int IQuoteHost.Line => this._host._lexer.Line;

    PerlVariable IQuoteHost.Variable(char sigil, string name, int line) => this._host.Variable(sigil, name, line);

    PerlSyntaxException IQuoteHost.Error(string message, int line) => this._host.Error(message, line);

    PerlExpr IQuoteHost.ParseEmbedded(PerlText text, int start, int end, bool block) {
      var host = this._host;
      var saved = host._lexer;
      host._lexer = new PerlLexer(text, start, end, host, nested: true);
      try {
        if (!block)
          return new LrEngine(host, Terminals.GRAMEXPR).Expression();

        var line = host._lexer.Line;
        this.PushScope();
        var statements = new LrEngine(host, Terminals.GRAMPROG).Program();
        this.PopScope();
        return new PerlDoBlock(new PerlBlock(statements) { Line = line }) { Line = line };
      } finally {
        host._lexer = saved;
      }
    }

    private PerlExpr Quoted(PerlToken token) => PerlStrings.ParseQuoted(this, token);

    // ---- the reductions: statements ----

    private Begun Begin() => new(this._host.Package, this._host._scope.Integer, this.TokenLocation);

    private PerlStatement Finish(Begun begun, PerlStatement statement, string? label)
      => statement with { Label = label ?? statement.Label, Line = begun.Line, Package = begun.Package, Integer = begun.Integer };

    private PerlStatement Statement(PerlExpr expression, PerlToken? modifier, PerlExpr? condition) {
      var statement = new PerlExpressionStatement(expression);
      if (modifier is not null)
        statement = statement with { Modifier = modifier.Text == "foreach" ? "for" : modifier.Text, ModifierExpression = condition };

      this._host.Introduce();
      return statement;
    }

    private void PushScope() => this._host._scope = new Scope(this._host._scope);

    private void PopScope() => this._host._scope = this._host._scope.Parent!;

    private T PopScope<T>(T value) {
      this.PopScope();
      return value;
    }

    private void Introduce() => this._host.Introduce();

    private PerlStatement If(PerlExpr condition, PerlBlock block, List<(PerlExpr Condition, PerlBlock Body)> elsifs, PerlBlock? otherwise, bool unless) {
      elsifs.Insert(0, (condition, block));
      return this.PopScope(new PerlIf(elsifs, otherwise, unless));
    }

    private PerlStatement Foreach(Loop loop, PerlExpr? list, PerlBlock block, PerlBlock? next)
      => new PerlForeach(loop.Variables, loop.Declarator, list ?? new PerlList([]) { Parenthesized = true, Line = loop.Line }, block, next);

    private Loop Loop(PerlToken my, List<PerlToken> variables) {
      var declarator = my.Text.Replace("CORE::", "", StringComparison.Ordinal) switch { "my" => PerlDeclarator.My, "our" => PerlDeclarator.Our, _ => PerlDeclarator.State };
      return new Loop([.. variables.Select(variable => this.LoopVariable(variable, declarator, "a scalar loop variable"))], declarator, my.Line);
    }

    private PerlVariable LoopVariable(PerlToken token, PerlDeclarator declarator, string wanted = "a scalar variable") {
      if (!IsLexicalName(token.Text))
        throw this._host.Unexpected(token, wanted);

      var lexical = this._host.Declare('$', token.Text, declarator);
      return new PerlVariable('$', token.Text, lexical) { Line = token.Line };
    }

    private PerlVariable Variable(char sigil, PerlToken token) => this._host.Variable(sigil, token.Text, token.Line);

    private void EnterUnit(string name) {
      this._units.Push(this._host._unit);
      this._host._unit = new PerlUnit(name, this._host._unit);
    }

    private PerlUnit LeaveUnit() {
      var unit = this._host._unit;
      this._host._unit = this._units.Pop();
      return unit;
    }

    private PerlStatement Phase(string phase, PerlBlock body) {
      this.LeaveUnit();
      if (phase is "BEGIN" or "UNITCHECK" or "CHECK")
        this._host.FollowBegin(body);

      return new PerlPhaseBlock(phase, body);
    }

    private PerlStatement Package(Word name, PerlToken? version) {
      this._host._scope.Package = name.Name;
      return new PerlPackage(name.Name, version?.Text, null);
    }

    /// <summary>A <c>try</c> with neither <c>catch</c> nor <c>finally</c>, which perl refuses.</summary>
    private PerlStatement TryAlone() => throw this._host.Error("try requires catch or finally", this._host.Line);

    private void SetPackage(string name) => this._host._scope.Package = name;

    private PerlStatement Use(Word module, PerlToken? version, PerlExpr? imports) {
      this.LeaveUnit();
      var empty = imports is PerlList { Items.Count: 0, Parenthesized: true };
      this._host.ApplyPragma(module.No, module.Name, imports, empty, module.Line);
      return new PerlUse(module.No, module.Name, version?.Text, imports) { EmptyImports = empty };
    }

    private PerlStatement UseVersion(Word version) {
      if (!version.No)
        this._host.UseVersion(version.Name);

      return new PerlUse(version.No, null, version.Name, null);
    }

    // ---- subs ----

    private void StartSub() {
      var host = this._host;
      var (name, named) = this._pendingSub!.Value;
      this._pendingSub = null;
      var frame = new SubFrame(name, named, host.Line, host._unit);
      host._unit = frame.Unit;
      this.PushScope();
      host.ParseAttributes(frame.Attributes);
      if (this.CallParen()) {
        if (host.Feature("signatures")) {
          this._signatureNext = true;
        } else {
          frame.Prototype = host.ReadPrototype();
          host.ParseAttributes(frame.Attributes);
        }
      }

      this._subs.Push(frame);
    }

    private void EndSignature(List<PerlParameter>? signature) {
      var host = this._host;
      var frame = this._subs.Peek();
      frame.Signature = signature;
      if (signature is not null)
        host.ParseAttributes(frame.Attributes);

      if (frame.Attributes.FirstOrDefault(attribute => attribute.StartsWith("prototype(", StringComparison.Ordinal)) is { } declared)
        frame.Prototype = declared[10..^1].Replace(" ", "", StringComparison.Ordinal);

      if (frame.Named)
        host._subs[frame.Name] = new KnownSub(frame.Prototype, false);

      host.Introduce();
    }

    private PerlSub EndSub(PerlBlock? body) {
      var frame = this._subs.Pop();
      this.PopScope();
      this._host._unit = frame.Saved;
      if (body is null && !frame.Named)
        throw this._host.Unexpected(this._token!, "a sub body");

      return new PerlSub(frame.Prototype, frame.Signature, frame.Attributes, body, frame.Unit) { Line = frame.Line };
    }

    private PerlStatement NamedSub(Word name, PerlSub sub) {
      var host = this._host;
      var qualified = name.Name;
      if (sub.Body is not null) {
        var declaration = new PerlSubDeclaration(qualified, sub) { Line = name.Line, Package = host.Package };
        host._defined.RemoveAll(defined => defined.Name == qualified);
        if (!IsConstantSub(sub))
          host._defined.Add(declaration);
        else
          host.Constants[qualified] = ((PerlExpressionStatement)sub.Body.Statements[0]).Expression;
      }

      return new PerlSubDeclaration(qualified, sub);
    }

    private PerlExpr AnonSub(Word keyword, PerlSub sub) {
      var constant = sub.Attributes.Contains("const") && sub.Body?.Statements is [PerlExpressionStatement { Modifier: null, Expression: var value }] && IsConstantExpression(value);
      if (sub.Body is not null && !constant)
        this._host._unit.Pad.Add(sub.Unit);

      return new PerlAnonSub(sub) { Line = keyword.Line };
    }

    private List<PerlParameter> AddParameter(List<PerlParameter> parameters, PerlParameter parameter) {
      this._host.AddParameter(parameters, parameter);
      this._host.Introduce();
      return parameters;
    }

    private PerlParameter Parameter(PerlToken token, PerlToken? op, PerlExpr? value) {
      PerlParameter parameter;
      if (token.Text.Length == 0) {
        parameter = new PerlParameter(null, token.Sigil, null, null) { Line = token.Line };
      } else {
        if (!IsLexicalName(token.Text))
          throw this._host.Unexpected(token, "a signature parameter");

        var lexical = this._host.Declare(token.Sigil, token.Text, PerlDeclarator.My);
        parameter = new PerlParameter(new PerlVariable(token.Sigil, token.Text, lexical) { Line = token.Line }, token.Sigil, null, null) { Line = token.Line };
      }

      return op is null ? parameter : parameter with { DefaultOperator = op.Text, Default = value };
    }

    // ---- the reductions: terms ----

    private PerlExpr Compare(int level, PerlExpr left, PerlToken op, PerlExpr right) {
      static bool Chains(string op) => op is not ("<=>" or "cmp" or "~~");
      switch (left) {
        case PerlBinary binary when _binaryLevels.TryGetValue(binary.Operator, out var at) && at == level:
          if (!Chains(op.Text) || !Chains(binary.Operator))
            throw this._host.Unexpected(op, "an operator of another precedence level");

          return new PerlComparisonChain([binary.Operator, op.Text], [binary.Left, binary.Right, right]) { Line = binary.Line };
        case PerlComparisonChain chain when _binaryLevels[chain.Operators[0]] == level:
          if (!Chains(op.Text) || !Chains(chain.Operators[^1]))
            throw this._host.Unexpected(op, "an operator of another precedence level");

          return new PerlComparisonChain([.. chain.Operators, op.Text], [.. chain.Operands, right]) { Line = chain.Line };
        default:
          return new PerlBinary(op.Text, left, right) { Line = op.Line };
      }
    }

    private static PerlExpr Bind(PerlExpr left, PerlToken op, PerlExpr right)
      => right is PerlPattern { Target: null } bound
        ? bound with { Target = left, Negated = op.Text == "!~", Line = op.Line }
        : new PerlBinary(op.Text, left, right) { Line = op.Line };

    /// <summary>A comma list to add to: the list itself after its first comma, a new one around the first item.</summary>
    private static PerlList Open(PerlExpr first, int line)
      => first is PerlList { Parenthesized: false, Items: List<PerlExpr> } list ? list : new PerlList(new List<PerlExpr> { first }) { Line = line };

    private static PerlList Append(PerlList list, PerlExpr item) {
      ((List<PerlExpr>)list.Items).Add(item);
      return list;
    }

    /// <summary>
    /// The items of a list operator's operand. A comma list is handed over, not copied: every one without
    /// parentheses that is an operand's value was built by <see cref="Open"/> around a list of its own,
    /// and its node is that value alone, which no other reduction sees.
    /// </summary>
    private static List<PerlExpr> Items(PerlExpr? expression)
      => expression switch {
        null => [],
        PerlList { Parenthesized: false } list => (List<PerlExpr>)list.Items,
        _ => [expression]
      };

    private static List<PerlExpr> Arguments(PerlExpr? expression) => Items(expression);

    private static PerlExpr Parenthesized(PerlExpr inner, int line)
      => inner is PerlList { Parenthesized: false } items ? items with { Parenthesized = true } : new PerlList([inner]) { Line = line, Parenthesized = true };

    private static PerlExpr Slice(PerlExpr aggregate, PerlExpr? indexes, int line, bool hash, bool keyValue)
      => new PerlSlice(aggregate, indexes ?? new PerlList([]) { Line = line }, hash, keyValue) { Line = line };

    private static string Ampersand(PerlToken token) => token.Text.StartsWith("::", StringComparison.Ordinal) ? "main" + token.Text : token.Text;

    private static PerlExpr Cast(PerlToken cast, PerlExpr inner) {
      var line = cast.Line;
      return cast.Text switch {
        "&" => new PerlCallReference(new PerlDeref('&', inner) { Line = line }, null) { Line = line },
        "$" or "@" or "%" or "*" => new PerlDeref(cast.Text[0], inner) { Line = line },
        _ => new PerlLastIndex(new PerlDeref('@', inner) { Line = line }) { Line = line }
      };
    }

    private PerlExpr CastSubscript(PerlToken cast, PerlExpr inner, PerlExpr? index, int line, bool hash) {
      var deref = new PerlDeref(hash ? '%' : '@', inner) { Line = cast.Line };
      switch (cast.Text) {
        case "$" when index is not null:
          return new PerlElement(deref, index, hash) { Line = line };
        case "@" or "%":
          return new PerlSlice(deref, index ?? new PerlList([]) { Line = line }, hash, cast.Text == "%") { Line = line };
        case "*" when hash && index is not null:
          return new PerlElement(new PerlDeref('*', inner) { Line = cast.Line }, index, true) { Line = line };
        default:
          throw this.Refuse(line, "an operator");
      }
    }

    private PerlExpr CastCall(PerlToken cast, PerlExpr inner, PerlExpr? arguments)
      => cast.Text == "&"
        ? new PerlCallReference(new PerlDeref('&', inner) { Line = cast.Line }, Arguments(arguments)) { Line = cast.Line }
        : throw this.Refuse(cast.Line, "an operator");

    private PerlExpr InnerCast(PerlToken cast, PerlExpr inner)
      => cast.Text == "$" ? new PerlDeref('$', inner) { Line = cast.Line } : throw this._host.Unexpected(cast, "a variable or block after the sigil");

    private static PerlExpr DerefBlock(PerlBlock block)
      => block.Statements is [PerlExpressionStatement { Modifier: null } only] ? only.Expression : new PerlDoBlock(block) { Line = block.Line };

    /// <summary>A subscript after a subscript, <c>$x[0]{a}</c>: only an element, a slice or a call through a reference takes one.</summary>
    private PerlExpr Subscript(PerlExpr aggregate, PerlExpr index, int line, bool hash) {
      if (aggregate is not (PerlElement or PerlSlice or PerlCallReference) || hash && aggregate is PerlSlice)
        throw this.Refuse(line, "an operator");

      return new PerlElement(new PerlDeref(hash ? '%' : '@', aggregate) { Line = line }, index, hash) { Line = line };
    }

    private PerlExpr CallSubscripted(PerlExpr callee, PerlExpr? arguments, int line)
      => callee is PerlCallReference or PerlElement
        ? new PerlCallReference(callee, Arguments(arguments)) { Line = line }
        : throw this.Refuse(line, "an operator");

    /// <summary>A postfix <c>++</c> or <c>--</c>; a second one after the first is no operator.</summary>
    private PerlExpr Postfix(PerlExpr target, PerlToken op)
      => target is PerlStep { Prefix: false }
        ? throw this._host.Unexpected(op, "an operator or ';'")
        : new PerlStep(op.Text == "++", false, target) { Line = op.Line };

    private PerlExpr Call(Word word, List<PerlExpr> arguments, bool parenthesized) {
      if (word.Name == "do" && word.Builtin && arguments.Count == 0)
        throw this._host.Error("expected a block or a file after do", word.Line);

      // The frontend's parser keeps whether a builtin's arguments were in parentheses in one field, which the
      // arguments' own builtins set again: a builtin records the parentheses of the last one read.
      var marked = word.Builtin ? word.MarksParentheses && this._parenthesized : parenthesized;
      return new PerlCall(word.Name, arguments) { Line = word.Line, Builtin = word.Builtin, Parenthesized = marked };
    }

    private PerlExpr Print(Word word, SortArguments arguments, bool parenthesized)
      => new PerlCall(word.Name, arguments.Arguments) { Line = word.Line, Builtin = true, Handle = arguments.Handle, Parenthesized = parenthesized };

    private PerlExpr ListWithBlock(Word word, SortArguments arguments, bool parenthesized)
      => new PerlCall(word.Name, arguments.Arguments) { Line = word.Line, Builtin = true, Block = arguments.Block, Handle = arguments.Handle, Parenthesized = parenthesized };

    /// <summary>The block a sub with a <c>&amp;</c> prototype takes first, as an anonymous sub in the pad, where the frontend's parser puts it.</summary>
    private PerlExpr BlockArgument(PerlBlock body) {
      var unit = this.LeaveUnit();
      this._host._unit.Pad.Add(unit);
      var sub = new PerlSub(null, null, [], body, unit) { Line = body.Line };
      return new PerlAnonSub(sub) { Line = body.Line };
    }

    private static PerlCall BlockCall(Word word, PerlExpr block, PerlExpr? rest) => new(word.Name, [block, .. Items(rest)]) { Line = word.Line };

  }

}
