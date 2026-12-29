using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.C.Syntax;

/// <summary>
/// The parser of C17, generated from <c>c.pgram</c> - the productions of ISO/IEC 9899:2018 - into
/// <c>CGrammarParser.g.cs</c>. This is the hand-written half: the lexer as the token source, the
/// scopes that decide which identifiers are typedef names, the scans ahead that decide between a
/// declaration and a statement, a cast and a parenthesized expression, the places and messages of
/// clang's syntax errors, and the helpers the actions build the tree with.
/// </summary>
public sealed partial class CGrammarParser {

  /// <summary>The rules a parse may nest: deeper than clang's 2048 braces need, so that only a source nested past any real one is refused.</summary>
  public new const int MaxNesting = 100_000;

  /// <summary>The stack of the thread a parse runs on, enough for <see cref="MaxNesting"/> levels.</summary>
  public const int ParseStackSize = 256 * 1024 * 1024;

  private static readonly HashSet<string> _typeKeywords = new(StringComparer.Ordinal) {
    "void", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "_Bool", "_Complex", "_Imaginary"
  };

  private static readonly HashSet<string> _qualifiers = new(StringComparer.Ordinal) { "const", "restrict", "volatile", "_Atomic" };

  private static readonly HashSet<string> _storageClasses = new(StringComparer.Ordinal) { "typedef", "extern", "static", "_Thread_local", "auto", "register" };

  private static readonly HashSet<string> _functionSpecifiers = new(StringComparer.Ordinal) { "inline", "_Noreturn" };

  private static readonly HashSet<string> _tagKeywords = new(StringComparer.Ordinal) { "struct", "union", "enum" };

  /// <summary>The spellings C23 makes keywords or predefined constants, which C17 reads as identifiers: where one is used undeclared, the grammar names it.</summary>
  private static readonly HashSet<string> _c23Names = new(StringComparer.Ordinal) {
    "true", "false", "nullptr", "static_assert", "typeof", "typeof_unqual", "alignof", "alignas", "bool", "constexpr", "thread_local"
  };

  /// <summary>What may follow the identifier of a declarator, after which clang reads a declaration without a type specifier rather than an unknown type.</summary>
  private static readonly HashSet<string> _afterDeclaratorName = new(StringComparer.Ordinal) { "[", "(", ")", ",", ";", "=", ":" };

  /// <summary>The punctuators that may follow the body of a structure, union or enumeration (clang's isValidAfterTypeSpecifier, in C).</summary>
  private static readonly HashSet<string> _afterTagBody = new(StringComparer.Ordinal) { ";", "*", "&", "&&", ")", "(", ",", "[", "...", ":", "}" };

  /// <summary>The keywords that may follow the body of a tag, unless a type specifier comes after them.</summary>
  private static readonly HashSet<string> _keywordsAfterTagBody = new(StringComparer.Ordinal) {
    "const", "volatile", "restrict", "_Atomic", "inline", "static", "extern", "typedef", "register", "auto"
  };

  /// <summary>The binary operators by their precedence, the tightest highest (§6.5.5 to §6.5.14).</summary>
  private static readonly Dictionary<string, int> _precedence = new(StringComparer.Ordinal) {
    ["*"] = 10, ["/"] = 10, ["%"] = 10, ["+"] = 9, ["-"] = 9, ["<<"] = 8, [">>"] = 8, ["<"] = 7, [">"] = 7, ["<="] = 7, [">="] = 7,
    ["=="] = 6, ["!="] = 6, ["&"] = 5, ["^"] = 4, ["|"] = 3, ["&&"] = 2, ["||"] = 1
  };

  private readonly List<(int TokenIndex, string Header)> _includes;

  /// <summary>The scopes the parse is in, innermost on top: per name, whether a typedef declares it (§6.2.1).</summary>
  private readonly Stack<CScope> _scopes = new([new CScope()]);

  /// <summary>The declarations the parse is inside, innermost on top: where their specifiers start, and the specifiers once read.</summary>
  private readonly Stack<DeclarationFrame> _declarations = new();

  /// <summary>The declarator a declaration declared last, and the position just after it.</summary>
  private DeclaratorInfo? _lastDeclarator;

  private int _lastDeclaratorEnd = -1;

  /// <summary>Where a declarator that wants a name has a bracket instead, while its suffixes are read.</summary>
  private CPosition? _namelessAt;

  private readonly List<CToken> _tokens;

  private CGrammarParser(CLexed lexed) : base(new ListSource(lexed.Tokens)) {
    this._tokens = lexed.Tokens;
    this._includes = lexed.Includes;
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Parses a translation unit on a thread of its own with a stack of <see cref="ParseStackSize"/>.</summary>
  /// <param name="text">The source.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="CSyntaxException">clang refuses the source, or the grammar does not read it: the first error by its place.</exception>
  public static CNode Parse(string text) => OnItsOwnStack(text, parser => parser.ParseTranslationUnit());

  /// <summary>Parses one expression, as the tests read them.</summary>
  /// <param name="text">The expression.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="CSyntaxException">The text is not one expression.</exception>
  public static CNode ParseOneExpression(string text) => OnItsOwnStack(text, parser => {
    var expression = parser.ParseExpression();
    return parser.Peek().Kind == CTokenKind.End ? expression : throw parser.Error(parser.Peek().At, "one expression expected");
  });

  /// <summary>
  /// Runs a parse and reports what clang reports first: the parse's error, or a lexical error or a
  /// construct outside the subset the lexer found before it, which wins a tie.
  /// </summary>
  private static CNode OnItsOwnStack(string text, Func<CGrammarParser, CNode?> parse) {
    var lexed = CLexer.Tokens(text);
    CNode? tree = null;
    CGrammarParser? parser = null;
    ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() => {
      try {
        parser = new CGrammarParser(lexed);
        tree = parse(parser);
      } catch (CSyntaxException exception) {
        failure = ExceptionDispatchInfo.Capture(parser!.Recovered(exception));
      }
    }, ParseStackSize);
    thread.Start();
    thread.Join();
    var first = lexed.Issues.MinBy(issue => issue.At);
    if (failure?.SourceException is CSyntaxException error && (first is null || error.At < first.At))
      failure.Throw();

    return first is null ? tree! : throw first;
  }

