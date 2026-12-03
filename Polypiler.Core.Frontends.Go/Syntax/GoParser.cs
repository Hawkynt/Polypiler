using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Polypiler.Core.Frontends.Go.Ast;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Go.Syntax;

/// <summary>A source nested deeper than the frontend parses, at a byte offset.</summary>
internal sealed class GoNestingException(int offset, int limit) : Exception($"nesting deeper than {limit} levels") {

  /// <summary>The byte offset the limit was reached at.</summary>
  public int Offset { get; } = offset;

}

/// <summary>A token of the Go scanner as the generated parser reads it, with the offset just after it.</summary>
internal readonly struct GoParserToken : IToken<GoTokenKind> {

  private readonly GoSource _source;

  /// <summary>Wraps a scanned token.</summary>
  public GoParserToken(GoToken token, int endOffset, GoSource source) {
    this.Kind = token.Kind;
    this.Offset = token.Offset;
    this.Literal = token.Literal;
    this.EndOffset = endOffset;
    this._source = source;
  }

  /// <inheritdoc />
  public GoTokenKind Kind { get; }

  /// <summary>The byte offset the token starts at.</summary>
  public int Offset { get; }

  /// <summary>The byte offset just after the token, as the scanner's <c>End</c> gives it.</summary>
  public int EndOffset { get; }

  /// <summary>The literal: the text of an identifier or basic literal, <c>"\n"</c> or <c>";"</c> of a semicolon, empty for any other.</summary>
  public string Literal { get; }

  /// <inheritdoc />
  public string Text => this.Literal.Length > 0 ? this.Literal : this.Kind.Spelling();

  /// <inheritdoc />
  public SourcePosition Start => this.At(this.Offset);

  /// <inheritdoc />
  public SourcePosition End => this.At(this.EndOffset);

  private SourcePosition At(int offset) {
    var (line, column) = this._source.Position(offset);
    return new(line, column, offset);
  }

}

/// <summary>The scanner of Go as the token source of the generated parser: comments are skipped, semicolons inserted.</summary>
internal sealed class GoTokenSource(GoSource source) : ITokenSource<GoParserToken> {

  /// <summary>The scanner, which also knows the build constraint before the package clause.</summary>
  public GoScanner Scanner { get; } = new(source);

  /// <inheritdoc />
  public GoParserToken Next() {
    var token = this.Scanner.Scan();
    return new(token, this.Scanner.End, source);
  }

}

/// <summary>A parameter or a type parameter as the list reads it: a name, a type, or both.</summary>
internal sealed record Param(GoNode? Name, GoNode? Type);

/// <summary>How what follows the name of a parameter completes it.</summary>
internal enum ParamPartKind {

  /// <summary>A type: the parameter is the name and the type.</summary>
  Typed,

  /// <summary>Brackets after the name: an array type of the parameter, or the name instantiated.</summary>
  Bracket,

  /// <summary>A period: the name is a package, the parameter an unnamed qualified type.</summary>
  Qualified,

  /// <summary>A union: the name is the first term of an unnamed constraint.</summary>
  Union

}

/// <summary>What follows the name of a parameter.</summary>
internal sealed record ParamPart(ParamPartKind Kind, GoNode? Type, BracketParts? Bracket = null, List<GoNode>? Tail = null, List<GoNode>? TypeArguments = null);

/// <summary>The expressions between brackets after a name, and where a trailing comma stood (-1 for none).</summary>
internal sealed record BracketList(List<GoNode> Arguments, int TrailingComma);

/// <summary>Brackets after a name, read: the arguments, and the element type that follows a single one.</summary>
internal sealed record BracketParts(GoParserToken Bracket, List<GoNode> Arguments, GoNode? Element);

/// <summary>The length and element type of an array or slice type.</summary>
internal sealed record ArrayParts(GoNode? Length, GoNode Element);

/// <summary>The names and type of a field.</summary>
internal sealed record FieldParts(List<GoNode> Names, GoNode Type);

/// <summary>The type and values of a constant specification.</summary>
internal sealed record TypeAndValues(GoNode? Type, List<GoNode>? Values);

/// <summary>What a type specification declares: its type parameters, whether it is an alias, its type.</summary>
internal sealed record TypeSpecParts(List<GoNode>? Parameters, bool Alias, GoNode Type) {

  /// <summary>The field list of the type parameters, made with the bracket that opens it.</summary>
  public GoNode? TypeParameters { get; init; }

}

/// <summary>The expression after <c>type T[</c> and what go/parser decides of it.</summary>
internal sealed record TypeHeadInfo(GoNode Expression, GoNode? Name, GoNode? Type, bool Generic);

/// <summary>An operator and its operand, or an assignment's operator and right-hand side.</summary>
internal sealed record Operation(GoParserToken? Op, GoNode? Y, List<GoNode>? Ys = null) {

  /// <summary>Whether it is the <c>range</c> clause of a <c>for</c>.</summary>
  public bool Range { get; init; }

}

/// <summary>A labeled statement's statement.</summary>
internal sealed record Labeled(GoNode Statement);

/// <summary>The index of an index or slice expression and what follows it.</summary>
internal sealed record IndexParts(GoNode? Index, object? Tail);

/// <summary>The colon of a slice expression, its high bound and its second colon.</summary>
internal sealed record SliceParts(GoParserToken Colon, GoNode? High, SliceColon? Second);

/// <summary>The second colon of a slice expression and its maximum.</summary>
internal sealed record SliceColon(GoParserToken Colon, GoNode? Max);

/// <summary>The arguments of a call, the last one spread where <c>...</c> follows it.</summary>
internal sealed record ArgumentList(List<GoNode> Plain, GoNode? Spread);

/// <summary>The initialization and condition of an <c>if</c>.</summary>
internal sealed record IfParts(GoNode? Init, GoNode Cond);

