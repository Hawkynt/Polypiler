using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The Perl parser: the half of <c>perl.pgram</c>'s parser written by hand (#1616). Perl decides every
/// construct from the next token and a few characters after it, and its lexer reads a position as a
/// term or as an operator depending on what the parser expects (toke.c's XTERM and XOPERATOR). So the
/// grammar is a recursive descent that commits on its first token, over one lexer: the position of
/// the generated half is the lexer's raw offset, and every token is lexed there in the mode the read
/// asks for - the operator reading by default, the term reading inside the <c>term</c> hook. The
/// readers and predicates here look at the next token, the actions resolve lexicals as perl does - a
/// <c>my</c> variable becomes visible after its statement or after the condition of a compound
/// statement - follow the lexical pragmas that change the grammar (<c>use feature</c>, the bundles of
/// <c>use VERSION</c>, <c>use utf8</c>, <c>use integer</c>, <c>use constant</c>, <c>use subs</c>) and
/// know the subs declared before a call, with their prototypes. What cannot be decided without running
/// the file - a source filter, a keyword plugin, a call whose parse depends on a sub a module may
/// import - is refused by name.
/// </summary>
internal sealed partial class PerlGrammarParser : IPerlLexerHost {

  private const int OperatorMode = 0;

  private const int TermMode = 1;

  private sealed class Scope {

    public Scope(Scope? parent) {
      this.Parent = parent;
      if (parent is null) {
        this.Features = new HashSet<string>(PerlPragmas.DefaultFeatures, StringComparer.Ordinal);
        return;
      }

      this.Features = parent.Features;
      this.Integer = parent.Integer;
      this.Utf8 = parent.Utf8;
      this.Package = parent.Package;
    }

    public Scope? Parent { get; }

    public Dictionary<string, PerlLexical> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>The lexicals declared in this scope that are not visible yet.</summary>
    public List<PerlLexical> Pending { get; } = [];

    public HashSet<string> Features { get; set; }

    public bool Integer { get; set; }

    public bool Utf8 { get; set; }

    public string Package { get; set; } = "main";

  }

  private sealed record KnownSub(string? Prototype, bool Imported);

  private readonly string _file;
  private PerlLexer _lexer;
  private Scope _scope = new(null);
  private PerlUnit _unit;

  /// <summary>The entries of the package variables the file names.</summary>
  private readonly PerlPackageVariables _packageVariables;
  private readonly Dictionary<string, KnownSub> _subs = new(StringComparer.Ordinal);
  private readonly List<PerlSubDeclaration> _defined = [];
  private readonly HashSet<string> _unknownImporters = new(StringComparer.Ordinal);
  private bool _beginCode;
  private readonly HashSet<string> _usedModules = new(StringComparer.Ordinal);

  /// <summary>The token a literal of the grammar last missed, and the literal: the message of a forced one.</summary>
  private PerlToken? _missed;
  private string _missedText = "";

  private PerlGrammarParser(string file, string source) : base(NoTokens.Instance) {
    this._file = file;
    this._unit = new PerlUnit("main", null);
    this._packageVariables = new PerlPackageVariables(this._unit);
    this._lexer = new PerlLexer(new PerlText(source, 1), 0, source.Length, this, nested: false);
    this.MaxNesting = int.MaxValue;
    foreach (var (name, prototype) in PerlPragmas.CoreFunctions)
      this._subs[name] = new KnownSub(prototype, false);
  }

  /// <summary>Parses a file.</summary>
  /// <exception cref="PerlSyntaxException">The file is not valid Perl.</exception>
  /// <exception cref="PerlUnsupportedException">The file uses a construct the parser does not decide.</exception>
  public static PerlDocument Parse(string file, string source) => ParseWithConstants(file, source).Document;