  /// <summary>
  /// The error clang reports first where it recovers from the one the parse stopped at and reports
  /// another before it: a declarator that wanted a name where a bracket was, once its suffixes are
  /// read, unless they failed at a closing brace; and a declarator in parentheses without a type at
  /// its name, unless the parse stopped at a function body.
  /// </summary>
  private CSyntaxException Recovered(CSyntaxException error) {
    if (error.OutsideSubset)
      return error;

    foreach (var expansion in this._expansions)
      if (error.At == expansion.Close)
        return this.Error(expansion.Name, error.Reason);

    var stoppedAt = this._tokens.Find(token => token.At == error.At);
    if (this._namelessAt is { } bracket && stoppedAt?.Text != "}")
      return this.Error(bracket, "expected identifier or '('");

    var name = this._declarations.Select(frame => frame.ImplicitName).FirstOrDefault(name => name is not null);
    if (name is null || error.At <= name.At)
      return error;

    var functionBody = stoppedAt?.Text == "{" && this._tokens[this._tokens.IndexOf(name) + 1].Text == "(";
    return functionBody ? error : this.ImplicitInt(name);
  }

  /// <summary>The tokens of the lexer, the last one, the end, again after it.</summary>
  private sealed class ListSource(List<CToken> tokens) : ITokenSource<CToken> {

    private int _next;

    public CToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  /// <summary>A declaration being read: where its specifiers start, and the specifiers once they are read.</summary>
  private sealed class DeclarationFrame(int start) {

    public int Start { get; } = start;

    public CNode? Specifiers { get; set; }

    /// <summary>How many declarators of the declaration were read.</summary>
    public int Declarators { get; set; }

    /// <summary>The name of a declarator in parentheses of this declaration without a type, once read.</summary>
    public CToken? ImplicitName { get; set; }

    /// <summary>Whether the declaration declares members of a structure or union.</summary>
    public bool Member { get; set; }

    /// <summary>How many parentheses of declarators the parse is inside in this declaration.</summary>
    public int Nesting { get; set; }

  }

  // ---------------------------------------------------------------------------------------------
  // The tokens the grammar reads by method, and its literals

  private CToken? Name() => this.Take(this.Peek().Kind == CTokenKind.Identifier);

  private CToken Here() => this.Peek();

  private CToken? BinaryOperator() => this.Take(this.Peek() is { Kind: CTokenKind.Symbol } token && _precedence.ContainsKey(token.Text));

  private CToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    var token = this.Peek();
    this.Mark++;
    return token;
  }

  /// <inheritdoc/>
  protected override CToken? ExpectKeyword(string text) => this.Peek().Kind == CTokenKind.Keyword ? this.ExpectText(text) : this.Take(false);

  /// <inheritdoc/>
  protected override CToken? ExpectOperator(string text) => this.Peek().Kind == CTokenKind.Symbol ? this.ExpectText(text) : this.Take(false);

  private bool Is(int index, string text) => this.TokenAt(index) is { Kind: CTokenKind.Symbol or CTokenKind.Keyword } token && token.Text == text;

  private bool IsName(int index) => this.TokenAt(index).Kind == CTokenKind.Identifier;

  // ---------------------------------------------------------------------------------------------
  // The hooks: declarations, scopes, function bodies and parameter lists

  private void EnterDecl() => this._declarations.Push(new(this.Mark));

  private void LeaveDecl() => this._declarations.Pop();

  private void EnterNest() => ++this._declarations.Peek().Nesting;

  private void LeaveNest() => --this._declarations.Peek().Nesting;

  private void EnterScope() => this._scopes.Push(new());

  private void LeaveScope() => this._scopes.Pop();

  /// <summary>The body of a function definition is in the scope of its parameters (§6.2.1 ¶4).</summary>
  private void EnterBody() => this._scopes.Push(this._lastDeclarator!.Parameters!);

  private void LeaveBody() => this._scopes.Pop();

  private void EnterParams() => this._scopes.Push(new());

  private void LeaveParams() => this.LastParameters = this._scopes.Pop();

  /// <summary>The scope of the parameter list read last, which a function definition's body enters.</summary>
  private CScope? LastParameters { get; set; }

  // ---------------------------------------------------------------------------------------------
  // Names: typedef names and ordinary identifiers

  /// <summary>Whether the identifier at an index names a type there: a typedef of a scope the parse is in that no inner declaration hides, or of a standard header included before it.</summary>
  private bool IsTypedefName(int index) {
    var token = this.TokenAt(index);
    if (token.Kind != CTokenKind.Identifier)
      return false;

    foreach (var scope in this._scopes)
      if (scope.Names.TryGetValue(token.Text, out var typedefName))
        return typedefName;

    foreach (var (tokenIndex, header) in this._includes)
      if (tokenIndex <= index && CStandardHeaders.TypedefsOf(header).Contains(token.Text))
        return true;

    return false;
  }

  private bool IsDeclared(string name) => this._scopes.Any(scope => scope.Names.ContainsKey(name));

  private void DeclareName(CToken name, bool typedefName) => this._scopes.Peek().Names[name.Text] = typedefName;

  // ---------------------------------------------------------------------------------------------
  // The scans ahead: pure reads of the tokens

  /// <summary>Whether the token at an index starts declaration specifiers (§6.7).</summary>
  private bool DeclarationSpecifierAt(int index) {
    var token = this.TokenAt(index);
    return token.Kind == CTokenKind.Keyword && (_typeKeywords.Contains(token.Text) || _qualifiers.Contains(token.Text) || _storageClasses.Contains(token.Text)
      || _functionSpecifiers.Contains(token.Text) || _tagKeywords.Contains(token.Text) || token.Text == "_Alignas") || this.IsTypedefName(index);
  }

  /// <summary>Whether the token at an index starts a type name: a type specifier or qualifier (§6.7.7).</summary>
  private bool TypeNameAt(int index) {
    var token = this.TokenAt(index);
    return token.Kind == CTokenKind.Keyword && (_typeKeywords.Contains(token.Text) || _qualifiers.Contains(token.Text) || _tagKeywords.Contains(token.Text))
      || this.IsTypedefName(index);
  }