/// <summary>The semicolon of an <c>if</c> header and the condition after it.</summary>
internal sealed record IfCondition(GoParserToken Semicolon, GoNode? Cond);

/// <summary>The clauses of a <c>switch</c> header: the initialization and the tag or guard, and whether it is a type switch.</summary>
internal sealed record SwitchParts(GoNode? Init, GoNode? Statement) {

  /// <summary>Whether the statement is a type switch guard.</summary>
  public bool TypeSwitch { get; init; }

  /// <summary>The parts of a header: one statement, or two around a semicolon.</summary>
  public static SwitchParts Of(GoNode? first, object? afterSemicolon) => afterSemicolon is null ? new(null, first) : new(first, afterSemicolon as GoNode);

}

/// <summary>The clauses of a <c>for</c> header.</summary>
internal sealed record ForParts(GoNode? Init, GoNode? Cond, GoNode? Post, bool IsRange) {

  /// <summary>The parts of a header that starts with a statement: a range clause or a condition alone, or the first of three clauses.</summary>
  public static ForParts Of(GoNode statement, ForClauseParts? clause)
    => clause is null ? new(null, statement, null, statement.Flag("range")) : new(statement, clause.Cond, clause.Post, false);

}

/// <summary>The condition and post statement of a three-clause <c>for</c>.</summary>
internal sealed record ForClauseParts(GoNode? Cond, GoNode? Post);

/// <summary>
/// The parser of Go, generated from <c>go.pgram</c> - the productions of The Go Programming Language
/// Specification with the look-ahead decisions and messages of <c>go/parser</c> (BSD-3-Clause, see
/// <c>THIRD-PARTY-NOTICE.Go.txt</c>) - into <c>GoParser.g.cs</c>. This is the hand-written half: the
/// scanner as the token source, the hooks that carry go/parser's state (<c>exprLev</c>, <c>inRhs</c>,
/// the parameter list being read, the nesting it counts), the messages of its <c>expect</c>, and the
/// helpers the actions build <see cref="GoNode"/>s with, in the node types and field names of
/// <c>go/ast</c>. The first error ends the parse with a <see cref="GoSyntaxException"/>; go/parser
/// recovers and goes on, but its verdict is decided by the first error all the same.
/// </summary>
internal sealed partial class GoParser {

  /// <summary>The deepest nesting of expressions, types and statements the parser follows.</summary>
  public new const int MaxNesting = 1000;

  private readonly GoSource _source;
  private readonly GoTokenSource _tokenSource;
  private readonly Stack<bool> _savedRhs = new();
  private readonly Stack<int> _savedLev = new();
  private readonly Stack<(GoTokenKind Closing, bool TypeSets, bool DotsOk)> _savedLists = new();
  private readonly Stack<GoNode> _primaries = new();
  private readonly Stack<TypeHeadInfo> _heads = new();
  private readonly Stack<(GoNode First, int Bracket)> _firsts = new();
  private int _exprLev;
  private bool _inRhs;
  private int _nesting;
  private GoTokenKind _closing = GoTokenKind.RParen;
  private bool _typeSets;
  private bool _dotsOk;
  private List<GoNode> _lastList = [];
  private GoNode? _lastSimple;
  private BracketList? _lastBracket;

  private GoParser(GoSource source, GoTokenSource tokens) : base(tokens) {
    this._source = source;
    this._tokenSource = tokens;
    // The nesting go/parser counts is counted by the nest hook; the runtime's count of rules is no limit of Go's.
    base.MaxNesting = int.MaxValue;
  }

  /// <summary>Parses a source file into its <c>File</c> node.</summary>
  /// <param name="source">The source.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="GoSyntaxException">The source is no Go file.</exception>
  /// <exception cref="GoNestingException">The source nests deeper than <see cref="MaxNesting"/>.</exception>
  public static GoNode ParseFile(GoSource source) => new GoParser(source, new GoTokenSource(source)).ParseFile();

  /// <summary>The stack of the thread <see cref="ParseFileOnItsOwnStack"/> parses on: the parser passes several rules for each of the <see cref="MaxNesting"/> levels it follows, more than the megabyte a Windows thread has by default.</summary>
  public const int ParseStackSize = 64 * 1024 * 1024;