  /// <summary>Parses a file and gives the constants its <c>use constant</c> and constant subs declare as well.</summary>
  public static (PerlDocument Document, IReadOnlyDictionary<string, PerlExpr?> Constants) ParseWithConstants(string file, string source) {
    if (source.StartsWith("#!", StringComparison.Ordinal)) {
      var end = source.IndexOf('\n');
      var shebang = end < 0 ? source : source[..end];
      if (shebang.Contains("perl", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(shebang, @"\s-[A-Za-z0-9]*[npaFl0xiE]"))
        throw new PerlUnsupportedException("command-line switches on the #! line that change the program", 1);
    }

    var parser = new PerlGrammarParser(file, source);
    return (parser.ParseFile(), parser.Constants);
  }

  /// <summary>The constants <c>use constant</c> declared, by qualified name, with their values.</summary>
  public Dictionary<string, PerlExpr?> Constants { get; } = new(StringComparer.Ordinal);

  bool IPerlLexerHost.ApostropheSeparates => this._scope.Features.Contains("apostrophe_as_package_separator");

  bool IPerlLexerHost.Utf8 => this._scope.Utf8;

  private string Package => this._scope.Package;

  private bool Feature(string name) => this._scope.Features.Contains(name);

  /// <summary>Whether a module of unknown exports, or BEGIN-time code, may have defined subs this parse cannot see.</summary>
  private bool MayImport => this._unknownImporters.Count > 0 || this._beginCode;

  private PerlDocument MakeDocument(IReadOnlyList<PerlStatement> statements) => new(statements, this._unit) { Line = 1, Subs = this._defined };

  // ---------------------------------------------------------------- the token layer

  /// <summary>The source of the runtime's token buffer, which this parser never reads: it lexes at its position.</summary>
  private sealed class NoTokens : ITokenSource<PerlToken> {

    public static NoTokens Instance { get; } = new();

    public PerlToken Next() => throw new InvalidOperationException("the Perl parser lexes at its position, not from a buffer");

  }

  /// <summary>The position: the raw offset of the lexer, which every read lexes the next token at.</summary>
  protected override int Mark {
    get => this._lexer.Position;
    set {
      if (value != this._lexer.Position)
        this._lexer.Position = value;
    }
  }

  /// <summary>The token at the position, in the mode of the read.</summary>
  protected override PerlToken ReadAt(int index) => this._lexer.Peek(this.Mode == TermMode);

  private void EnterTerm() => this.Mode = TermMode;

  private void LeaveTerm() => this.Mode = OperatorMode;

  private PerlToken PeekTerm() => this._lexer.Peek(term: true);

  private PerlToken PeekOperator() => this._lexer.Peek(term: false);

  private PerlToken NextTerm() => this._lexer.Next(term: true);

  private PerlToken NextOperator() => this._lexer.Next(term: false);

  private int Line => this._lexer.Line;

  /// <summary>An operator literal of the grammar, in the mode of the read, taken.</summary>
  protected override PerlToken? ExpectOperator(string text) {
    var term = this.Mode == TermMode;
    var token = this._lexer.Peek(term);
    if (token.Is(text))
      return this._lexer.Next(term);

    this._missed = token;
    this._missedText = text;
    return null;
  }

  /// <summary>A word literal of the grammar: a word that is not autoquoted, in the mode of the read, taken.</summary>
  protected override PerlToken? ExpectKeyword(string text) {
    var term = this.Mode == TermMode;
    var token = this._lexer.Peek(term);
    if (token.IsWord(text))
      return this._lexer.Next(term);

    this._missed = token;
    this._missedText = text;
    return null;
  }

  /// <summary>
  /// The miss of a literal whose attempt first-character dispatch skipped (<c>@missed_literal</c>):
  /// what <see cref="ExpectOperator"/> and <see cref="ExpectKeyword"/> record where the token at the
  /// position, in the mode of the read, is another.
  /// </summary>
  private void Missed(string text) {
    this._missed = this._lexer.Peek(this.Mode == TermMode);
    this._missedText = text;
  }

  /// <summary>A forced literal that is missing: <c>expected 'x'</c> at the token found.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Unexpected(this._missed!, $"'{this._missedText}'");

  /// <summary>A forced rule that is missing: the message of the construct it stands for, else that of the literal it missed.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "Primary" => this.Unexpected(this.PeekTerm(), "a term"),
    "CastInner" => this.Unexpected(this.PeekTerm(), "a variable or block after the sigil"),
    "MethodVariable" => this.Unexpected(this.PeekTerm(), "a method name"),
    _ => this.ForcedTokenMissing(expected)
  };

  private PerlSyntaxException Unexpected(PerlToken token, string wanted)
    => new(token.Kind == PerlTokenKind.End
      ? $"syntax error: missing {wanted} at end of file"
      : $"syntax error near \"{Near(token)}\", expected {wanted}", token.Line);