  /// <summary>The index of the parenthesis that closes the one at an index, or -1 where the source ends first.</summary>
  private int ClosingParenthesis(int index) {
    var depth = 0;
    for (; this.TokenAt(index).Kind != CTokenKind.End; ++index) {
      if (this.Is(index, "("))
        ++depth;
      else if (this.Is(index, ")") && --depth == 0)
        return index;
    }

    return -1;
  }

  /// <summary>Whether a type specifier stands between two indexes of specifiers: a keyword, a tag, <c>_Atomic(</c> or a typedef name, the parentheses of <c>_Alignas</c> skipped.</summary>
  private bool TypeSpecifierBetween(int from, int to) {
    for (var index = from; index < to; ++index) {
      var token = this.TokenAt(index);
      if (token.Kind == CTokenKind.Identifier || token.Kind == CTokenKind.Keyword && (_typeKeywords.Contains(token.Text) || _tagKeywords.Contains(token.Text))
          || this.Is(index, "_Atomic") && this.Is(index + 1, "("))
        return true;

      if (this.Is(index, "_Alignas") && this.Is(index + 1, "(")) {
        var close = this.ClosingParenthesis(index + 1);
        index = Math.Max(close, index);
      }
    }

    return false;
  }

  private bool specifiers_ahead() => this.DeclarationSpecifierAt(this.Mark);

  private bool type_name_here() => this.TypeNameAt(this.Mark);

  /// <summary>A typedef name in specifiers is a type specifier only where no other came before it (clang's DeclSpec, "unsigned T;").</summary>
  private bool typedef_name_specifier()
    => this.IsTypedefName(this.Mark) && !this.TypeSpecifierBetween(this._declarations.Peek().Start, this.Mark);

  private bool atomic_type_ahead() => this.Is(this.Mark + 1, "(");

  private bool attribute_ahead() => this.Is(this.Mark, "[") && this.Is(this.Mark + 1, "[");

  private bool label_ahead() => this.IsName(this.Mark) && this.Is(this.Mark + 1, ":");

  private bool star_size() => this.Is(this.Mark + 1, "]");

  /// <summary>A parenthesized type name that a cast operand follows: what follows its parenthesis is no brace, which would make it a compound literal.</summary>
  private bool cast_ahead() {
    if (!this.Is(this.Mark, "(") || !this.TypeNameAt(this.Mark + 1))
      return false;

    var close = this.ClosingParenthesis(this.Mark);
    return close < 0 || !this.Is(close + 1, "{");
  }

  /// <summary>A parenthesized type name and a brace: a compound literal (§6.5.2.5).</summary>
  private bool compound_literal_ahead() {
    if (!this.Is(this.Mark, "(") || !this.TypeNameAt(this.Mark + 1))
      return false;

    var close = this.ClosingParenthesis(this.Mark);
    return close > 0 && this.Is(close + 1, "{");
  }

  /// <summary>
  /// In a declarator that may leave out its name, a parenthesis groups a declarator unless a
  /// parenthesis or declaration specifiers follow it, which make it a parameter list (§6.7.7 ¶2, clang's ParseParenDeclarator).
  /// </summary>
  private bool nested_declarator_ahead() => this.Is(this.Mark, "(") && !this.Is(this.Mark + 1, ")") && !this.DeclarationSpecifierAt(this.Mark + 1);

  /// <summary>An identifier list (§6.7.6.3): a name that is no typedef name, and a comma or the parenthesis after it.</summary>
  private bool identifier_list_ahead() => this.IsName(this.Mark) && !this.IsTypedefName(this.Mark) && (this.Is(this.Mark + 1, ",") || this.Is(this.Mark + 1, ")"));

  /// <summary>In a block, two names, the first neither a type nor declared: clang's error at the first.</summary>
  private bool unknown_type_ahead() => this.IsName(this.Mark) && !this.IsTypedefName(this.Mark) && !this.IsDeclared(this.TokenAt(this.Mark).Text) && this.IsName(this.Mark + 1);

  /// <summary>A name that is no type, then what no declarator's name takes: clang reads the name as an unknown type (its ParseImplicitInt).</summary>
  private bool unknown_type_here() => this.IsName(this.Mark) && !this.IsTypedefName(this.Mark) && !this.FollowsDeclaratorName(this.Mark + 1);

  /// <summary>After specifiers without a type specifier, an unknown type.</summary>
  private bool unknown_type_name() => this.LacksType() && this.unknown_type_here();

  private bool FollowsDeclaratorName(int index) => this.TokenAt(index) is { Kind: CTokenKind.Symbol } token && _afterDeclaratorName.Contains(token.Text);

  /// <summary>What starts a declarator without specifiers before it: a pointer, a parenthesis, or a name that a declarator's name may be.</summary>
  private bool implicit_declaration_ahead() => this.Is(this.Mark, "*") || this.Is(this.Mark, "(") || this.IsName(this.Mark) && !this.IsTypedefName(this.Mark) && this.FollowsDeclaratorName(this.Mark + 1);

  private bool implicit_parameter_ahead() => this.implicit_declaration_ahead();

  private bool member_without_specifiers() => this.IsName(this.Mark) || this.Is(this.Mark, "*") || this.Is(this.Mark, "(") || this.Is(this.Mark, "[") || this.Is(this.Mark, ":");

  private bool member_declarator_ahead() => this.IsName(this.Mark) || this.Is(this.Mark, "*") || this.Is(this.Mark, "(") || this.Is(this.Mark, ":");

  /// <summary>
  /// What follows a comma between declarators starts one; else clang's missing semicolon. On a line of
  /// its own, it must also look like a declarator (clang's MightBeDeclarator) or clang takes the comma
  /// for a mistyped semicolon.
  /// </summary>
  private bool declarator_start() {
    var token = this.Peek();
    var comma = this.TokenAt(this.Mark - 1);
    var mightBe = this.Is(this.Mark, "*") || this.Is(this.Mark, "(") || this.IsName(this.Mark) && this.FollowsDeclaratorName(this.Mark + 1);
    if (token.At.Line > comma.EndAt.Line && !mightBe)
      throw this.Error(comma.At, "expected ';' at end of declaration");

    return this.IsName(this.Mark) || this.Is(this.Mark, "*") || this.Is(this.Mark, "(") || this.Is(this.Mark, "[");
  }

