using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Cpp.Syntax;

/// <summary>
/// The parser of the C++ the frontend imports, generated from <c>cpp.pgram</c> into
/// <c>CppGrammarParser.g.cs</c>. This is the hand-written half: the token list as the token source,
/// the frontend's messages for a missing token, the readers of the names and numbers the grammar
/// names, the predicates that decide where the parser used to try a reading and fall back - read by
/// a scan of the token list that consumes nothing, agreeing with the rules on what a type is - the
/// stack the postfix chain folds onto, and the helpers the actions build the nodes of
/// <c>CppAst.cs</c> with. The trees of the fixtures and the probes pin the trees and refusals the
/// parser read before this grammar existed.
/// </summary>
internal sealed partial class CppGrammarParser {

  /// <summary>The rules a parse may nest: deeper than any source, so that one nested past the stack overflows it, as the parser did.</summary>
  public new const int MaxNesting = 200_000;

  /// <summary>The marker a struct field entry gives for a defaulted <c>operator==</c>.</summary>
  private readonly object _equalsMarker = new();

  private static readonly HashSet<string> _primitiveStarters = [
    "void", "bool", "char", "signed", "unsigned", "short", "int", "long", "float", "double",
    "int8_t", "uint8_t", "int16_t", "uint16_t", "int32_t", "uint32_t", "int64_t", "uint64_t",
    "size_t", "ptrdiff_t", "ssize_t", "string", "vector", "span", "array", "optional",
  ];

  private static readonly HashSet<string> _primitiveWords = [
    "char", "short", "int", "long", "double", "signed", "unsigned",
  ];

  private static readonly HashSet<string> _multiWordStarters = [
    "signed", "unsigned", "short", "long", "int", "char", "bool", "void", "float", "double",
  ];

  private static readonly HashSet<string> _containerTypes = [
    "std::array", "std::vector", "std::optional", "array", "vector", "optional",
  ];

  private static readonly HashSet<string> _nulloptNames = ["std::nullopt", "nullopt"];

  private static readonly HashSet<string> _bitCastNames = ["std::bit_cast", "bit_cast"];

  private static readonly HashSet<string> _unsupportedStatements = [
    "goto", "asm", "co_await", "co_yield", "co_return",
  ];

  private readonly string _file;
  private readonly HashSet<string> _knownTypes = [];
  private readonly Stack<CppExpr> _fold = new();
  private bool _pendingGreater;
  private string _structName = "";