  private static string Near(PerlToken token) => token.Text.Length > 20 ? token.Text[..20] : token.Text;

  private PerlSyntaxException Error(string message, int line) => new($"syntax error: {message}", line);

  private bool AcceptOperator(string text) {
    if (!this.PeekOperator().Is(text))
      return false;
    this.NextOperator();
    return true;
  }

  private void ExpectOperatorText(string text) {
    var token = this.PeekOperator();
    if (!token.Is(text))
      throw this.Unexpected(token, $"'{text}'");
    this.NextOperator();
  }

  private void ExpectTermText(string text) {
    var token = this.PeekTerm();
    if (!token.Is(text))
      throw this.Unexpected(token, $"'{text}'");
    this.NextTerm();
  }

  /// <summary>The value of a reader that reads nothing.</summary>
  private static readonly PerlToken NoToken = new(PerlTokenKind.End, "", 0, 0, 0);

  private PerlToken Nothing() => NoToken;

  private bool can_start_term() => this.CanStartTerm(this.PeekTerm());

  private bool term_brace() => this.PeekTerm().Is("{");

  private bool raw_paren() => this.RawNext() == '(';

  private bool raw_bracket() => this.RawNext() is '[' or '{';

  private bool raw_dollar() => this.RawNext() == '$';

  private PerlLexer? _rawLexer;
  private int _rawAt;
  private char _raw;

  /// <summary>
  /// The next character that is no whitespace, comment or POD: the one the token at the position
  /// starts with, whatever the mode. The generated parser dispatches on it (<c>@start_char</c>) and
  /// asks again at the same position for every alternative it skips, so the last answer is kept, for
  /// the lexer it came from: an interpolated string reads its expressions with a lexer of its own.
  /// </summary>
  private char RawNext() {
    var position = this._lexer.Position;
    if (position != this._rawAt || !ReferenceEquals(this._lexer, this._rawLexer)) {
      this._raw = this._lexer.At(this._lexer.SkipSpace(position));
      this._rawAt = position;
      this._rawLexer = this._lexer;
    }

    return this._raw;
  }

  // ---------------------------------------------------------------- scopes and lexicals

  private void PushScope() => this._scope = new Scope(this._scope);

  private void PopScope() => this._scope = this._scope.Parent!;

  private PerlToken OpenScope() {
    this.PushScope();
    return NoToken;
  }

  private PerlToken CloseScope() {
    this.PopScope();
    return NoToken;
  }

  private PerlLexical Declare(char sigil, string name, PerlDeclarator kind) {
    var lexical = new PerlLexical(sigil, name, kind, this._unit, this.Package);
    this._unit.Lexicals.Add(lexical);
    this._unit.Pad.Add(lexical);
    this._scope.Pending.Add(lexical);
    return lexical;
  }

  /// <summary>Makes the lexicals declared so far visible, as perl does at the end of a statement or after a condition.</summary>
  private void Introduce() {
    foreach (var lexical in this._scope.Pending)
      this._scope.Names[lexical.PadName] = lexical;
    this._scope.Pending.Clear();
  }

  private PerlLexical? Lookup(char sigil, string name) {
    if (!IsLexicalName(name))
      return null;
    for (var scope = this._scope; scope is not null; scope = scope.Parent)
      if (scope.Names.TryGetValue(sigil + name, out var lexical))
        return lexical;
    return null;
  }

  private static bool IsLexicalName(string name)
    => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_' && name.Length > 1) && !name.Contains("::", StringComparison.Ordinal);

  private PerlVariable Variable(char sigil, string name, int line)
    => new(sigil, name, this.Lookup(sigil, name) ?? this._packageVariables.Entry(sigil, name, this.Package)) { Line = line };

  // ---------------------------------------------------------------- statements

  /// <summary>The end of the file: a <c>}</c> no block opened is refused.</summary>
  private PerlToken ReadFileEnd() {
    var token = this.PeekTerm();
    if (token.Is("}"))
      throw this.Error("unmatched right curly bracket", token.Line);
    return token;
  }

  /// <summary>The <c>{</c> of a block, which opens its scope.</summary>
  private PerlToken ReadBlockOpen() {
    var line = this.Line;
    this.ExpectTermText("{");
    this.PushScope();
    return new PerlToken(PerlTokenKind.Operator, "{", 0, 0, line);
  }