  /// <summary>Where the run of prefix increments and decrements before the parse's place starts: clang reports their missing operand there.</summary>
  private CPosition IncrementChainStart() {
    var index = this.Mark - 1;
    while (index > 0 && this.TokenAt(index - 1) is { Kind: CTokenKind.Symbol, Text: "++" or "--" })
      --index;

    return this.TokenAt(index).At;
  }

  /// <summary>Two enumerators without a comma between them: clang's error after the first.</summary>
  private bool enumerator_separated() => !this.IsName(this.Mark) ? true : throw this.Error(this.AfterPrevious, "missing ',' between enumerators");

  /// <summary>A member's specifiers have no storage class and no function specifier: clang reads them as those of a type name.</summary>
  private bool member_specifiers_valid() {
    var wrong = this._declarations.Peek().Specifiers!.Children.FirstOrDefault(child => child.Kind is CKind.StorageClass or CKind.FunctionSpecifier);
    return wrong is null ? true
      : throw this.Error(wrong.At, $"type name does not allow {(wrong.Kind == CKind.StorageClass ? "storage class" : "function specifier")} to be specified");
  }

  private bool member_frame() {
    this._declarations.Peek().Member = true;
    return true;
  }

  /// <summary>After one element designator, no '=' and no further designator: GNU's form without '='.</summary>
  private bool gnu_designation() => this.Is(this.Mark - 1, "]") && !(this.Peek() is { Kind: CTokenKind.Symbol, Text: "=" or "[" or "." });

  /// <summary>The macros <c>va_arg</c> and <c>offsetof</c> being read: where each is named, and where its closing parenthesis is.</summary>
  private readonly Stack<(CPosition Name, CPosition Close)> _expansions = new();

  /// <summary>
  /// A macro of two arguments, <c>va_arg</c> or <c>offsetof</c>: without them clang does not expand it
  /// and refuses the name; expanded, an error at its closing parenthesis - the one of the macro's
  /// body - is clang's at the name.
  /// </summary>
  private bool macro_call() {
    var name = this.TokenAt(this.Mark - 1);
    var close = this.Is(this.Mark, "(") ? this.ClosingParenthesis(this.Mark) : -1;
    var commas = 0;
    for (int index = this.Mark + 1, depth = 0; index < close; ++index) {
      depth += this.Is(index, "(") ? 1 : this.Is(index, ")") ? -1 : 0;
      commas += depth == 0 && this.Is(index, ",") ? 1 : 0;
    }

    if (commas != 1)
      throw this.Error(name.At, $"use of undeclared identifier '{name.Text}'");

    this._expansions.Push((name.At, this.TokenAt(close).At));
    return true;
  }

  private CNode Expanded(CNode node) {
    this._expansions.Pop();
    return node;
  }

  private int _switches;

  private void EnterSwitch() => ++this._switches;

  private void LeaveSwitch() => --this._switches;

  /// <summary>An expression a colon follows in a switch: clang's missing <c>case</c>, at the expression.</summary>
  private bool case_present() => !(this._switches > 0 && this.Is(this.Mark, ":")) ? true : throw this.Error(this._statementStart, "expected 'case' keyword before expression");

  private CPosition _statementStart;

  /// <summary>Notes where an expression statement starts; expression statements do not nest in C.</summary>
  private bool statement_here() {
    this._statementStart = this.Peek().At;
    return true;
  }

  /// <summary>Whether the declaration being read has no type specifier: no specifiers, or none of them a type (§6.7.2 ¶2).</summary>
  private bool LacksType() => this._declarations.Peek().Specifiers is not { } specifiers || !HasType(specifiers);

  /// <summary>The name of a declarator outside parentheses in a declaration without a type: clang's error at the name, whatever follows it.</summary>
  private bool typed_name() {
    if (!this.LacksType())
      return true;

    var name = this.TokenAt(this.Mark - 1);
    if (this._declarations.Peek().Nesting == 0)
      throw this.ImplicitInt(name);

    this._declarations.Peek().ImplicitName = name;
    return true;
  }

  /// <summary>A bracket where a declarator's name belongs: clang reads the suffixes, then reports the name missing.</summary>
  private bool nameless_bracket() {
    if (!this.Is(this.Mark, "["))
      return false;

    if (this._declarations.Peek() is { Member: true, Nesting: 0 })
      throw this.Error(this.Peek().At, "expected member name or ';' after declaration specifiers");

    this._namelessAt = this.Peek().At;
    return true;
  }

  /// <summary>Suffixes read where a name was wanted: clang reports the name at the bracket without a type specifier, after the suffixes with one.</summary>
  private CSyntaxException Nameless() {
    var bracket = this._namelessAt!.Value;
    var at = this.LacksType() || this._tokens.FindIndex(token => token.At == bracket) is var index and > 0 && (this._tokens[index - 1].Text == "," || this._tokens[index - 1].Text == "*" && this._declarations.Peek().Nesting == 0) ? bracket : this.Peek().At;
    this._namelessAt = null;
    return this.Error(at, "expected identifier or '('");
  }

  /// <summary>Specifiers without a declarator have a type specifier; else clang's error where the declarator would be.</summary>
  private bool type_present() => !this.LacksType() ? true : throw this.Error(this.Peek().At, ImplicitIntMessage);

  /// <summary>The specifiers of a parameter: no storage class but <c>register</c> (§6.7.6.3 ¶2), and no unknown type after them.</summary>
  private bool parameter_specifiers_valid() {
    var storage = this._declarations.Peek().Specifiers!.Children.FirstOrDefault(child => child is { Kind: CKind.StorageClass } && child.Text != "register");
    if (storage is not null)
      throw this.Error(storage.At, "invalid storage class specifier in function declarator");

    return !this.unknown_type_name() ? true : throw this.UnknownTypeName();
  }