  private CppGrammarParser(string file, IReadOnlyList<CppToken> tokens)
    : base(new ListSource(tokens)) {
    this._file = file;
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Parses a translation unit.</summary>
  /// <param name="file">The logical file name the positions speak of.</param>
  /// <param name="tokens">The tokens of the lexer.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="CppDiagnosticException">The source is not C++ the frontend imports.</exception>
  public static CppTranslationUnit Parse(string file, IReadOnlyList<CppToken> tokens)
    => new CppGrammarParser(file, tokens).ParseTranslationUnit();

  /// <summary>The tokens of the lexer, the last one, the end, again after it.</summary>
  private sealed class ListSource(IReadOnlyList<CppToken> tokens) : ITokenSource<CppToken> {

    private int _next;

    public CppToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  // ---------------------------------------------------------------------------------------------
  // The expectations: the parser's messages, at the parser's place

  protected override CppToken? ExpectKeyword(string text) {
    var token = this.Peek();
    if (token.Kind != CppTokenKind.Identifier || !string.Equals(token.Text, text, StringComparison.Ordinal)) {
      this.Fail();
      return null;
    }

    this.Mark++;
    return token;
  }

  /// <summary>Every symbol the grammar spells is in <c>@literals</c> and matched by kind; a spelling that reads through here is a grammar gap.</summary>
  protected override CppToken? ExpectOperator(string text) {
    _ = text;
    this.Fail();
    return null;
  }

  /// <summary>The error of a missing forced token: the parser's <c>expected 'x', got 'y'</c> at the next token.</summary>
  /// <param name="expected">The token's spelling.</param>
  protected override Exception ForcedTokenMissing(string expected) => this.Expected(this.Peek(), $"'{expected}'");

  private CppDiagnosticException Expected(CppToken token, string expectation)
    => new(Diagnostic.Create(CppFrontend.SyntaxError, token.Span(this._file), $"expected {expectation}, got '{token.Text}'"));

  private CppDiagnosticException Raw(CppToken token, string message)
    => new(Diagnostic.Create(CppFrontend.SyntaxError, token.Span(this._file), message));

  private CppDiagnosticException Unexpected(CppToken token)
    => this.Raw(token, $"unexpected token '{token.Text}' in expression");

  private CppDiagnosticException Refuse(CppToken token, string construct)
    => new(Diagnostic.Create(CppFrontend.UnsupportedConstruct, token.Span(this._file), construct));

  private CppDiagnosticException ThrowNoCatch() => this.Raw(this.Peek(), "expected 'catch' after 'try' block");

  private CppDiagnosticException ThrowExpectedCase() => this.Raw(this.Peek(), "expected 'case' or 'default' in switch");

  // ---------------------------------------------------------------------------------------------
  // The readers the grammar names

  /// <summary>The token at the position, which the grammar consumes nowhere.</summary>
  private CppToken Here() => this.Peek();

  /// <summary>The struct named in front: registered as a type, and named in the message of a member function.</summary>
  private object PushStructName() {
    this._structName = this.TokenAt(this.Mark - 1).Text;
    this._knownTypes.Add(this._structName);
    return this;
  }

  private object PushEnumName() {
    this._knownTypes.Add(this.TokenAt(this.Mark - 1).Text);
    return this;
  }

  /// <summary>A name the grammar names its expectation by.</summary>
  private CppToken Name(string expected) {
    var token = this.Peek();
    if (token.Kind != CppTokenKind.Identifier)
      throw this.Expected(token, expected);

    this.Mark++;
    return token;
  }

  private CppToken ReadStructName() => this.Name("struct name");

  private CppToken ReadEnumName() => this.Name("enum name");

  private CppToken ReadEnumMemberName() => this.Name("enum member name");

  private CppToken ReadVarName() => this.Name("variable name");

  private CppToken ReadFieldName() => this.Name("field name");

  private CppToken ReadAliasName() => this.Name("type alias name");

  private CppToken ReadLoopVarName() => this.Name("loop variable");

  private CppToken ReadTplParamName() => this.Name("template type parameter name");

  private CppToken ReadMemberName() => this.Name("member name");

  /// <summary>A parameter name, where one stands: a parameter may name its type alone.</summary>
  private CppToken? ReadParamName() {
    if (this.Peek().Kind != CppTokenKind.Identifier)
      return null;

    return this.AdvanceToken();
  }

  private CppToken? ReadCatchName() {
    if (this.Peek().Kind != CppTokenKind.Identifier)
      return null;

    return this.AdvanceToken();
  }

  private CppToken AdvanceToken() {
    var token = this.Peek();
    this.Mark++;
    return token;
  }

  /// <summary>A closing angle: the half of a <c>>></c> where one stands, and the parser's message where neither does.</summary>
  private CppToken ReadClosingAngle() {
    if (this._pendingGreater) {
      this._pendingGreater = false;
      return this.Peek();
    }

    var token = this.Peek();
    switch (token.Kind) {
      case CppTokenKind.Greater:
        this.Mark++;
        return token;
      case CppTokenKind.ShiftRight:
        this.Mark++;
        this._pendingGreater = true;
        return token;
      default:
        throw this.Expected(token, "'>'");
    }
  }

  /// <summary>An integer literal read for a size.</summary>
  private long? IntSize() {
    var token = this.Peek();
    if (token.Kind != CppTokenKind.IntLiteral)
      return null;

    this.Mark++;
    return unchecked((long)this.ParseIntToken(token).Value);
  }

  /// <summary>A primitive type name, taken over the words it spans.</summary>
  private CppName? ReadPrimitiveName() {
    var token = this.Peek();
    if (token.Kind != CppTokenKind.Identifier || !_multiWordStarters.Contains(token.Text))
      return null;

    this.Mark++;
    var builder = new StringBuilder(token.Text);
    while (this.Peek().Kind == CppTokenKind.Identifier && _primitiveWords.Contains(this.Peek().Text))
      builder.Append(' ').Append(this.AdvanceToken().Text);

    return new CppName(token, builder.ToString());
  }

  /// <summary>A qualified name, with the token it starts at.</summary>
  private CppName ReadQualifiedName() {
    var start = this.Peek();
    var builder = new StringBuilder();
    if (this.Peek().Kind == CppTokenKind.ColonColon) {
      this.Mark++;
      builder.Append("::");
    }

    builder.Append(this.Name("identifier").Text);
    while (this.Peek().Kind == CppTokenKind.ColonColon) {
      this.Mark++;
      builder.Append("::");
      builder.Append(this.Name("identifier").Text);
    }

    return new CppName(start, builder.ToString());
  }

  /// <summary>The pointer or reference of a type; a trailing <c>const</c> after a <c>*</c> is read and passed over, as the parser did.</summary>
  private CppToken? ReadPtrRef() {
    var token = this.Peek();
    if (token.Kind == CppTokenKind.Star) {
      this.Mark++;
      if (this.IsKeywordHere("const"))
        this.Mark++;
      return token;
    }

    if (token.Kind == CppTokenKind.Amp) {
      this.Mark++;
      return token;
    }

    return null;
  }

  /// <summary>An array size suffix <c>[n]</c>, where one stands.</summary>
  private CppArrayDim? ReadArrayDim() {
    if (this.Peek().Kind != CppTokenKind.LBracket)
      return null;

    this.Mark++;
    var size = this.Peek().Kind != CppTokenKind.RBracket ? unchecked((int)this.IntSize()!.Value) : -1;
    if (this.Peek().Kind != CppTokenKind.RBracket)
      throw this.Expected(this.Peek(), "']'");

    this.Mark++;
    return new CppArrayDim(size);
  }

  /// <summary>The statement word outside the subset, read whole.</summary>
  private CppToken? ReadJumpUnsupported() {
    var token = this.Peek();
    if (token.Kind != CppTokenKind.Identifier || !_unsupportedStatements.Contains(token.Text))
      return null;

    this.Mark++;
    return token;
  }

  /// <summary>The <c>while</c> of a do-loop, whose absence the parser read as <c>expected 'while'</c> and nothing more.</summary>
  private CppToken ReadWhileKeyword() {
    if (this.IsKeywordHere("while")) {
      this.Mark++;
      return this.TokenAt(this.Mark - 1);
    }

    throw this.Raw(this.Peek(), "expected 'while'");
  }

  /// <summary>The qualified name of <c>nullopt</c>, where one stands.</summary>
  private CppName? ReadNullopt() => this.ReadQualifiedNamedIn(_nulloptNames);

  /// <summary>The qualified name of <c>bit_cast</c>, where one stands.</summary>
  private CppName? ReadBitCast() => this.ReadQualifiedNamedIn(_bitCastNames);

  private CppName? ReadQualifiedNamedIn(HashSet<string> names) {
    var end = this.ScanQualified(this.Mark);
    if (end < 0)
      return null;

    var text = this.QualifiedText(this.Mark, end);
    if (!names.Contains(text))
      return null;

    var start = this.Peek();
    this.Mark = end;
    return new CppName(start, text);
  }

  /// <summary>An assignment operator.</summary>
  private CppToken? ReadAssignOp() {
    var token = this.Peek();
    if (!IsAssignOp(token.Kind))
      return null;

    this.Mark++;
    return token;
  }

  /// <summary>A prefix operator.</summary>
  private CppToken? ReadPrefix() {
    var token = this.Peek();
    if (token.Kind is not (CppTokenKind.Plus or CppTokenKind.Minus or CppTokenKind.Bang or CppTokenKind.Tilde
        or CppTokenKind.PlusPlus or CppTokenKind.MinusMinus or CppTokenKind.Star))
      return null;

    this.Mark++;
    return token;
  }

  private static bool IsAssignOp(CppTokenKind kind) => kind is CppTokenKind.Assign or CppTokenKind.PlusAssign
    or CppTokenKind.MinusAssign or CppTokenKind.StarAssign or CppTokenKind.SlashAssign or CppTokenKind.PercentAssign
    or CppTokenKind.AmpAssign or CppTokenKind.PipeAssign or CppTokenKind.CaretAssign
    or CppTokenKind.ShiftLeftAssign or CppTokenKind.ShiftRightAssign;

  // ---------------------------------------------------------------------------------------------
  // The predicates: the decisions the parser took on a reading it gave back

  private bool not_eof() => this.Peek().Kind != CppTokenKind.EndOfFile;

  private bool not_block_end() => this.Peek().Kind is not (CppTokenKind.RBrace or CppTokenKind.EndOfFile);

  private bool at_rbrace() => this.Peek().Kind == CppTokenKind.RBrace;

  private bool at_switch_end() => this.Peek().Kind is CppTokenKind.RBrace or CppTokenKind.EndOfFile;

  private bool not_at_switch_end() => !this.at_switch_end();

  private bool not_case_boundary()
    => this.Peek().Kind is not (CppTokenKind.RBrace or CppTokenKind.EndOfFile)
      && !(this.IsKeywordHere("case") || this.IsKeywordHere("default"));

  private bool no_catch_ahead() => !this.IsKeywordHere("catch");

  private bool not_semi() => this.Peek().Kind != CppTokenKind.Semicolon;

  private bool not_rparen() => this.Peek().Kind != CppTokenKind.RParen;

  private bool at_lparen() => this.Peek().Kind == CppTokenKind.LParen;

  private bool not_lparen() => this.Peek().Kind != CppTokenKind.LParen;

  private bool not_rbrace() => this.Peek().Kind != CppTokenKind.RBrace;

  private bool at_colon() => this.Peek().Kind == CppTokenKind.Colon;

  private bool at_ident() => this.Peek().Kind == CppTokenKind.Identifier;

  private bool at_name_start() => this.Peek().Kind is CppTokenKind.Identifier or CppTokenKind.ColonColon;

  private bool at_case_keyword() => this.IsKeywordHere("case") || this.IsKeywordHere("default");

  private bool not_equal_equal() => this.Peek().Kind != CppTokenKind.EqualEqual;

  private bool fold_is_name() => this.Top() is CppIdentExpr or CppMemberExpr;

  private bool var_decl() {
    if (this.IsKeywordHere("const") || this.IsKeywordHere("constexpr") || this.IsKeywordHere("auto") || this.IsKeywordHere("volatile"))
      return true;

    if (!this.IsTypeStartAt(this.Mark))
      return false;

    var pending = this._pendingGreater;
    var after = this.ScanType(this.Mark, ref pending);
    return after >= 0 && this.TokenAt(after).Kind == CppTokenKind.Identifier;
  }

  private bool range_for() {
    var at = this.Mark;
    if (this.IsKeywordAt(at, "const"))
      ++at;

    if (this.IsKeywordAt(at, "auto")) {
      ++at;
      if (this.TokenAt(at).Kind == CppTokenKind.Amp)
        ++at;
    } else {
      var pending = this._pendingGreater;
      at = this.ScanType(at, ref pending);
      if (at < 0)
        return false;
    }

    return this.TokenAt(at).Kind == CppTokenKind.Identifier && this.TokenAt(at + 1).Kind == CppTokenKind.Colon;
  }

  private bool cast_ahead() {
    if (!this.IsTypeStartAt(this.Mark))
      return false;

    var pending = this._pendingGreater;
    var after = this.ScanType(this.Mark, ref pending);
    return after >= 0 && this.TokenAt(after).Kind == CppTokenKind.RParen && this.CanStartUnary(this.TokenAt(after + 1));
  }

  private bool template_ahead() {
    if (this.Peek().Kind != CppTokenKind.Less)
      return false;

    var after = this.ScanTypeArgs(this.Mark, true);
    return after >= 0 && this.TokenAt(after).Kind == CppTokenKind.LParen;
  }

  private bool container_brace() {
    if (this.Peek().Kind != CppTokenKind.Less || !_containerTypes.Contains(this.PrecedingName()))
      return false;

    var after = this.ScanTypeArgs(this.Mark, false);
    return after >= 0 && this.TokenAt(after).Kind == CppTokenKind.LBrace;
  }

  private bool known_brace() {
    var end = this.ScanQualified(this.Mark);
    if (end < 0 || this.TokenAt(end).Kind != CppTokenKind.LBrace)
      return false;

    var name = this.QualifiedText(this.Mark, end);
    return this._knownTypes.Contains(name) || _primitiveStarters.Contains(name);
  }

  private bool IsKeywordHere(string keyword) => this.IsKeywordAt(this.Mark, keyword);

  private bool IsKeywordAt(int at, string keyword)
    => this.TokenAt(at).Kind == CppTokenKind.Identifier && this.TokenAt(at).Text == keyword;

  private bool IsTypeStartAt(int at) {
    var token = this.TokenAt(at);
    if (token.Kind != CppTokenKind.Identifier)
      return false;

    var text = token.Text;
    if (text is "const" or "constexpr" or "auto" or "volatile")
      return true;

    if (_primitiveStarters.Contains(text) || this._knownTypes.Contains(text))
      return true;

    return text == "std" && this.TokenAt(at + 1).Kind == CppTokenKind.ColonColon;
  }

  // ---------------------------------------------------------------------------------------------
  // The scans: the readings the predicates take without consuming anything

  /// <summary>The index after the qualified name at <paramref name="at"/>, or -1.</summary>
  private int ScanQualified(int at) {
    var index = at;
    if (this.TokenAt(index).Kind == CppTokenKind.ColonColon)
      ++index;

    if (this.TokenAt(index).Kind != CppTokenKind.Identifier)
      return -1;

    ++index;
    while (this.TokenAt(index).Kind == CppTokenKind.ColonColon && this.TokenAt(index + 1).Kind == CppTokenKind.Identifier)
      index += 2;

    return index;
  }

  /// <summary>The text of the qualified name spanning <c>[at, end)</c>.</summary>
  private string QualifiedText(int at, int end) {
    var builder = new StringBuilder();
    for (var index = at; index < end; ++index) {
      var token = this.TokenAt(index);
      builder.Append(token.Kind == CppTokenKind.ColonColon ? "::" : token.Text);
    }

    return builder.ToString();
  }

  /// <summary>The name in front of the position, walked back over <c>name::name</c>.</summary>
  private string PrecedingName() {
    var end = this.Mark;
    var index = end - 1;
    if (this.TokenAt(index).Kind != CppTokenKind.Identifier)
      return "";

    while (index >= 2 && this.TokenAt(index - 1).Kind == CppTokenKind.ColonColon && this.TokenAt(index - 2).Kind == CppTokenKind.Identifier)
      index -= 2;

    return this.QualifiedText(index, end);
  }

  /// <summary>
  /// The index after the type at <paramref name="at"/>, or -1 where none stands: the consumption of
  /// <c>TypeRef</c> read without consuming - the same primitive words, the same arguments inside the
  /// angles, the same split of a <c>>></c>, the same <c>const</c>s and <c>volatile</c>s and the same pointer or reference.
  /// </summary>
  private int ScanType(int at, ref bool pending) {
    at = this.ScanQualifiers(at);

    if (this.TokenAt(at).Kind == CppTokenKind.Identifier && _multiWordStarters.Contains(this.TokenAt(at).Text)) {
      ++at;
      while (this.TokenAt(at).Kind == CppTokenKind.Identifier && _primitiveWords.Contains(this.TokenAt(at).Text))
        ++at;
    } else {
      var end = this.ScanQualified(at);
      if (end < 0)
        return -1;

      at = end;
      if (this.TokenAt(at).Kind == CppTokenKind.Less) {
        at = this.ScanArguments(at, false, ref pending);
        if (at < 0)
          return -1;
      }
    }

    at = this.ScanQualifiers(at);
    if (this.TokenAt(at).Kind == CppTokenKind.Star) {
      ++at;
      if (this.IsKeywordAt(at, "const"))
        ++at;
    } else if (this.TokenAt(at).Kind == CppTokenKind.Amp) {
      ++at;
    }

    return at;
  }

  /// <summary>The index after the <c>const</c>s and <c>volatile</c>s at <paramref name="at"/>, as <c>Qualifiers</c> reads them.</summary>
  private int ScanQualifiers(int at) {
    while (this.IsKeywordAt(at, "const") || this.IsKeywordAt(at, "volatile"))
      ++at;

    return at;
  }

  /// <summary>
  /// The index after an argument list at the <c>&lt;</c> and its closing angle, or -1; where
  /// <paramref name="named"/> is set, every argument must read as a type, as the template call's
  /// reading asked.
  /// </summary>
  private int ScanTypeArgs(int at, bool named) {
    var pending = this._pendingGreater;
    var end = this.ScanArguments(at, named, ref pending);
    return end;
  }

  private int ScanArguments(int at, bool named, ref bool pending) {
    ++at;
    while (true) {
      if (this.TokenAt(at).Kind == CppTokenKind.IntLiteral) {
        ++at;
      } else {
        if (named && !this.IsTypeStartAt(at))
          return -1;

        var next = this.ScanType(at, ref pending);
        if (next < 0)
          return -1;

        at = next;
      }

      if (this.TokenAt(at).Kind == CppTokenKind.Comma) {
        ++at;
        continue;
      }

      break;
    }

    if (pending)
      pending = false;
    else if (this.TokenAt(at).Kind == CppTokenKind.Greater)
      ++at;
    else if (this.TokenAt(at).Kind == CppTokenKind.ShiftRight) {
      ++at;
      pending = true;
    } else
      return -1;

    return at;
  }

  private bool CanStartUnary(CppToken token) => token.Kind is CppTokenKind.Identifier or CppTokenKind.IntLiteral
    or CppTokenKind.FloatLiteral or CppTokenKind.CharLiteral or CppTokenKind.StringLiteral
    or CppTokenKind.LParen or CppTokenKind.Plus or CppTokenKind.Minus or CppTokenKind.Bang
    or CppTokenKind.Tilde or CppTokenKind.PlusPlus or CppTokenKind.MinusMinus or CppTokenKind.Star;

  // ---------------------------------------------------------------------------------------------
  // The postfix chain: the receiver the suffixes read

  private object BeginFold(CppExpr expression) {
    this._fold.Push(expression);
    return this;
  }

  private CppExpr Top() => this._fold.Peek();

  private object Replace(CppExpr expression) {
    this._fold.Pop();
    this._fold.Push(expression);
    return this;
  }

  private CppExpr EndFold() => this._fold.Pop();

  // ---------------------------------------------------------------------------------------------
  // The helpers the actions build the nodes with

  private CppExpr Left(CppExpr seed, List<CppBinaryExpr> tails) {
    var result = seed;
    foreach (var tail in tails)
      result = tail with { Left = result };

    return result;
  }

  /// <summary>A binary tail: the node with the operator's span and the left side the fold fills in.
  /// </summary>
  private CppBinaryExpr Tail(string op, CppToken token, CppExpr right) => new(op, null!, right, token.Span(this._file));

  private CppExpr AssignNode(CppExpr target, AssignTail tail)
    => new CppAssignExpr(tail.Op, target, tail.Value, tail.Token.Span(this._file));

  private CppTypeRef WithConst(bool leading, CppTypeRef type) => leading ? type with { IsConst = true } : type;

  private CppTranslationUnit Unit(List<object> entries) => new(entries.OfType<CppDecl>().ToList());

  private CppNamespaceDecl NamespaceDecl(string? name, List<object> entries)
    => new(name, entries.OfType<CppDecl>().ToList(), default);

  private IReadOnlyList<CppStmt> Stmts(List<object> entries) => entries.OfType<CppStmt>().ToList();

  private IReadOnlyList<CppExpr?> Labels(List<object> labels) => labels.Select(label => label as CppExpr).ToList();

  private CppDecl AliasDecl(CppToken alias, CppTypeRef target) {
    this._knownTypes.Add(alias.Text);
    return new CppTypeAliasDecl(alias.Text, target, default);
  }

  private CppDecl StructDecl(CppToken name, List<object> entries)
    => new CppStructDecl(
      name.Text,
      entries.OfType<CppFieldDecl>().ToList(),
      entries.Any(entry => ReferenceEquals(entry, _equalsMarker)),
      default);

  private CppDecl EnumDecl(CppToken name, bool scoped, CppTypeRef? underlying, IReadOnlyList<CppEnumMemberDecl> members)
    => new CppEnumDecl(name.Text, scoped, underlying, members, default);

  private CppDecl GlobalVar(Modifiers mods, CppTypeRef type, CppName name, CppArrayDim? dim, object? init) {
    var declared = this.WithConst(mods.IsConst, type);
    if (dim is not null)
      declared = declared with { ArraySize = dim.Size };

    return new CppGlobalVarDecl(declared, name.Text, declared.IsConst, (CppExpr?)init, default);
  }

  private CppVarDeclStmt VarDeclAuto(CppToken start, CppToken name, object? init)
    => new CppVarDeclStmt(null, name.Text, this.InitOf(init, null, start), start.Span(this._file));

  private CppVarDeclStmt VarDeclTyped(CppToken start, bool isConst, CppTypeRef type, CppToken name, CppArrayDim? dim, object? init) {
    var declared = this.WithConst(isConst, type);
    if (dim is not null)
      declared = declared with { ArraySize = dim.Size };

    return new CppVarDeclStmt(declared, name.Text, this.InitOf(init, declared, start), start.Span(this._file));
  }

  /// <summary>The initializer of a declaration read in one of its three forms: a value, a brace list
  /// stamped with the declared type, or the arguments of the type's call form gathered into a list.</summary>
  private CppExpr? InitOf(object? init, CppTypeRef? declared, CppToken start) => init switch {
    CallArgs args => new CppInitListExpr(declared, args.Arguments, start.Span(this._file)),
    CppInitListExpr brace => declared is null ? brace : brace with { Type = declared },
    InitExpr wrapped => wrapped.Value,
    _ => (CppExpr?)init,
  };

  private CppStmt RangeForStmt(CppToken? leadingConst, CppTypeRef? type, CppToken name, CppExpr iterable, CppStmt body)
    => new CppRangeForStmt(type is null ? null : this.WithConst(leadingConst is not null, type), name.Text, iterable, body, default);

  private CppSwitchCase SwitchCase(IReadOnlyList<CppExpr?> labels, IReadOnlyList<CppStmt> statements, CppToken start)
    => new(labels, statements, start.Span(this._file));

  private CppParamDecl ParamNode(CppToken start, CppTypeRef type, CppToken? name, CppArrayDim? dim)
    => new(dim is null ? type : type with { ArraySize = dim.Size }, name?.Text ?? "", start.Span(this._file));

  private CppInitListExpr TypedInit(CppToken start, string name, IReadOnlyList<CppTypeArg> typeArgs, CppInitListExpr list)
    => list with { Type = new CppTypeRef(name, typeArgs, false, false, false, null, start.Span(this._file)) };

  private string TypeParam(CppToken name) {
    this._knownTypes.Add(name.Text);
    return name.Text;
  }

  private List<string> ParamNames(string first, List<string> rest) {
    var names = new List<string>(rest.Count + 1) { first };
    names.AddRange(rest);
    return names;
  }

  private List<CppEnumMemberDecl> EnumMemberList(CppEnumMemberDecl first, List<object> rest) {
    var members = new List<CppEnumMemberDecl>(rest.Count + 1) { first };
    members.AddRange(rest.OfType<CppEnumMemberDecl>());
    return members;
  }

  private List<CppExpr> Exprs(CppExpr first, List<object> rest) {
    var elements = new List<CppExpr>(rest.Count + 1) { first };
    elements.AddRange(rest.OfType<CppExpr>());
    return elements;
  }

  private Qualifiers QualifierFlags(List<CppToken> qualifiers)
    => new(qualifiers.Any(token => token.Text == "const"), qualifiers.Any(token => token.Text == "volatile"));

  private Modifiers ModifierFlags(List<CppToken> modifiers)
    => new(modifiers.Any(token => token.Text == "static"), modifiers.Any(token => token.Text is "const" or "constexpr"));

  private CppExpr IntLiteral(CppToken token) {
    var (value, isUnsigned, width) = this.ParseIntToken(token);
    return new CppIntLiteral(value, isUnsigned, width, token.Span(this._file));
  }

  private CppExpr FloatLiteral(CppToken token) {
    var (value, isFloat32) = this.ParseFloatToken(token);
    return new CppFloatLiteral(value, isFloat32, token.Span(this._file));
  }

  private CppExpr StrLiteral(CppToken first, List<CppToken> rest) {
    var text = first.Text;
    foreach (var token in rest)
      text += token.Text;

    return new CppStringLiteral(text, first.Span(this._file));
  }

  private (ulong Value, bool IsUnsigned, int Width) ParseIntToken(CppToken tok) {
    var text = tok.Text.Replace("'", "", StringComparison.Ordinal);
    var isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
    var minIdx = isHex ? 2 : 0;
    var suffixIdx = text.Length;
    while (suffixIdx > minIdx && text[suffixIdx - 1] is 'u' or 'U' or 'l' or 'L' or 'z' or 'Z')
      --suffixIdx;

    var digits = text[..suffixIdx];
    var suffix = text[suffixIdx..].ToLowerInvariant();
    var isUnsigned = suffix.Contains('u');
    var width = suffix.Contains('l') || suffix.Contains('z') ? 64 : 32;

    ulong value;
    var isNonDecimal = isHex || digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase) || (digits.Length > 1 && digits[0] == '0');
    try {
      value = isHex ? Convert.ToUInt64(digits[2..], 16)
        : digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(digits[2..], 2)
        : digits.Length > 1 && digits[0] == '0' ? Convert.ToUInt64(digits[1..], 8)
        : ulong.Parse(digits, CultureInfo.InvariantCulture);
    } catch (Exception) {
      throw this.Raw(tok, $"invalid integer literal '{tok.Text}'");
    }

    if (width == 32 && !isUnsigned && value > int.MaxValue) {
      if (isNonDecimal && value <= uint.MaxValue)
        isUnsigned = true;
      else
        width = 64;
    }

    if (width == 64 && !isUnsigned && value > long.MaxValue)
      isUnsigned = true;

    return (value, isUnsigned, width);
  }

  private (double Value, bool IsFloat32) ParseFloatToken(CppToken tok) {
    var text = tok.Text.Replace("'", "", StringComparison.Ordinal);
    var isF32 = text.EndsWith('f') || text.EndsWith('F');
    var clean = isF32 || text.EndsWith('l') || text.EndsWith('L') ? text[..^1] : text;
    if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
      throw this.Raw(tok, $"invalid floating-point literal '{tok.Text}'");

    return (value, isF32);
  }

}

/// <summary>A name read with the token it starts at.</summary>
/// <param name="Start">The first token of the name.</param>
/// <param name="Text">The text, qualified names joined with <c>::</c> and multi-word primitives with spaces.</param>
internal sealed record CppName(CppToken Start, string Text);

/// <summary>The name and the arguments of a type.</summary>
/// <param name="Name">The name.</param>
/// <param name="TypeArgs">The arguments.</param>
internal sealed record CppTypeName(string Name, IReadOnlyList<CppTypeArg> TypeArgs);

/// <summary>An array size suffix.</summary>
/// <param name="Size">The size, or -1 where the brackets held none.</param>
internal sealed record CppArrayDim(int Size);

/// <summary>The operator and the value of an assignment, read together.</summary>
/// <param name="Op">The operator.</param>
/// <param name="Value">The value.</param>
/// <param name="Token">The operator token, which gives the node its span.</param>
internal sealed record AssignTail(string Op, CppExpr Value, CppToken Token);

/// <summary>The parameter of a catch clause.</summary>
/// <param name="Type">The type, where one stands.</param>
/// <param name="Name">The name, where one stands.</param>
internal sealed record CatchForm(CppTypeRef? Type, string? Name);

/// <summary>The arguments of a parenthesized value initializer, waiting for the type and the place of the declaration.</summary>
/// <param name="Arguments">The arguments.</param>
internal sealed record InitExpr(CppExpr Value);

internal sealed record TernaryTail(CppExpr A, CppExpr E);

internal sealed record CallArgs(IReadOnlyList<CppExpr> Arguments);

/// <summary>The storage class words of a declaration.</summary>
/// <param name="IsStatic">Whether <c>static</c> stood in front.</param>
/// <param name="IsConst">Whether <c>const</c> or <c>constexpr</c> stood in front.</param>
internal sealed record Modifiers(bool IsStatic, bool IsConst);

/// <summary>The qualifiers that stand before or after the name of a type.</summary>
internal sealed record Qualifiers(bool IsConst, bool IsVolatile);