  /// <summary>The <c>}</c> of a block, which gives its scope back; the end of the file instead is refused.</summary>
  private PerlToken ReadBlockClose() {
    var token = this.PeekTerm();
    if (token.Kind == PerlTokenKind.End)
      throw this.Error("missing right curly bracket", token.Line);
    this.PopScope();
    this.ExpectTermText("}");
    return token;
  }

  private bool statement_start() {
    var token = this.PeekTerm();
    return token.Kind != PerlTokenKind.End && !token.Is("}");
  }

  private HeadInfo ReadStatementHead() => this.Head(this.PeekTerm().Line);

  private HeadInfo ReadHere() => this.Head(this.Line);

  private HeadInfo? _head;

  /// <summary>The head at a line, in the package and scope of the position: the last one made where it is equal, as a record is compared by its values.</summary>
  private HeadInfo Head(int line) {
    var package = this.Package;
    var integer = this._scope.Integer;
    if (this._head is { } last && last.Line == line && last.Integer == integer && string.Equals(last.Package, package, StringComparison.Ordinal))
      return last;

    return this._head = new(line, package, integer);
  }

  private static readonly HashSet<string> _statementKeywords = new(StringComparer.Ordinal) {
    "if", "unless", "while", "until", "for", "foreach", "sub", "package", "use", "no", "format", "do", "eval", "my", "our",
    "local", "return", "print", "else", "elsif", "continue", "BEGIN", "END", "INIT", "CHECK", "UNITCHECK", "and", "or", "not",
    "xor", "x", "lt", "gt", "le", "ge", "eq", "ne", "cmp", "q", "qq", "qw", "qr", "qx", "m", "s", "tr", "y", "default"
  };

  private bool is_label() {
    var token = this.PeekTerm();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return false;
    if (_statementKeywords.Contains(token.Text) || token.Text.Contains("::", StringComparison.Ordinal))
      return false;
    var after = this._lexer.SkipSpace(token.End);
    return this._lexer.At(after) == ':' && this._lexer.At(after + 1) != ':';
  }