  /// <summary>A comma continues an expression unless what follows it starts none (clang's isNotExpressionStart): a brace, a statement keyword, a declaration specifier keyword.</summary>
  private bool comma_continues() {
    var token = this.Peek();
    return !(token.Kind == CTokenKind.Symbol && token.Text is "{" or "}"
      || token.Kind == CTokenKind.Keyword && (token.Text is "for" or "while" or "if" or "else" or "goto" || this.DeclarationSpecifierAt(this.Mark)));
  }

  private bool function_body_ahead() => this.Is(this.Mark, "{") && this._lastDeclarator is { IsFunction: true };

  private static bool HasType(CNode specifiers)
    => specifiers.Children.Any(child => child.Kind is CKind.TypeSpecifier or CKind.TypedefName or CKind.Struct or CKind.Union or CKind.Enum or CKind.Atomic);

  private static bool HasTypedef(CNode? specifiers) => specifiers is not null && specifiers.Children.Any(child => child is { Kind: CKind.StorageClass, Text: "typedef" });

  // ---------------------------------------------------------------------------------------------
  // The errors, at clang's places

  private CSyntaxException Error(CPosition at, string message) => new(message, at);

  private CSyntaxException Outside(CToken at, string construct) => new(construct, at.At, outsideSubset: true);

  /// <summary>Where clang's ExpectAndConsume reports a missing token: just after the token before.</summary>
  private CPosition AfterPrevious => this.TokenAt(Math.Max(this.Mark - 1, 0)).EndAt;

  /// <summary>
  /// A token clang's ExpectAndConsume wants, at the end of the token before; a colon where it wants a
  /// semicolon, or a semicolon where it wants a colon, is the common typo it reports at the token.
  /// </summary>
  private CSyntaxException ExpectedAfterPrevious(string what)
    => this.Error(what.StartsWith("';'", StringComparison.Ordinal) && this.Is(this.Mark, ":") || what.StartsWith("':'", StringComparison.Ordinal) && this.Is(this.Mark, ";") ? this.Peek().At : this.AfterPrevious, "expected " + what);

  private CSyntaxException ExpectedHere(string what) => this.Error(this.Peek().At, "expected " + what);

  /// <summary>A token that must follow: those clang's ExpectAndConsume asks for at the end of the token before, a closing one at the token that is there.</summary>
  protected override Exception ForcedTokenMissing(string expected)
    => expected is ";" ? this.Extraneous() ?? this.ExpectedAfterPrevious("';'")
      : expected is "(" or "," or ":" or "=" ? this.ExpectedAfterPrevious($"'{expected}'") : this.ExpectedHere($"'{expected}'");