  /// <summary>Parses a source file into its <c>File</c> node on a thread of its own with a stack of <see cref="ParseStackSize"/>, so that a source nested up to the limit is refused rather than overflowing the caller's stack.</summary>
  /// <param name="source">The source.</param>
  /// <returns>The tree.</returns>
  /// <exception cref="GoSyntaxException">The source is no Go file.</exception>
  /// <exception cref="GoNestingException">The source nests deeper than <see cref="MaxNesting"/>.</exception>
  public static GoNode ParseFileOnItsOwnStack(GoSource source) {
    GoNode? file = null;
    ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() => {
      try {
        file = ParseFile(source);
      } catch (Exception exception) {
        failure = ExceptionDispatchInfo.Capture(exception);
      }
    }, ParseStackSize);
    thread.Start();
    thread.Join();
    failure?.Throw();
    return file!;
  }

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private int Pos => this.Peek().Offset;

  private GoParserToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  private GoParserToken? BasicLiteral() => this.Take(this.Peek().Kind is GoTokenKind.Int or GoTokenKind.Float or GoTokenKind.Imag or GoTokenKind.Char or GoTokenKind.String);

  private GoParserToken? Precedence1() => this.Take(this.Peek().Kind.Precedence() == 1);

  private GoParserToken? Precedence2() => this.Take(this.Peek().Kind.Precedence() == 2);

  private GoParserToken? Precedence3() => this.Take(this.Peek().Kind.Precedence() == 3);

  private GoParserToken? Precedence4() => this.Take(this.Peek().Kind.Precedence() == 4);

  private GoParserToken? Precedence5() => this.Take(this.Peek().Kind.Precedence() == 5);

  private GoParserToken? UnaryOperator()
    => this.Take(this.Peek().Kind is GoTokenKind.Add or GoTokenKind.Sub or GoTokenKind.Not or GoTokenKind.Xor or GoTokenKind.And or GoTokenKind.Tilde);

  private GoParserToken? AssignOperator() => this.Take(this.Peek().Kind is GoTokenKind.Define or GoTokenKind.Assign or GoTokenKind.AddAssign or GoTokenKind.SubAssign
    or GoTokenKind.MulAssign or GoTokenKind.QuoAssign or GoTokenKind.RemAssign or GoTokenKind.AndAssign or GoTokenKind.OrAssign or GoTokenKind.XorAssign
    or GoTokenKind.ShlAssign or GoTokenKind.ShrAssign or GoTokenKind.AndNotAssign);

  // ---------------------------------------------------------------------------------------------
  // Errors: go/parser's messages

  /// <summary>An error at an offset, once the token after the last one read is scanned: go/parser has always scanned it, and an error of the scanner there comes first.</summary>
  private GoSyntaxException Error(int offset, string message) {
    this.Peek();
    return new(offset, message);
  }

  /// <summary>go/parser's <c>errorExpected</c>: what was found is named where the error is at the current token.</summary>
  private GoSyntaxException Expected(int offset, string what) {
    var token = this.Peek();
    var message = "expected " + what;
    if (offset == token.Offset) {
      if (token.Kind == GoTokenKind.Semicolon && token.Literal == "\n")
        message += ", found newline";
      else if (token.Kind.IsLiteral())
        message += ", found " + token.Literal;
      else
        message += $", found '{token.Kind.Spelling()}'";
    }

    return new(offset, message);
  }

  private bool AtNewline => this.Peek() is { Kind: GoTokenKind.Semicolon, Literal: "\n" };

  /// <summary>go/parser's <c>atComma</c> where neither a comma nor the closing token follows.</summary>
  private GoSyntaxException MissingComma(string context) => this.Error(this.Pos, "missing ','" + (this.AtNewline ? " before newline" : "") + " in " + context);

  /// <summary>
  /// go/parser's <c>expectClosing</c> where the closing token does not follow. Its message for a newline
  /// there (<c>missing ',' before newline</c>) is <see cref="MissingComma"/>'s: in the grammar a comma
  /// or the closing token must follow each element, and after a comma the scanner inserts no semicolon.
  /// </summary>
  private GoSyntaxException MissingClosing(string closing) => this.Expected(this.Pos, closing);

  /// <summary>A token go/parser expects: <c>expected 'x', found …</c>.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Expected(this.Pos, $"'{expected}'");

  /// <summary>A construct go/parser expects, by the rule of the grammar that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "Ident" or "IdentifierList" or "QualifiedIdent" => this.Expected(this.Pos, "'IDENT'"),
    "semi" => this.Expected(this.Pos, "';'"),
    "TopLevelDecl" => this.Expected(this.Pos, "declaration"),
    "Statement" => this.Expected(this.Pos, "statement"),
    "Type" or "AssertedType" => this.Expected(this.Pos, "type"),
    "EmbeddedTerm" => this.Expected(this.Pos, "~ term or type"),
    "Parameters" => this.Expected(this.Pos, "'('"),
    "ParameterDecl" => this.Expected(this.Pos, "')'"),
    "Block" => this.Expected(this.Pos, "'{'"),
    "Selector" => this.Expected(this.Pos, "selector or type assertion"),
    "ImportPath" => this.Error(this.Pos, this.Peek().Kind.IsLiteral() ? "import path must be a string" : "missing import path"),
    "ParameterListEnd" => this.MissingComma("parameter list"),
    "TypeListEnd" => this.MissingComma("type argument list"),
    "ArgumentEnd" => this.MissingComma("argument list"),
    "ElementListEnd" => this.MissingComma("composite literal"),
    "CloseTypeArgs" => this.MissingClosing("']'"),
    "CloseArguments" => this.MissingClosing("')'"),
    "CloseLiteral" => this.MissingClosing("'}'"),
    // Every other forced construct is an expression where go/parser expects an operand.
    _ => this.Expected(this.Pos, "operand")
  };

  // ---------------------------------------------------------------------------------------------
  // Hooks and predicates: go/parser's state

  private void EnterNest() {
    if (++this._nesting > MaxNesting)
      throw new GoNestingException(this.Pos, MaxNesting);
  }

  private void LeaveNest() => --this._nesting;

  /// <summary>One more level of a loop go/parser counts each pass of: the suffixes of a primary expression, the operators of a binary one.</summary>
  private bool nest_more() {
    this.EnterNest();
    return true;
  }

  private void EnterLhs() {
    this._savedRhs.Push(this._inRhs);
    this._inRhs = false;
  }

  private void LeaveLhs() => this._inRhs = this._savedRhs.Pop();

  private void EnterRhs() {
    this._savedRhs.Push(this._inRhs);
    this._inRhs = true;
  }

  private void LeaveRhs() => this._inRhs = this._savedRhs.Pop();

  private void EnterLev() => ++this._exprLev;

  private void LeaveLev() => --this._exprLev;

  private void EnterNolev() {
    this._savedLev.Push(this._exprLev);
    this._exprLev = -1;
  }

  private void LeaveNolev() => this._exprLev = this._savedLev.Pop();

  private void EnterList(GoTokenKind closing, bool typeSets, bool dotsOk) {
    this._savedLists.Push((this._closing, this._typeSets, this._dotsOk));
    (this._closing, this._typeSets, this._dotsOk) = (closing, typeSets, dotsOk);
  }

  private void LeaveList() => (this._closing, this._typeSets, this._dotsOk) = this._savedLists.Pop();

  private void EnterParams() => this.EnterList(GoTokenKind.RParen, false, true);

  private void LeaveParams() => this.LeaveList();

  private void EnterResults() => this.EnterList(GoTokenKind.RParen, false, false);

  private void LeaveResults() => this.LeaveList();

  private void EnterTparams() => this.EnterList(GoTokenKind.RBrack, true, false);

  private void LeaveTparams() => this.LeaveList();

  private bool in_rhs() => this._inRhs;

  /// <summary>Whether a binary operator follows - or, in a right-hand side, the '=' go/parser takes for '==' and refuses.</summary>
  private bool operator_follows() => this.Peek().Kind is var kind && (kind.Precedence() > 0 || kind == GoTokenKind.Assign && this._inRhs);

  /// <summary>Whether a selector, an index, a call or a composite literal may follow a primary expression.</summary>
  private bool suffix_follows() => this.Peek().Kind is GoTokenKind.Period or GoTokenKind.LBrack or GoTokenKind.LParen or GoTokenKind.LBrace;

  private bool no_unary_operator() => this.Peek().Kind is not (GoTokenKind.Add or GoTokenKind.Sub or GoTokenKind.Not or GoTokenKind.Xor or GoTokenKind.And
    or GoTokenKind.Tilde or GoTokenKind.Arrow or GoTokenKind.Mul);

  private bool type_sets() => this._typeSets;

  private bool at_closing() => this.Peek().Kind == this._closing;

  private bool not_at_closing() => this.Peek().Kind != this._closing && this.Peek().Kind != GoTokenKind.Eof;

  private bool parameter_type_start() => this.Peek().Kind is GoTokenKind.Mul or GoTokenKind.Arrow or GoTokenKind.Func or GoTokenKind.LBrack or GoTokenKind.Chan
    or GoTokenKind.Map or GoTokenKind.Struct or GoTokenKind.Interface or GoTokenKind.LParen;

  private bool named_parameter_type_start() => this.Peek().Kind is GoTokenKind.Ident or GoTokenKind.Mul or GoTokenKind.Arrow or GoTokenKind.Func or GoTokenKind.Chan
    or GoTokenKind.Map or GoTokenKind.Struct or GoTokenKind.Interface or GoTokenKind.LParen;

  private bool field_start() => this.Peek().Kind is GoTokenKind.Ident or GoTokenKind.Mul or GoTokenKind.LParen;

  private bool statement_follows() => this.Peek().Kind is not (GoTokenKind.Case or GoTokenKind.Default or GoTokenKind.RBrace or GoTokenKind.Eof);

  private bool simple_statement_start() => this.Peek().Kind is GoTokenKind.Ident or GoTokenKind.Int or GoTokenKind.Float or GoTokenKind.Imag or GoTokenKind.Char
    or GoTokenKind.String or GoTokenKind.Func or GoTokenKind.LParen or GoTokenKind.LBrack or GoTokenKind.Struct or GoTokenKind.Map or GoTokenKind.Chan
    or GoTokenKind.Interface or GoTokenKind.Add or GoTokenKind.Sub or GoTokenKind.Mul or GoTokenKind.And or GoTokenKind.Xor or GoTokenKind.Arrow or GoTokenKind.Not;

  /// <summary>After the expression list of a statement that is no assignment: one expression, or go/parser's error.</summary>
  private bool single_expression() => this._lastList.Count == 1 ? true : throw this.Expected(this._lastList[0].Offset, "1 expression");

  private bool one_or_two_expressions() => this._lastList.Count <= 2 ? true : throw this.Expected(this._lastList[0].Offset, "1 or 2 expressions");

  private bool label_name() => this._lastList[0].Is("Ident");

  private bool not_range() => !this._lastSimple!.Flag("range");

  private bool head_is_generic() => this._heads.Peek().Generic;

  private bool head_is_typed() => this._heads.Peek().Type is not null;

  private bool first_is_type_parameter() => this._firsts.Peek().First.Is("Ident") && this.Peek().Kind is not (GoTokenKind.Comma or GoTokenKind.RBrack);

  private bool one_bracket_argument() => this._lastBracket!.Arguments.Count == 1;

  /// <summary>Whether a <c>{</c> after the primary expression so far opens its composite literal, as go/parser's <c>primaryExpr</c> decides.</summary>
  private bool composite_literal_follows() {
    var x = this._primaries.Peek();
    var t = Unparen(x);
    switch (t.Kind) {
      case "Ident" or "SelectorExpr" or "IndexExpr" or "IndexListExpr":
        if (this._exprLev < 0)
          return false;

        break;
      case "ArrayType" or "StructType" or "MapType":
        break;
      default:
        return false;
    }

    return ReferenceEquals(t, x) ? true : throw this.Error(t.Offset, "cannot parenthesize type in composite literal");
  }

  // ---------------------------------------------------------------------------------------------
  // Nodes

  private GoNode Make(string kind, int offset) {
    var (line, column) = this._source.Position(offset);
    return new GoNode(kind, offset, line, column);
  }

  private GoNode Make(string kind, GoParserToken token) => this.Make(kind, token.Offset);

  private static List<GoNode> Prepend(GoNode first, List<GoNode> rest) {
    rest.Insert(0, first);
    return rest;
  }

  private static object Opt(object? value) => value ?? Dummy;

  private static GoNode Unparen(GoNode x) => x.Is("ParenExpr") ? Unparen(x.Node("X")!) : x;

  private void Unnest(int levels) => this._nesting -= levels;

  private List<GoNode> LastList(List<GoNode> list) => this._lastList = list;

  private GoNode IdentNode(GoParserToken token) => this.Make("Ident", token).With("Name", token.Literal);

  private GoNode IdentNode(GoParserToken token, string name) => this.Make("Ident", token).With("Name", name);

  private GoNode BasicLit(GoParserToken token) => this.Make("BasicLit", token).With("Kind", token.Kind.Spelling()).With("Value", token.Literal);

  private GoNode FieldList(GoParserToken opening, List<GoNode> list) => this.Make("FieldList", opening).With("List", list);

  private GoNode Selector(GoNode x, GoNode? selector) => selector is null ? x : this.Make("SelectorExpr", x.Offset).With("X", x).With("Sel", selector);

  private GoNode PackIndex(GoNode x, List<GoNode> expressions)
    => expressions.Count == 1
      ? this.Make("IndexExpr", x.Offset).With("X", x).With("Index", expressions[0])
      : this.Make("IndexListExpr", x.Offset).With("X", x).With("Indices", expressions);

  private GoNode Instance(GoNode type, List<GoNode>? arguments) => arguments is null ? type : this.PackIndex(type, arguments);

  private GoNode Union(GoNode x, List<GoNode>? terms) {
    foreach (var y in terms ?? [])
      x = this.Make("BinaryExpr", x.Offset).With("X", x).With("Op", "|").With("Y", y);

    return x;
  }

  private GoNode Binary(GoNode x, List<Operation>? operations) {
    this.Unnest((operations?.Count ?? 0) + 1);
    foreach (var operation in operations ?? [])
      x = this.Make("BinaryExpr", x.Offset).With("X", x).With("Op", operation.Op!.Value.Kind.Spelling()).With("Y", operation.Y);

    return x;
  }

  // ---------------------------------------------------------------------------------------------
  // Declarations

  private GoNode FileNode(GoParserToken package, GoNode name, List<GoNode> imports, List<GoNode> declarations)
    => this.Make("File", package).With("Name", name).With("Decls", (List<GoNode>)[.. imports, .. declarations])
      .With("GoVersion", GoBuildConstraint.MinimumMinor(this._tokenSource.Scanner.BuildConstraint));

  private GoNode GenDecl(GoParserToken keyword, List<GoNode> specs, bool grouped) {
    for (var iota = 0; iota < specs.Count; ++iota)
      if (specs[iota].Is("ValueSpec"))
        specs[iota].With("iota", iota.ToString(CultureInfo.InvariantCulture));

    return this.Make("GenDecl", keyword).With("Tok", keyword.Kind.Spelling()).With("Specs", specs).With("grouped", grouped);
  }

  private GoNode ImportSpecNode(GoNode? name, GoParserToken path)
    => this.Make("ImportSpec", name?.Offset ?? path.Offset).With("Name", name).With("Path", this.Make("BasicLit", path).With("Kind", "STRING").With("Value", path.Literal));

  private GoNode ValueSpec(List<GoNode> names, GoNode? type, List<GoNode>? values)
    => this.Make("ValueSpec", names[0].Offset).With("Names", names).With("Type", type).With("Values", values ?? []);

  private GoNode TypeSpecNode(GoNode name, TypeSpecParts parts) {
    var spec = this.Make("TypeSpec", name.Offset).With("Name", name);
    if (parts.TypeParameters is { } parameters)
      spec.With("TypeParams", parameters);

    if (parts.Alias)
      spec.With("alias", true);

    return spec.With("Type", parts.Type);
  }

  private GoNode ArrayTypeNode(GoParserToken bracket, ArrayParts parts) => this.Make("ArrayType", bracket).With("Len", parts.Length).With("Elt", parts.Element);

  /// <summary>The expression after <c>type T[</c>, and whether it names a type parameter (go/parser's <c>extractName</c>).</summary>
  private GoNode PushHead(GoNode x) {
    var (name, type) = ExtractName(x, this.Peek().Kind == GoTokenKind.Comma);
    this._heads.Push(new(x, name, type, name is not null && (type is not null || this.Peek().Kind != GoTokenKind.RBrack)));
    return x;
  }

  private int HeadOffset() => this._heads.Peek().Name!.Offset;

  private Param HeadParameter(List<GoNode> terms) {
    var head = this._heads.Peek();
    return new(head.Name, this.Union(head.Type!, terms));
  }

  private Param HeadParameter(ParamPart? part) => this.Parameter(this._heads.Peek().Name!, part);

  private TypeSpecParts TypeSpecWithHead(GoParserToken bracket, object tail) {
    var head = this._heads.Pop();
    return tail is TypeSpecParts generic
      ? generic with { TypeParameters = this.FieldList(bracket, generic.Parameters!) }
      : new(null, false, this.Make("ArrayType", bracket).With("Len", head.Expression).With("Elt", (GoNode)tail));
  }

  private static (GoNode? Name, GoNode? Type) ExtractName(GoNode x, bool force) {
    switch (x.Kind) {
      case "Ident":
        return (x, null);
      case "BinaryExpr" when x.Text("Op") == "*":
        if (x.Node("X") is { Kind: "Ident" } name && (force || IsTypeElem(x.Node("Y")!)))
          return (name, new GoNode("StarExpr", x.Offset, x.Line, x.Column).With("X", x.Node("Y")));

        break;
      case "BinaryExpr" when x.Text("Op") == "|":
        if (ExtractName(x.Node("X")!, force || IsTypeElem(x.Node("Y")!)) is (GoNode named, GoNode lhs))
          return (named, new GoNode("BinaryExpr", lhs.Offset, lhs.Line, lhs.Column).With("X", lhs).With("Op", "|").With("Y", x.Node("Y")));

        break;
      case "CallExpr":
        if (x.Node("Fun") is { Kind: "Ident" } function && x.Nodes("Args").Count == 1 && !x.Flag("spread") && (force || IsTypeElem(x.Nodes("Args")[0])))
          return (function, new GoNode("ParenExpr", x.Offset, x.Line, x.Column).With("X", x.Nodes("Args")[0]));

        break;
    }

    return (null, x);
  }

  private static bool IsTypeElem(GoNode x) => x.Kind switch {
    "ArrayType" or "StructType" or "FuncType" or "InterfaceType" or "MapType" or "ChanType" => true,
    "BinaryExpr" => IsTypeElem(x.Node("X")!) || IsTypeElem(x.Node("Y")!),
    "UnaryExpr" => x.Text("Op") == "~",
    "ParenExpr" => IsTypeElem(x.Node("X")!),
    _ => false
  };

  private GoNode FuncDecl(GoParserToken func, GoNode? receiver, GoNode name, GoNode? typeParameters, GoNode parameters, GoNode? results, object body) {
    var type = this.Make("FuncType", func).With("TypeParams", typeParameters).With("Params", parameters).With("Results", results);
    return this.Make("FuncDecl", func).With("Recv", receiver).With("Name", name).With("Type", type).With("Body", body as GoNode);
  }

  // ---------------------------------------------------------------------------------------------
  // Types

  private List<GoNode> TypeArguments(List<GoNode> list, GoParserToken closing) => list.Count > 0 ? list : throw this.Expected(closing.Offset, "type argument list");

  private BracketList BracketArguments(GoNode first, List<GoNode> rest, GoParserToken? trailing)
    => this._lastBracket = new(Prepend(first, rest), trailing?.Offset ?? -1);

  /// <summary>Brackets after a name with one expression and a type after them: an array type, whose length may not be followed by a comma.</summary>
  private BracketParts Bracket(GoParserToken bracket, BracketList arguments, GoNode? element)
    => element is not null && arguments.TrailingComma >= 0
      ? throw this.Error(arguments.TrailingComma, "unexpected comma; expecting ]")
      : new(bracket, arguments.Arguments, element);

  /// <summary>Brackets after a name, given the name: an array type of a field or parameter of that name, or an instance of a generic type of that name.</summary>
  private (GoNode? Name, GoNode Type) OfBracket(GoNode name, BracketParts parts) {
    if (parts.Arguments.Count == 0)
      return (name, this.Make("ArrayType", parts.Bracket).With("Elt", parts.Element));

    if (parts.Element is { } element)
      return (name, this.Make("ArrayType", parts.Bracket).With("Len", parts.Arguments[0]).With("Elt", element));

    return (null, this.PackIndex(name, parts.Arguments));
  }

  private FieldParts FieldOfBracket(GoNode name, BracketParts parts) {
    var (field, type) = this.OfBracket(name, parts);
    return new(field is null ? [] : [field], type);
  }

  private GoNode FieldNode(FieldParts parts, GoParserToken? tag)
    => this.Make("Field", parts.Names.Count > 0 ? parts.Names[0].Offset : parts.Type.Offset).With("Names", parts.Names).With("Type", parts.Type)
      .With("Tag", tag is null ? null : this.Make("BasicLit", tag.Value).With("Kind", "STRING").With("Value", tag.Value.Literal));

  private GoNode StructTypeNode(GoParserToken keyword, GoParserToken brace, List<GoNode> fields) => this.Make("StructType", keyword).With("Fields", this.FieldList(brace, fields));

  private GoNode InterfaceTypeNode(GoParserToken keyword, GoParserToken brace, List<GoNode> elements) => this.Make("InterfaceType", keyword).With("Methods", this.FieldList(brace, elements));

  private GoNode EmbeddedField(GoNode type) => this.Make("Field", type.Offset).With("Names", new List<GoNode>()).With("Type", type);

  private GoNode FuncTypeNode(GoParserToken? func, GoNode parameters, GoNode? results)
    => this.Make("FuncType", func?.Offset ?? parameters.Offset).With("Params", parameters).With("Results", results);

  private GoNode ResultOfType(GoNode type) => this.Make("FieldList", type.Offset).With("List", new List<GoNode> { this.Make("Field", type.Offset).With("Names", new List<GoNode>()).With("Type", type) });

  private GoNode TypeParameterList(GoParserToken bracket, List<GoNode> list, GoParserToken closing)
    => list.Count > 0 ? this.FieldList(bracket, list) : throw this.Error(closing.Offset, "empty type parameter list");

  private GoNode PushFirst(GoNode first, int bracket) {
    this._firsts.Push((first, bracket));
    return first;
  }

  private int FirstBracket() => this._firsts.Peek().Bracket;

  private int FirstOffset() => this._firsts.Peek().First.Offset;

  private Param FirstParameter(ParamPart? part) => this.Parameter(this._firsts.Peek().First, part);

  private List<GoNode> FirstAnd(List<GoNode> rest) => Prepend(this._firsts.Pop().First, rest);

  /// <summary>A parameter that starts with a name, completed by what follows the name.</summary>
  private Param Parameter(GoNode name, ParamPart? part) {
    switch (part?.Kind) {
      case null:
        return new(name, null);
      case ParamPartKind.Typed:
        return new(name, part.Type);
      case ParamPartKind.Bracket: {
        var (field, type) = this.OfBracket(name, part.Bracket!);
        return new(field, this.Union(type, part.Tail));
      }
      case ParamPartKind.Qualified:
        return new(null, this.Union(this.Instance(this.Selector(name, part.Type), part.TypeArguments), part.Tail));
      default:
        return new(null, this.Union(name, part.Tail));
    }
  }

  /// <summary>go/parser's <c>parseParameterList</c> after the loop: the parameters grouped by their types, with its errors for names and types that are missing.</summary>
  private List<GoNode> ParameterList(int offset0, Param? first, List<Param> rest) {
    var typeParameters = this._closing == GoTokenKind.RBrack;
    var list = new List<Param>();
    var named = 0;
    var typed = 0;
    // Every parameter the grammar reads has a name or a type.
    foreach (var parameter in first is null ? rest : rest.Prepend(first)) {
      list.Add(parameter);
      if (parameter.Name is not null && parameter.Type is not null)
        ++named;

      if (parameter.Type is not null)
        ++typed;
    }

    var parameters = new List<GoNode>();
    if (named == 0) {
      list = [.. list.Select(parameter => parameter.Name is { } type ? new Param(null, type) : parameter)];
      if (typeParameters) {
        if (named == typed)
          throw this.Error(this.Pos, "missing type constraint");

        throw this.Error(offset0, list.Count == 1 ? "missing type parameter name or invalid array length" : "missing type parameter name");
      }
    } else if (named != list.Count) {
      var errorOffset = -1;
      GoNode? current = null;
      for (var index = list.Count - 1; index >= 0; --index) {
        var parameter = list[index];
        if (parameter.Type is not null) {
          current = parameter.Type;
          if (parameter.Name is null)
            errorOffset = current.Offset;
        } else if (current is not null) {
          list[index] = parameter with { Type = current };
        } else {
          errorOffset = parameter.Name!.Offset;
        }
      }

      if (errorOffset >= 0) {
        if (named == typed)
          throw this.Error(this.Pos, typeParameters ? "missing type constraint" : "missing parameter type");

        throw this.Error(errorOffset, typeParameters ? list.Count == 1 ? "missing type parameter name or invalid array length" : "missing type parameter name" : "missing parameter name");
      }
    }

    for (var index = 0; index < list.Count; ++index)
      if (list[index].Type is { Kind: "Ellipsis" } dots && (!this._dotsOk || index + 1 < list.Count))
        throw this.Error(dots.Offset, this._dotsOk ? "can only use ... with final parameter" : "invalid use of ...");

    if (named == 0) {
      foreach (var parameter in list)
        parameters.Add(this.Make("Field", parameter.Type!.Offset).With("Names", new List<GoNode>()).With("Type", parameter.Type));

      return parameters;
    }

    var names = new List<GoNode>();
    GoNode? current2 = null;
    foreach (var parameter in list) {
      if (!ReferenceEquals(parameter.Type, current2)) {
        if (names.Count > 0)
          parameters.Add(this.Make("Field", names[0].Offset).With("Names", names).With("Type", current2));

        names = [];
        current2 = parameter.Type;
      }

      names.Add(parameter.Name!);
    }

    parameters.Add(this.Make("Field", names[0].Offset).With("Names", names).With("Type", current2));
    return parameters;
  }

  // ---------------------------------------------------------------------------------------------
  // Expressions

  private GoNode BeginPrimary(GoNode x) {
    this._primaries.Push(x);
    return x;
  }

  private GoNode EndPrimary(List<GoNode>? suffixes) {
    this.Unnest((suffixes?.Count ?? 0) + 1);
    return this._primaries.Pop();
  }

  private GoNode Apply(GoNode x) {
    this._primaries.Pop();
    this._primaries.Push(x);
    return x;
  }

  private GoNode SelectorNode(GoParserToken name) {
    var x = this._primaries.Peek();
    return this.Apply(this.Make("SelectorExpr", x.Offset).With("X", x).With("Sel", this.IdentNode(name)));
  }

  private GoNode TypeAssertion(object type) {
    var x = this._primaries.Peek();
    return this.Apply(this.Make("TypeAssertExpr", x.Offset).With("X", x).With("Type", type as GoNode));
  }

  private GoNode IndexOrSlice(IndexParts parts) {
    var x = this._primaries.Peek();
    switch (parts.Tail) {
      case SliceParts slice:
        if (slice.Second is { } second) {
          if (slice.High is null)
            throw this.Error(slice.Colon.Offset, "middle index required in 3-index slice");

          if (second.Max is null)
            throw this.Error(second.Colon.Offset, "final index required in 3-index slice");
        }

        return this.Apply(this.Make("SliceExpr", x.Offset).With("X", x).With("Low", parts.Index).With("High", slice.High).With("Max", slice.Second?.Max)
          .With("Slice3", slice.Second is not null));
      case List<object> types:
        return this.Apply(this.PackIndex(x, [parts.Index!, .. types.OfType<GoNode>()]));
      default:
        return this.Apply(this.Make("IndexExpr", x.Offset).With("X", x).With("Index", parts.Index));
    }
  }

  private GoNode CallNode(ArgumentList arguments) {
    var x = this._primaries.Peek();
    var list = arguments.Spread is { } spread ? [.. arguments.Plain, spread] : arguments.Plain;
    return this.Apply(this.Make("CallExpr", x.Offset).With("Fun", x).With("Args", list).With("spread", arguments.Spread is not null));
  }

  private GoNode Composite(GoNode literal) {
    var x = this._primaries.Peek();
    return this.Apply(this.Make("CompositeLit", x.Offset).With("Type", x).With("Elts", literal.Nodes("Elts")));
  }

  private GoNode KeyedElement(GoNode key, GoNode? value) => value is null ? key : this.Make("KeyValueExpr", key.Offset).With("Key", key).With("Value", value);

  private GoNode FuncLit(GoNode type, GoNode? body) => body is null ? type : this.Make("FuncLit", type.Offset).With("Type", type).With("Body", body);

  /// <summary><c>&lt;-x</c>: a receive, or with a channel type after the arrow, a receive-only channel type (go/parser's <c>unaryExpr</c>).</summary>
  private GoNode Receive(GoParserToken arrow, GoNode x) {
    if (!x.Is("ChanType"))
      return this.Make("UnaryExpr", arrow).With("Op", "<-").With("X", x);

    // <-chan T: the arrow belongs to the channel type; a <- chan of a send channel is no type.
    var direction = "send";
    var type = x;
    while (type is { Kind: "ChanType" } && direction == "send") {
      if (type.Text("Dir") == "recv")
        throw this.Expected(type.Offset, "'chan'");

      direction = type.Text("Dir")!;
      type.With("Dir", "recv");
      type = type.Node("Value");
    }

    if (direction == "send")
      throw this.Expected(arrow.Offset, "channel type");

    return this.Make("ChanType", arrow).With("Dir", "recv").With("Value", x.Node("Value"));
  }

  // ---------------------------------------------------------------------------------------------
  // Statements

  private GoNode Simple(List<GoNode> x, object tail) {
    var statement = tail switch {
      Labeled labeled => this.Make("LabeledStmt", x[0].Offset).With("Label", x[0]).With("Stmt", labeled.Statement),
      Operation { Ys: { } ys } assignment => this.Make("AssignStmt", x[0].Offset).With("Lhs", x).With("Tok", assignment.Op!.Value.Kind.Spelling()).With("Rhs", ys),
      Operation { Range: true } range => this.Make("AssignStmt", x[0].Offset).With("Lhs", x).With("Tok", range.Op!.Value.Kind.Spelling()).With("Rhs", new List<GoNode> { range.Y! })
        .With("range", true),
      Operation { Op.Kind: GoTokenKind.Arrow } send => this.Make("SendStmt", x[0].Offset).With("Chan", x[0]).With("Value", send.Y),
      Operation incDec => this.Make("IncDecStmt", x[0].Offset).With("X", x[0]).With("Tok", incDec.Op!.Value.Kind.Spelling()),
      _ => this.Make("ExprStmt", x[0].Offset).With("X", x[0])
    };
    return this._lastSimple = statement;
  }

  private GoNode CallOf(GoNode x, string keyword) => GoSyntaxCheck.Call(x, keyword, this.Peek().EndOffset);

  private GoNode Branch(GoParserToken keyword, GoNode? label) => this.Make("BranchStmt", keyword).With("Tok", keyword.Kind.Spelling()).With("Label", label);

  private IfParts IfHeaderParts(GoNode? init, object rest) {
    this.Peek();
    if (rest is not IfCondition condition)
      return new(null, GoSyntaxCheck.MakeExpr(init, "boolean expression")!);

    if (condition.Cond is null)
      throw this.Error(condition.Semicolon.Offset, condition.Semicolon.Literal == "\n" ? "unexpected newline, expecting { after if clause" : "missing condition in if statement");

    return new(init, GoSyntaxCheck.MakeExpr(condition.Cond, "boolean expression")!);
  }

  private GoNode IfNode(GoParserToken keyword, IfParts header, GoNode body, object otherwise)
    => this.Make("IfStmt", keyword).With("Init", header.Init).With("Cond", header.Cond).With("Body", body).With("Else", otherwise as GoNode);

  private SwitchParts SwitchGuard(SwitchParts parts) {
    this.Peek();
    return parts with { TypeSwitch = GoSyntaxCheck.IsTypeSwitchGuard(parts.Statement) };
  }

  private GoNode SwitchNode(GoParserToken keyword, SwitchParts? header, GoParserToken brace, List<GoNode> clauses) {
    this.Peek();
    var body = this.Make("BlockStmt", brace).With("List", clauses);
    if (header is { TypeSwitch: true })
      return this.Make("TypeSwitchStmt", keyword).With("Init", header.Init).With("Assign", header.Statement).With("Body", body);

    return this.Make("SwitchStmt", keyword).With("Init", header?.Init).With("Tag", GoSyntaxCheck.MakeExpr(header?.Statement, "switch expression")).With("Body", body);
  }

  private GoNode CommClauseNode(GoParserToken keyword, List<GoNode>? lhs, object? communication, List<GoNode> body) {
    var statement = communication switch {
      null => null,
      Operation { Op.Kind: GoTokenKind.Arrow } send => this.Make("SendStmt", lhs![0].Offset).With("Chan", lhs[0]).With("Value", send.Y),
      Operation assignment => this.Make("AssignStmt", lhs![0].Offset).With("Lhs", lhs).With("Tok", assignment.Op!.Value.Kind.Spelling()).With("Rhs", assignment.Ys),
      _ => this.Make("ExprStmt", lhs![0].Offset).With("X", lhs[0])
    };
    return this.Make("CommClause", keyword).With("Comm", statement).With("Body", body);
  }

  private ForParts RangeWithoutKeys(GoParserToken range, GoNode x) {
    var rhs = new List<GoNode> { this.Make("UnaryExpr", range).With("Op", "range").With("X", x) };
    return new(null, this.Make("AssignStmt", range).With("Lhs", new List<GoNode>()).With("Rhs", rhs), null, true);
  }

  private GoNode ForNode(GoParserToken keyword, ForParts? header, GoNode body) {
    this.Peek();
    if (header is { IsRange: true }) {
      var assignment = header.Cond!;
      var lhs = assignment.Nodes("Lhs");
      if (lhs.Count > 2)
        throw this.Expected(lhs[^1].Offset, "at most 2 expressions");

      return this.Make("RangeStmt", keyword).With("Key", lhs.Count > 0 ? lhs[0] : null).With("Value", lhs.Count > 1 ? lhs[1] : null)
        .With("Tok", assignment.Text("Tok")).With("X", assignment.Nodes("Rhs")[0].Node("X")).With("Body", body);
    }

    return this.Make("ForStmt", keyword).With("Init", header?.Init).With("Cond", GoSyntaxCheck.MakeExpr(header?.Cond, "boolean or range expression"))
      .With("Post", header?.Post).With("Body", body);
  }

}