  private PerlToken? ReadPlainWord() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Word && !token.AutoQuoted ? this.NextTerm() : null;
  }

  private PerlStatement Stamped(HeadInfo head, PerlToken? label, PerlStatement? statement) {
    if (statement is null)
      return new PerlEmpty { Line = head.Line, Label = label!.Text, Package = head.Package, Integer = head.Integer };
    return statement with { Label = label?.Text ?? statement.Label, Line = head.Line, Package = head.Package, Integer = head.Integer };
  }

  private bool bare_block() {
    var token = this.PeekTerm();
    return token.Is("{") && !this.LooksLikeAnonHash(token.End, statement: true);
  }

  private void EndStatement() {
    var token = this.PeekOperator();
    if (token.Is(";")) {
      this.NextOperator();
      return;
    }
    if (token.Is("}") || token.Kind == PerlTokenKind.End)
      return;
    throw this.Unexpected(token, "an operator or ';'");
  }

  private PerlToken ReadEndStatement() {
    this.EndStatement();
    return NoToken;
  }

  private PerlToken ReadIntroduceEnd() {
    this.Introduce();
    this.EndStatement();
    return NoToken;
  }

  /// <summary>The <c>)</c> of a condition or a loop head, after which what it declared is visible.</summary>
  private PerlToken ReadCloseIntroduce() {
    this.ExpectOperatorText(")");
    this.Introduce();
    return NoToken;
  }

  /// <summary>A <c>;</c> of the C-style for, after which what the clause before declared is visible.</summary>
  private PerlToken? ReadSemicolonIntroduce() {
    var token = this.PeekOperator();
    if (!token.Is(";")) {
      this._missed = token;
      this._missedText = ";";
      return null;
    }
    this.NextOperator();
    this.Introduce();
    return token;
  }

  private PerlStatement ExpressionStatement(PerlExpr expression, Op? modifier) {
    var statement = new PerlExpressionStatement(expression);
    return modifier is null ? statement : statement with { Modifier = modifier.Operator.Text == "foreach" ? "for" : modifier.Operator.Text, ModifierExpression = modifier.Right };
  }

  // ---------------------------------------------------------------- keyword statements

  /// <summary>The word at the position, read as a term, where it is one a statement may start with (no autoquoted word).</summary>
  private PerlToken? PeekStatementWord() {
    var token = this.PeekTerm();
    return token.Kind != PerlTokenKind.Word || token.AutoQuoted ? null : token;
  }

  /// <summary>Takes the statement word <paramref name="accepted"/> says to take.</summary>
  private PerlToken? TakeStatementWord(bool accepted) => accepted ? this.NextTerm() : null;

  private PerlToken? ReadIfWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "if" or "unless" });

  private PerlToken? ReadWhileWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "while" or "until" });

  private PerlToken? ReadForWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "for" or "foreach" });

  private PerlToken? ReadNamedSubWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "sub" } word && this.NextIsIdentifier(word.End));

  private PerlToken? ReadPackageKeyword() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "package" });

  private PerlToken? ReadUseKeyword() {
    if (this.TakeStatementWord(this.PeekStatementWord() is { Text: "use" or "no" }) is not { } keyword)
      return null;
    this._uses.Push((keyword.Text == "no", keyword.Line));
    return keyword;
  }

  private PerlToken? ReadPhaseWord() {
    if (this.TakeStatementWord(this.PeekStatementWord() is { Text: "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" } phase && this.NextIs(phase.End, '{')) is not { } word)
      return null;
    this._pendingPhase = word.Text;
    return word;
  }

  private PerlToken? ReadSpecialSubWord() {
    if (this.TakeStatementWord(this.PeekStatementWord() is { Text: "AUTOLOAD" or "DESTROY" } special && this.NextIs(special.End, '{')) is not { } word)
      return null;
    this.PendSub(word.Text, word.Line, named: true);
    return word;
  }

  private PerlToken? ReadTryWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "try" } && this.Feature("try"));

  private PerlToken? ReadDeferWord() => this.TakeStatementWord(this.PeekStatementWord() is { Text: "defer" } && this.Feature("defer"));

  /// <summary>The statement words refused outright: <c>format</c>, and the switch and class keywords under their features.</summary>
  private PerlToken? RefuseStatementWord() {
    var token = this.PeekTerm();
    if (token.Kind != PerlTokenKind.Word || token.AutoQuoted)
      return null;
    switch (token.Text) {
      case "format":
        throw new PerlUnsupportedException("format", token.Line);
      case "given" or "when" or "default" when this.Feature("switch"):
        throw new PerlUnsupportedException($"the switch feature ({token.Text})", token.Line);
      case "class" or "field" or "method" or "ADJUST" when this.Feature("class"):
        throw new PerlUnsupportedException($"the class feature ({token.Text})", token.Line);
    }
    return null;
  }

  private bool NextIsIdentifier(int position) {
    var at = this._lexer.SkipSpace(position);
    var c = this._lexer.At(at);
    return PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && this._lexer.At(at + 1) == ':';
  }

  private bool NextIs(int position, char c) => this._lexer.At(this._lexer.SkipSpace(position)) == c;

  private PerlStatement IfStatement(PerlToken word, PerlExpr condition, PerlBlock body, IReadOnlyList<IfClause> elsifs, PerlBlock? otherwise) {
    var clauses = new List<(PerlExpr, PerlBlock)> { (condition, body) };
    foreach (var clause in elsifs)
      clauses.Add((clause.Condition, clause.Body));
    return new PerlIf(clauses, otherwise, word.Text == "unless");
  }

  // ---------------------------------------------------------------- for

  private bool _forVariables;
  private PerlDeclarator _loopDeclarator;
  private bool _loopClosed;

  /// <summary>The token after <c>for</c>: a reference alias is refused; no loop variable is known yet.</summary>
  private PerlToken ReadForHead() {
    var token = this.PeekTerm();
    this._forVariables = false;
    if (token.Is("\\"))
      throw new PerlUnsupportedException("foreach with a reference alias (refaliasing)", token.Line);
    return token;
  }

  private static bool IsDeclaratorWord(PerlToken token)
    => token.Kind == PerlTokenKind.Word && token.Text is "my" or "our" or "state" or "CORE::my" or "CORE::our" or "CORE::state" && !token.AutoQuoted;

  private PerlToken? ReadLoopDeclarator() {
    var token = this.PeekTerm();
    if (!IsDeclaratorWord(token))
      return null;
    this._loopDeclarator = this.DeclaratorOf(token.Text);
    this._loopClosed = false;
    return this.NextTerm();
  }

  private PerlToken? ReadLoopScalar() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Variable && token.Sigil == '$' ? this.NextTerm() : null;
  }

  private PerlVariable ReadLoopVariable() {
    var token = this.NextTerm();
    if (token.Kind != PerlTokenKind.Variable || token.Sigil != '$' || !IsLexicalName(token.Text))
      throw this.Unexpected(token, "a scalar loop variable");
    var lexical = this.Declare('$', token.Text, this._loopDeclarator);
    return new PerlVariable('$', token.Text, lexical) { Line = token.Line };
  }

  private PerlDeclarator DeclaratorOf(string word) => word.Replace("CORE::", "", StringComparison.Ordinal) switch {
    "my" => PerlDeclarator.My,
    "our" => PerlDeclarator.Our,
    _ => PerlDeclarator.State
  };

  private bool loop_open() => !this._loopClosed;

  private LoopItem LoopEntry(PerlVariable variable, PerlToken? separator) {
    if (separator is null)
      this._loopClosed = true;
    return new LoopItem(variable);
  }

  private List<PerlVariable> Variables(IReadOnlyList<LoopItem> items) {
    var variables = new List<PerlVariable>();
    foreach (var item in items)
      if (item.Variable is { } variable)
        variables.Add(variable);
    return variables;
  }

  private LoopVariablesInfo LoopVariablesOf(PerlDeclarator? declarator, List<PerlVariable> variables) {
    this._forVariables = variables.Count > 0;
    return new LoopVariablesInfo(declarator, variables);
  }

  private bool for_list() => this._forVariables;

  private PerlStatement ForStatement(PerlToken head, LoopVariablesInfo? variables, ForRestInfo rest) {
    if (rest.CStyle)
      return new PerlCFor(rest.Init, rest.Condition, rest.Step, rest.Body);
    var empty = new PerlList([]) { Parenthesized = true, Line = head.Line };
    if (variables is { Variables.Count: > 0 })
      return new PerlForeach(variables.Variables, variables.Declarator, rest.List ?? empty, rest.Body, rest.Continue);
    return new PerlForeach([], null, rest.Init ?? empty, rest.Body, rest.Continue);
  }

  // ---------------------------------------------------------------- phase blocks, try, package

  private string _pendingPhase = "";
  private readonly Stack<(string Phase, PerlUnit Saved)> _phases = new();

  private bool phase_block() {
    if (this._pendingSubName is not ("BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK") || !this.NextIs(this._lexer.Position, '{'))
      return false;
    this._pendingPhase = this._pendingSubName;
    return true;
  }

  private PerlToken OpenPhase() {
    this._phases.Push((this._pendingPhase, this._unit));
    this._unit = new PerlUnit(this._pendingPhase, this._unit);
    return NoToken;
  }

  private PerlStatement ClosePhase(PerlBlock body) {
    var (phase, saved) = this._phases.Pop();
    if (phase is "BEGIN" or "UNITCHECK" or "CHECK")
      this.FollowBegin(body);
    this._unit = saved;
    return new PerlPhaseBlock(phase, body);
  }

  /// <summary>
  /// What a BEGIN block may define for the rest of the parse: the subs of a file of perl's test harness
  /// it requires; anything it loads, evaluates or assigns to a glob may define subs the parse cannot see.
  /// </summary>
  private void FollowBegin(PerlBlock body) {
    foreach (var node in PerlWalk.Descendants(body)) {
      switch (node) {
        case PerlCall { Name: "require" or "do", Arguments: [PerlString { Bareword: false } file] } when PerlPragmas.Harness(file.Value) is { } subs:
          foreach (var (name, prototype) in subs)
            this._subs[this.Qualify(name)] = new KnownSub(prototype, true);
          break;
        case PerlCall { Name: "require" or "do" or "eval" or "evalbytes" }:
        case PerlCall { Builtin: false } call when !_harmlessAtBegin.Contains(call.Name):
        case PerlMethodCall:
        case PerlAssign { Target: PerlVariable { Sigil: '*' } or PerlDeref { Sigil: '*' } }:
        case PerlUse:
          this._beginCode = true;
          break;
      }
    }
  }

  /// <summary>Subs of the test harness a BEGIN block calls that define nothing (plans, skips, the include path, test output).</summary>
  private static readonly HashSet<string> _harmlessAtBegin = new(StringComparer.Ordinal) {
    "plan", "skip_all", "skip_all_if_miniperl", "skip_all_without_dynamic_extension", "skip_all_without_perlio", "skip_all_without_config",
    "skip_all_without_unicode_tables", "set_up_inc", "is_miniperl", "diag", "note", "ok", "is", "pass", "fail", "BAIL_OUT", "watchdog"
  };

  private PerlVariable ReadCatchVariable() {
    var token = this.NextTerm();
    if (token.Kind != PerlTokenKind.Variable || token.Sigil != '$' || !IsLexicalName(token.Text))
      throw this.Unexpected(token, "a scalar variable");
    var lexical = this.Declare('$', token.Text, PerlDeclarator.My);
    return new PerlVariable('$', token.Text, lexical) { Line = token.Line };
  }

  private PerlStatement TryStatement(PerlBlock body, CatchInfo? catcher, PerlBlock? final) {
    if (catcher is null && final is null)
      throw this.Error("try requires catch or finally", this.Line);
    return new PerlTry(body, catcher?.Variable, catcher?.Body, final);
  }

  private string _packageName = "";

  private PerlToken ReadPackageName() {
    var name = this.ReadIdentifier() ?? throw this.Error("package name expected", this.Line);
    this._packageName = name;
    return new PerlToken(PerlTokenKind.Word, name, 0, 0, 0);
  }

  private PerlToken? ReadPackageVersion() {
    var token = this.PeekTerm();
    return token.Kind is PerlTokenKind.Number or PerlTokenKind.Version ? this.NextTerm() : null;
  }

  private PerlToken OpenPackageScope() {
    this.PushScope();
    this._scope.Package = this._packageName;
    return NoToken;
  }

  private PerlStatement PackageStatement(PerlToken name, PerlToken? version, PackageInfo rest) {
    if (rest.Body is null)
      this._scope.Package = name.Text;
    return new PerlPackage(name.Text, version?.Text, rest.Body);
  }

  /// <summary>Reads an identifier at the position directly, without the term/operator lexing; <see langword="null"/> if none.</summary>
  private string? ReadIdentifier() {
    var start = this._lexer.SkipSpace(this._lexer.Position);
    var c = this._lexer.At(start);
    if (c == '\'' && this.Feature("apostrophe_as_package_separator") && PerlLexer.IsIdentifierStart(this._lexer.At(start + 1), this._scope.Utf8)) {
      var rest = this._lexer.ScanIdentifier(start + 1);
      this._lexer.Position = rest;
      return "main::" + this._lexer.IdentifierText(start + 1, rest);
    }
    if (!(PerlLexer.IsIdentifierStart(c, this._scope.Utf8) || c == ':' && this._lexer.At(start + 1) == ':'))
      return null;
    var end = this._lexer.ScanIdentifier(start);
    this._lexer.Position = end;
    var text = this._lexer.IdentifierText(start, end);
    return text.StartsWith("::", StringComparison.Ordinal) ? "main" + text : text;
  }

  // ---------------------------------------------------------------- embedded code

  /// <summary>Parses the code at <c>[start, end)</c> of a text: an expression, or with <paramref name="block"/> statements whose last value counts.</summary>
  private PerlExpr ParseEmbedded(PerlText text, int start, int end, bool block) {
    var saved = this._lexer;
    var mode = this.Mode;
    this._lexer = new PerlLexer(text, start, end, this, nested: true);
    this.Mode = OperatorMode;
    try {
      var line = this._lexer.Line;
      if (block) {
        this.PushScope();
        var statements = this.Statements_rule()!;
        this.ReadFileEnd();
        this.PopScope();
        return new PerlDoBlock(new PerlBlock(statements) { Line = line }) { Line = line };
      }
      var expression = this.Expression_rule()!;
      var token = this.PeekOperator();
      if (token.Kind != PerlTokenKind.End)
        throw this.Unexpected(token, "the end of the interpolated expression");
      return expression;
    } finally {
      this._lexer = saved;
      this.Mode = mode;
    }
  }

}