  /// <summary>A construct that must follow, in clang's words for the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "UnitEnd" => this.TopLevelError(),
    "DeclaredName" or "DirectDeclarator" => this.ExpectedHere("identifier or '('"),
    "NextMemberDeclarator" => this.Peek() is { Kind: CTokenKind.Symbol, Text: ";" or "}" or "," } ? this.ExpectedHere("member name or ';' after declaration specifiers") : this.ExpectedAfterPrevious("';' at end of declaration list"),
    "StaticAssertParen" => this.ExpectedHere("'('"),
    "ForNextDeclarator" => this.ExpectedHere("identifier or '('"),
    "NextDeclarator" => this.Peek() is { Kind: CTokenKind.Symbol, Text: ";" or "," or ")" or "]" or ":" } ? this.ExpectedHere("identifier or '('") : this.ExpectedAfterPrevious(this._scopes.Count == 1 ? "';' after top level declarator" : "';' at end of declaration"),
    "TopEnd" => this.TopEnd(),
    "BlockEnd" => this.Extraneous() ?? this.ExpectedAfterPrevious("';' at end of declaration"),
    "MemberEnd" => this.ExpectedAfterPrevious("';' at end of declaration list"),
    "ParameterDeclaration" => this.ExpectedHere("parameter declarator"),
    "ParameterClose" => this.ExpectedHere("')'"),
    "CompoundClose" or "InitializerClose" or "StructClose" or "EnumClose" => this.ExpectedHere("'}'"),
    "IfParen" => this.ExpectedHere("'(' after 'if'"),
    "SwitchParen" => this.ExpectedHere("'(' after 'switch'"),
    "WhileParen" => this.ExpectedHere("'(' after 'while'"),
    "ForParen" => this.ExpectedHere("'(' after 'for'"),
    "ForSemicolon" => this.ExpectedHere("';' in 'for' statement specifier"),
    "ExpressionSemicolon" => this.Extraneous() ?? this.ExpectedAfterPrevious("';' after expression"),
    "ReturnSemicolon" => this.ExpectedAfterPrevious("';' after return statement"),
    "BreakSemicolon" => this.ExpectedAfterPrevious("';' after break statement"),
    "ContinueSemicolon" => this.ExpectedAfterPrevious("';' after continue statement"),
    "GotoSemicolon" => this.ExpectedAfterPrevious("';' after goto statement"),
    "DoSemicolon" => this.ExpectedAfterPrevious("';' after do/while statement"),
    "DoWhile" => this.ExpectedHere("'while' in do/while loop"),
    "ConditionalColon" => this.ExpectedHere("':'"),
    "Enumerator" => this.Is(this.Mark - 1, "{") && this.Is(this.Mark, "}") ? this.Error(this.Peek().At, "use of empty enum") : this.ExpectedHere("identifier"),
    "MemberName" or "LabelName" => this.ExpectedHere("identifier"),
    "FieldName" => this.ExpectedHere("a field designator, such as '.field = 4'"),
    "DesignationEquals" => this.ExpectedHere("'=' or another designator"),
    "Association" or "TypeName" => this.ExpectedHere("a type"),
    "TagRest" => this.Error(this.TokenAt(this.Mark - 1).At, $"declaration of anonymous {this.TokenAt(this.Mark - 1).Text} must be a definition"),
    "EnumRest" => this.ExpectedHere("identifier or '{'"),
    "StringLiteral" => this.ExpectedHere("string literal for diagnostic message in static_assert"),
    "IncrementOperand" => this.Error(this.IncrementChainStart(), "expected expression"),
    "CaseColon" => this.ExpectedAfterPrevious("':' after 'case'"),
    "DefaultColon" => this.ExpectedAfterPrevious("':' after 'default'"),
    "CaseValue" when this.Is(this.Mark, "}") => this.ExpectedAfterPrevious("':' after 'case'"),
    "Statement" or "LabeledBody" when this.Is(this.Mark, "}") => this.ExpectedHere("statement"),
    _ => this.ExpectedHere("expression")
  };

  /// <summary>
  /// After the first declarator of a file-scope declaration: a function declarator that nothing
  /// follows but what starts no declaration wants its body (clang's err_expected_fn_body); anything
  /// else wants the semicolon.
  /// </summary>
  private CSyntaxException TopEnd()
    => this._lastDeclarator is { IsFunction: true } && this._declarations.Peek().Declarators == 1 && this.Mark == this._lastDeclaratorEnd && !this.DeclarationSpecifierAt(this.Mark)
      ? this.ExpectedHere("function body after function declarator")
      : this.Extraneous() ?? this.ExpectedAfterPrevious("';' after top level declarator");

  /// <summary>A closing parenthesis or bracket right before the semicolon clang's ExpectAndConsumeSemi asks for: clang's error at it.</summary>
  private CSyntaxException? Extraneous()
    => (this.Is(this.Mark, ")") || this.Is(this.Mark, "]")) && this.Is(this.Mark + 1, ";") ? this.Error(this.Peek().At, $"extraneous '{this.Peek().Text}' before ';'") : null;

  /// <summary>What clang says of a token that starts no external declaration.</summary>
  private CSyntaxException TopLevelError() => this.Peek() switch {
    { Kind: CTokenKind.Symbol, Text: "}" } token => this.Error(token.At, "extraneous closing brace ('}')"),
    { Kind: CTokenKind.Identifier } => this.UnknownTypeName(),
    var token => this.Error(token.At, "expected identifier or '('")
  };

  private const string ImplicitIntMessage = "type specifier missing, defaults to 'int'; ISO C99 and later do not support implicit int";

  /// <summary>A name where a type is wanted: clang's unknown type, or for a C23 keyword spelled as a name, the keyword named.</summary>
  private CSyntaxException UnknownTypeName() {
    var token = this.Peek();
    return this.C23Name(token) ?? this.Error(token.At, $"unknown type name '{token.Text}'");
  }

  /// <summary>A declarator in a declaration without a type specifier: clang's error at its name, or where its name would be.</summary>
  private CSyntaxException ImplicitInt(DeclaratorInfo declarator)
    => declarator.Name is { } name ? this.ImplicitInt(name) : this.Error(declarator.Slot, ImplicitIntMessage);

  private CSyntaxException ImplicitInt(CToken name) => this.C23Name(name) ?? this.Error(name.At, ImplicitIntMessage);

  private CSyntaxException? C23Name(CToken token)
    => token.Kind == CTokenKind.Identifier && _c23Names.Contains(token.Text) && !this.IsDeclared(token.Text) ? this.Outside(token, $"'{token.Text}' (C23)") : null;

  /// <inheritdoc/>
  protected override Exception UnexplainedError(int lastFetched) => this.Error(this.TokenAt(this.FarthestFailure).At, "expected expression");

  /// <inheritdoc/>
  protected override Exception NestingExceeded() => new CSyntaxException($"nesting deeper than {MaxNesting} rules", this.Peek().At, outsideSubset: true);

  // ---------------------------------------------------------------------------------------------
  // The tree

  private CNode Make(CKind kind, CToken at, string? text, IEnumerable<CNode?>? children = null) => this.Make(kind, at.At, text, children);

  private CNode Make(CKind kind, CToken at, string? text, CNode? child) => this.Make(kind, at.At, text, [child]);

  private CNode Make(CKind kind, CToken at, string? text, CNode? first, CNode? second) => this.Make(kind, at.At, text, [first, second]);

  private CNode Make(CKind kind, CToken at, string? text, CNode? first, CNode? second, CNode? third) => this.Make(kind, at.At, text, [first, second, third]);

  private CNode Make(CKind kind, CPosition at, string? text, IEnumerable<CNode?>? children)
    => new(kind, at, text, children is null ? [] : children.Where(child => child is not null).Select(child => child!).ToList());

  /// <summary>The specifiers of a declaration; the first of a declaration are its own, which its declarators read.</summary>
  private CNode Specifiers(CToken at, List<CNode> specifiers) {
    var node = this.Make(CKind.Specifiers, at, null, specifiers);
    this._declarations.Peek().Specifiers ??= node;
    return node;
  }

  /// <summary>A structure, union or enumeration specifier; one with a body is checked against what may follow it, as clang checks it.</summary>
  private CNode Tag(CToken keyword, TagParts parts, CKind kind) {
    if (parts.Body is not null && !this.ValidAfterTagBody(this.Mark) || parts.Body is null && this.SpecifierOnNextLine())
      throw this.ExpectedAfterPrevious($"';' after {keyword.Text}");

    return this.Make(kind, keyword, parts.Name?.Text, parts.Body);
  }

  /// <summary>A keyword that starts declaration specifiers on a line after a tag: clang takes the line end for a missing semicolon.</summary>
  private bool SpecifierOnNextLine()
    => this.Peek() is { Kind: CTokenKind.Keyword } token && token.At.Line > this.TokenAt(this.Mark - 1).EndAt.Line && this.DeclarationSpecifierAt(this.Mark);

  private bool ValidAfterTagBody(int index) {
    var token = this.TokenAt(index);
    return token.Kind switch {
      CTokenKind.Identifier => this.TokenAt(index + 1) is not ({ Kind: CTokenKind.Identifier } or { Kind: CTokenKind.Symbol, Text: "*" }),
      CTokenKind.Symbol => _afterTagBody.Contains(token.Text),
      CTokenKind.Keyword => _keywordsAfterTagBody.Contains(token.Text) && !(this.TokenAt(index + 1) is { Kind: CTokenKind.Keyword } next
        && (_typeKeywords.Contains(next.Text) || _tagKeywords.Contains(next.Text))),
      _ => false
    };
  }

  /// <summary>An enumerator, whose name is an ordinary identifier of the scope from its end on (§6.2.1 ¶7).</summary>
  private CNode Enumerator(CToken name, CNode? value) {
    this.DeclareName(name, false);
    return this.Make(CKind.Enumerator, name, name.Text, value);
  }

  /// <summary>Declares the name of a declaration's declarator, as a typedef name where the declaration's specifiers say <c>typedef</c>.</summary>
  private DeclaratorInfo Declare(DeclaratorInfo declarator) {
    if (this.LacksType())
      throw this.ImplicitInt(declarator);

    ++this._declarations.Peek().Declarators;
    this.DeclareName(declarator.Name!, HasTypedef(this._declarations.Peek().Specifiers));
    this._lastDeclarator = declarator;
    this._lastDeclaratorEnd = this.Mark;
    return declarator;
  }

  private CNode InitDeclarator(DeclaratorInfo declarator, CNode? initializer) => this.Make(CKind.InitDeclarator, declarator.Node.At, null, [declarator.Node, initializer]);

  /// <summary>A declarator from its pointers and its direct declarator; what it derives first is its direct declarator's, else a pointer.</summary>
  private DeclaratorInfo Declarator(CToken at, List<CNode> pointers, DeclaratorInfo direct) {
    var node = this.Make(CKind.Declarator, at.At, null, [.. pointers, .. direct.Node.Children]);
    return direct.First == Derivation.None && pointers.Count > 0 ? new(node, direct.Name, Derivation.Pointer, null, direct.Slot) : direct with { Node = node };
  }

  /// <summary>
  /// A direct declarator: a name or a nested declarator, then its suffixes. Its derivation nearest
  /// the name - what clang's isFunctionDeclarator reads - is the nested declarator's, else its first
  /// suffix's; for a function, the scope of its parameters, which a definition's body enters.
  /// </summary>
  private DeclaratorInfo Direct(CToken? at, DeclaratorInfo? nested, List<Suffix> suffixes) {
    var children = new List<CNode>();
    if (nested is not null)
      children.Add(this.Make(CKind.Nested, at!.At, null, [nested.Node]));
    else if (at is not null)
      children.Add(this.Make(CKind.Name, at, at.Text));

    children.AddRange(suffixes.Select(suffix => suffix.Node));
    var node = this.Make(CKind.Declarator, at?.At ?? suffixes[0].Node.At, null, children);
    if (nested is not null && nested.First != Derivation.None)
      return new(node, nested.Name, nested.First, nested.Parameters, nested.Slot);

    var name = nested?.Name ?? (at is not null && nested is null ? at : null);
    var slot = nested?.Slot ?? at?.At ?? suffixes[0].Slot;
    if (suffixes.Count == 0)
      return new(node, name, Derivation.None, null, slot);

    var first = suffixes[0];
    return new(node, name, first.Node.Kind == CKind.Function ? Derivation.Function : Derivation.Array, first.Parameters, slot);
  }

  /// <summary>A declarator that may leave out its name, or <see langword="null"/> where there is nothing of it; a parameter's name is declared in the parameter list's scope.</summary>
  private DeclaratorInfo? Abstract(CToken at, List<CNode> pointers, DeclaratorInfo? direct, bool declare) {
    if (pointers.Count == 0 && direct is null)
      return null;

    var declarator = this.Declarator(at, pointers, direct ?? new(this.Make(CKind.Declarator, at, null), null, Derivation.None, null, this.Peek().At));
    if (declare && this._declarations.Peek().Specifiers is not null && this.LacksType())
      throw this.ImplicitInt(declarator);

    if (declare && declarator.Name is not null)
      this.DeclareName(declarator.Name, false);

    return declarator;
  }

  private ArrayParts ArraySuffix(CToken? isStatic, List<CNode> qualifiers, ArrayParts size) {
    if (isStatic is not null && size.Parts.Count == 0)
      throw this.Error(isStatic.At, size.Star ? "'static' may not be used with an unspecified variable length array size" : "'static' may not be used without an array size");

    var parts = new List<CNode>();
    if (isStatic is not null)
      parts.Add(this.Make(CKind.StorageClass, isStatic, "static"));

    parts.AddRange(qualifiers);
    parts.AddRange(size.Parts);
    return size with { Parts = parts };
  }

  private static List<CNode> Parameters(CNode first, List<CNode> rest, CNode? ellipsis) {
    var parameters = Gathered(first, rest);
    if (ellipsis is not null)
      parameters.Add(ellipsis);

    return parameters;
  }

  private CNode Parameter(CNode specifiers, DeclaratorInfo? declarator) => this.Make(CKind.Parameter, specifiers.At, null, [specifiers, declarator?.Node]);

  private CNode TypeName(CNode specifiers, DeclaratorInfo? declarator) => this.Make(CKind.TypeName, specifiers.At, null, [specifiers, declarator?.Node]);

  private CNode MemberDeclarator(DeclaratorInfo declarator, CNode? width)
    => this.LacksType() ? throw this.ImplicitInt(declarator) : width is null ? declarator.Node : this.Make(CKind.BitField, declarator.Node.At, null, [declarator.Node, width]);

  /// <summary>A declaration or, with a body, a function definition.</summary>
  private CNode Declaration(CNode specifiers, DeclarationRest rest) {
    if (rest.Body is not null)
      return this.Make(CKind.FunctionDefinition, specifiers.At, null, [specifiers, rest.First!.Node, rest.Body]);

    var declarators = rest.First is null ? [] : new List<CNode> { this.InitDeclarator(rest.First, rest.Initializer) };
    declarators.AddRange(rest.Others);
    return this.Make(CKind.Declaration, specifiers.At, null, [specifiers, .. declarators]);
  }

  /// <summary>A <c>for</c>: the parts left out are <see cref="CKind.Empty"/> at the keyword.</summary>
  private CNode For(CToken keyword, ForParts parts)
    => this.Make(CKind.For, keyword, null, [parts.Initialization, parts.Condition ?? this.Make(CKind.Empty, keyword, null), parts.Step ?? this.Make(CKind.Empty, keyword, null), parts.Body]);

  private CNode Comma(CNode first, List<Operation> rest)
    => rest.Aggregate(first, (left, operation) => this.Make(CKind.Comma, operation.Token, null, left, operation.Operand));

  private CNode Assignment(CNode target, Operation? assignment)
    => assignment is null ? target : this.Make(CKind.Assignment, assignment.Token, assignment.Token.Text, target, assignment.Operand);

  private CNode Conditional(CNode condition, ConditionalParts? parts)
    => parts is null ? condition : this.Make(CKind.Conditional, parts.Question, null, condition, parts.WhenTrue, parts.WhenFalse);

  /// <summary>The binary operators of one loop, folded by precedence, each level to the left (§6.5.5 to §6.5.14).</summary>
  private CNode Binary(CNode first, List<Operation> rest) {
    if (rest.Count == 0)
      return first;

    var operands = new Stack<CNode>([first]);
    var operators = new Stack<CToken>();
    foreach (var operation in rest) {
      while (operators.Count > 0 && _precedence[operators.Peek().Text] >= _precedence[operation.Token.Text])
        this.Reduce(operands, operators);

      operators.Push(operation.Token);
      operands.Push(operation.Operand!);
    }

    while (operators.Count > 0)
      this.Reduce(operands, operators);

    return operands.Pop();
  }

  private void Reduce(Stack<CNode> operands, Stack<CToken> operators) {
    var right = operands.Pop();
    var left = operands.Pop();
    var token = operators.Pop();
    operands.Push(this.Make(CKind.Binary, token, token.Text, left, right));
  }

  /// <summary>The postfix suffixes folded onto their operand: a subscript, a call, a member access, an increment or decrement.</summary>
  private CNode Postfix(CNode operand, List<Operation> suffixes) => suffixes.Aggregate(operand, (left, suffix) => suffix.Operand switch {
    null => this.Make(CKind.Postfix, suffix.Token, suffix.Token.Text, left),
    { Kind: CKind.Call } call => this.Make(CKind.Call, call.At, null, [left, .. call.Children]),
    { Kind: CKind.MemberAccess } access => this.Make(CKind.MemberAccess, access.At, access.Text, [left]),
    var index => this.Make(CKind.Index, suffix.Token, null, left, index)
  });

  /// <summary>An identifier in an expression; a C23 constant or keyword used undeclared is named.</summary>
  private CNode IdentifierExpression(CToken name)
    => _c23Names.Contains(name.Text) && !this.IsDeclared(name.Text) ? throw this.Outside(name, $"'{name.Text}' (C23)") : this.Make(CKind.Identifier, name, name.Text);

  /// <summary>Adjacent string literals as one (§6.4.5 ¶5); two different encoding prefixes are clang's error at the second.</summary>
  private CNode Strings(List<CToken> pieces) {
    string? prefix = null;
    foreach (var piece in pieces) {
      var own = piece.Text[..piece.Text.IndexOf('"', StringComparison.Ordinal)];
      if (own.Length == 0)
        continue;

      if (prefix is not null && prefix != own)
        throw this.Error(piece.At, "unsupported non-standard concatenation of string literals");

      prefix = own;
    }

    return this.Make(CKind.String, pieces[0], string.Join(' ', pieces.Select(piece => piece.Text)));
  }

}

/// <summary>A scope: the ordinary identifiers declared in it, and whether each is a typedef name.</summary>
internal sealed class CScope {

  /// <summary>The names, each with whether a typedef declares it.</summary>
  public Dictionary<string, bool> Names { get; } = new(StringComparer.Ordinal);

}

/// <summary>What a declarator derives nearest its name.</summary>
internal enum Derivation {

  /// <summary>Nothing: the declarator is its name.</summary>
  None,

  /// <summary>A pointer.</summary>
  Pointer,

  /// <summary>An array.</summary>
  Array,

  /// <summary>A function.</summary>
  Function

}

/// <summary>A declarator read: its node, its name, what it derives nearest the name, for a function the scope of its parameters, and where its name is or would be.</summary>
internal sealed record DeclaratorInfo(CNode Node, CToken? Name, Derivation First, CScope? Parameters, CPosition Slot) {

  /// <summary>Whether it declares a function (clang's isFunctionDeclarator).</summary>
  public bool IsFunction => this.First == Derivation.Function;

}

/// <summary>A suffix of a declarator: its node, for a parameter list the scope of the parameters, and where a declarator it starts would have its name (clang's identifier place).</summary>
internal sealed record Suffix(CNode Node, CScope? Parameters, CPosition Slot);

/// <summary>The inside of an array suffix: whether its size is <c>*</c>, and its parts.</summary>
internal sealed record ArrayParts(bool Star, List<CNode> Parts);

/// <summary>A tag and the body of a structure, union or enumeration specifier.</summary>
internal sealed record TagParts(CToken? Name, List<CNode>? Body);

/// <summary>An operator token and its operand.</summary>
internal sealed record Operation(CToken Token, CNode? Operand);

/// <summary>The parts of a conditional expression after its condition.</summary>
internal sealed record ConditionalParts(CToken Question, CNode? WhenTrue, CNode WhenFalse);

/// <summary>An expression that may be left out; an object, as a rule whose value is null fails.</summary>
internal sealed record Optional(CNode? Node) {

  /// <summary>No expression.</summary>
  public static Optional Nothing { get; } = new((CNode?)null);

}

/// <summary>The parts of a <c>for</c> statement.</summary>
internal sealed record ForParts(CNode Initialization, CNode? Condition, CNode? Step, CNode Body);

/// <summary>What follows the specifiers of a declaration: nothing, or its first declarator with its initializer, the other declarators, and for a definition the body.</summary>
internal sealed record DeclarationRest(DeclaratorInfo? First, CNode? Initializer, List<CNode> Others, CNode? Body) {

  /// <summary>No declarator.</summary>
  public static DeclarationRest None { get; } = new(null, null, [], null);

  /// <summary>A function definition's body.</summary>
  public static DeclarationRest Definition(CNode body) => new(null, null, [], body);

  /// <summary>The initializer of the first declarator and the other declarators.</summary>
  public static DeclarationRest Declarators(CNode? initializer, List<CNode> others) => new(null, initializer, others, null);

  /// <summary>The rest with its first declarator.</summary>
  public DeclarationRest After(DeclaratorInfo first) => this with { First = first };

}
