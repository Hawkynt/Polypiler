using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.VBScript.Parsing;

/// <summary>The name and value of a <c>Const</c>.</summary>
internal sealed record VbsConstParts(string Name, VbsExpr Value);

/// <summary>A procedure after its keyword: its name, parameters, the doc comments at the top of its body, and its body.</summary>
internal sealed record VbsProcedureParts(VBScriptToken Name, List<VbsParam>? Parameters, List<string> Docs, List<VbsStmt> Body);

/// <summary>The parentheses after a variable's name, with the upper bound in them or none.</summary>
internal sealed record VbsDimensions(VbsExpr? Bound);

/// <summary>What follows <c>If condition Then</c>.</summary>
internal sealed record VbsIfShape(List<VbsStmt> Then, List<VbsElseIf> ElseIfs, List<VbsStmt>? Else);

/// <summary>The arms of a <c>Select Case</c>.</summary>
internal sealed record VbsSelectShape(List<VbsCaseClause> Cases, List<VbsStmt>? Else);

/// <summary>The test of a <c>Do</c> loop: <c>Until</c> or <c>While</c>, and the condition.</summary>
internal sealed record VbsDoTest(bool Until, VbsExpr Condition);

/// <summary>What follows an expression: <c>.member</c> or an argument list.</summary>
internal sealed record VbsSuffix(VBScriptToken? Member, List<VbsExpr>? Arguments);

/// <summary>A binary operator, its token and its right operand.</summary>
internal sealed record VbsOperation(VbsBinaryOp Operator, VBScriptToken Token, VbsExpr Right);

/// <summary>What follows the expression a statement starts with: an assignment's value, a call's arguments, or nothing (<see langword="null"/>).</summary>
internal sealed record VbsCallTail(bool Assign, List<VbsExpr>? Values);

/// <summary>The tokens of a script, read by the lexer beforehand, as the generated parser asks for them; the last one, the end of the file, again and again.</summary>
internal sealed class VBScriptTokenSource(IReadOnlyList<VBScriptToken> tokens) : ITokenSource<VBScriptToken> {

  private int _next;

  /// <inheritdoc />
  public VBScriptToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

}

/// <summary>
/// The parser of VBScript 5.8, generated from <c>vbscript.pgram</c> - an overlay of the classic Visual
/// Basic grammar <c>vba.pgram</c> - into <c>VBScriptParser.g.cs</c>. This is the hand-written half: the
/// lexer's tokens as the token source, the tokens the grammar reads by method, the hook of a class body,
/// the errors of what is missing, and the helpers the actions build <see cref="VbsStmt"/>s and
/// <see cref="VbsExpr"/>s with. VBScript goes on after an error: each one is a diagnostic, and the parse
/// reads the rest of the script.
/// </summary>
internal sealed partial class VBScriptParser {

  /// <summary>The rules a parse may nest: deeper than any script, so that a source nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 200_000;

  private readonly string _file;
  private readonly List<Diagnostic> _diagnostics;
  private int _inClass;
  private VBScriptToken? _name;

  private VBScriptParser(string file, IReadOnlyList<VBScriptToken> tokens, List<Diagnostic> diagnostics) : base(new VBScriptTokenSource(tokens)) {
    this._file = file;
    this._diagnostics = diagnostics;
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Reads a script; every error it has is added to the diagnostics.</summary>
  /// <param name="file">The file the diagnostics name.</param>
  /// <param name="tokens">The script's tokens, the end of the file last.</param>
  /// <param name="diagnostics">Receives the errors.</param>
  public static VbsProgram Parse(string file, IReadOnlyList<VBScriptToken> tokens, List<Diagnostic> diagnostics) {
    var parser = new VBScriptParser(file, tokens, diagnostics);
    try {
      return parser.ParseModule();
    } catch (SyntaxNestingException) {
      parser.Error(parser.Peek(), $"the script nests deeper than {MaxNesting} levels");
      return new(false, []);
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private VBScriptToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  /// <summary>A name after <c>.</c>: an identifier or a keyword.</summary>
  private VBScriptToken? Member() => this.Take(this.Peek() is { Kind: VBScriptTokenKind.Identifier } or { IsKeyword: true });

  private VBScriptToken? Zero() => this.Take(this.Peek() is { Kind: VBScriptTokenKind.IntLiteral, LongValue: 0 });

  private VBScriptToken? LineEnd() => this.Take(this.Peek().Kind is VBScriptTokenKind.NewLine or VBScriptTokenKind.EndOfFile);

  /// <summary>A token of the statement: anything but the end of a line, <c>:</c> or the end of the file.</summary>
  private VBScriptToken? Any() => this.Take(!this.Peek().IsStatementTerminator);

  private VBScriptToken? AnyToken() => this.Take(this.Peek().Kind != VBScriptTokenKind.EndOfFile);

  /// <summary>The token at the position, consumed by nothing.</summary>
  private VBScriptToken Here() => this.Peek();

  // ---------------------------------------------------------------------------------------------
  // Errors: recorded, and the parse goes on

  private void Error(VBScriptToken token, string message)
    => this._diagnostics.Add(Diagnostic.Create(VBScriptFrontend.SyntaxError, new(this._file, token.Line, token.Column, token.Line, token.Column), message));

  /// <summary>The error of a message at the token at the position, which is given back and not consumed.</summary>
  private VBScriptToken Missing(string message) {
    var token = this.Peek();
    this.Error(token, message);
    return token;
  }

  /// <summary>The error of what is expected and missing: <c>expected X, found 'y'</c> at the token at the position.</summary>
  private VBScriptToken Expected(string what) => this.Missing($"expected {what}, found '{this.Peek().Text}'");

  /// <summary>Records the name of the variable being declared, which an error in its parentheses is reported at.</summary>
  private VBScriptToken Named(VBScriptToken name) => this._name = name;

  /// <summary>The error of a statement that goes on where it should end, cscript's "Expected end of statement"; the rest of it is skipped.</summary>
  private object Unexpected(VBScriptToken token) {
    this.Error(token, $"expected end of statement, found '{token.Text}'");
    return token;
  }

  /// <summary>The error of a constant's value that is no literal, cscript's "Expected literal constant"; the rest of the statement is skipped and the value is 0.</summary>
  private VbsIntLit NotLiteral(VBScriptToken token) {
    this.Error(token, $"expected literal constant, found '{token.Text}'");
    return new VbsIntLit(0, token.Line, token.Column);
  }

  /// <summary>The error of a token no expression starts with, which is skipped unless it ends the statement; the expression is 0.</summary>
  private VbsIntLit BadPrimary(VBScriptToken token) {
    this.Error(token, $"unexpected token '{token.Text}' in expression");
    return new(0, token.Line, token.Column);
  }

  // ---------------------------------------------------------------------------------------------
  // Hooks and predicates

  private void EnterClass() => ++this._inClass;

  private void LeaveClass() => --this._inClass;

  private bool InClass => this._inClass > 0;

  private bool outside_class() => this._inClass == 0;

  // ---------------------------------------------------------------------------------------------
  // Nodes

  private static VbsProgram Program(List<object> items) => new(items.Any(item => item is VBScriptToken), [.. items.OfType<VbsStmt>()]);

  private static List<string> DocTexts(List<VBScriptToken> tokens)
    => [.. tokens.Where(token => token.Kind == VBScriptTokenKind.DocComment).Select(token => token.StringValue!)];

  /// <summary>A declaration with the doc comments in front of it: a procedure's come before those at the top of its body.</summary>
  private static VbsStmt Documented(List<string> docs, VbsStmt statement)
    => statement is VbsProcedureDecl procedure && docs.Count > 0 ? procedure with { DocComments = [.. docs, .. procedure.DocComments] } : statement;

  private static VbsStmt Visible(VBScriptToken visibility, VbsStmt declaration) {
    var isDefault = visibility.Kind == VBScriptTokenKind.KwDefault;
    var isPublic = isDefault || visibility.Kind == VBScriptTokenKind.KwPublic;
    return declaration switch {
      VbsConstDecl constant => constant with { IsPublic = isPublic },
      VbsProcedureDecl procedure => procedure with { IsPublic = isPublic, IsDefault = isDefault },
      _ => ((VbsDimDecl)declaration) with { IsPublic = isPublic }
    };
  }

  private static VbsProcedureKind PropertyKindOf(VBScriptToken kind) => kind.Kind switch {
    VBScriptTokenKind.KwLet => VbsProcedureKind.PropertyLet,
    VBScriptTokenKind.KwSet => VbsProcedureKind.PropertySet,
    _ => VbsProcedureKind.PropertyGet
  };

  private static VbsProcedureDecl Procedure(VbsProcedureKind kind, bool isPublic, VBScriptToken keyword, VbsProcedureParts parts)
    => new(kind, parts.Name.Text, parts.Parameters ?? [], parts.Body, isPublic, parts.Docs, keyword.Line, keyword.Column);

  private static VbsClassDecl Class(VBScriptToken keyword, VBScriptToken name, List<VbsStmt> members)
    => new(name.Text, [.. members.OfType<VbsDimDecl>()], [.. members.OfType<VbsProcedureDecl>()], keyword.Line, keyword.Column);

  /// <summary>A declaration of a class body, which only a <c>Dim</c> or a procedure may be: anything else is an error at the token after it.</summary>
  private VbsStmt ClassMember(VbsStmt member) {
    if (member is not (VbsDimDecl or VbsProcedureDecl))
      this.Error(this.Peek(), "unexpected statement inside Class declaration");
    return member;
  }

  /// <summary><c>ReDim</c>, each of whose variables gives its upper bound: one without is an error at its name, as cscript stops at it when it compiles.</summary>
  private VbsReDimStmt ReDim(VBScriptToken keyword, VBScriptToken? preserve, List<VbsDimVar> variables) {
    foreach (var variable in variables.Where(variable => variable.UpperBound is null))
      this._diagnostics.Add(Diagnostic.Create(VBScriptFrontend.SyntaxError, new(this._file, variable.Line, variable.Column, variable.Line, variable.Column), $"expected the upper bound of '{variable.Name}' in ReDim"));
    return new(preserve is not null, variables, keyword.Line, keyword.Column);
  }

  /// <summary>
  /// <c>Erase</c> of one array. VBScript's takes one name; a list of them is cscript's runtime error 450,
  /// which the frontend refuses at the statement rather than lower to that error.
  /// </summary>
  private VbsStmt Erase(VBScriptToken keyword, VBScriptToken name, bool more)
    => more ? new VbsUnsupportedStmt("Erase of more than one array", keyword.Line, keyword.Column) : new VbsEraseStmt(name.Text, keyword.Line, keyword.Column);

  /// <summary>The upper bound of an array; a second one is refused, at the variable's name, as VBScript arrays have one dimension here.</summary>
  private VbsExpr Bound(VbsExpr bound, bool more) {
    if (more)
      this._diagnostics.Add(Diagnostic.Create(VBScriptFrontend.UnsupportedConstruct, new(this._file, this._name!.Line, this._name.Column, this._name.Line, this._name.Column), "multi-dimensional arrays"));
    return bound;
  }

  private static VbsIfStmt If(VBScriptToken keyword, VbsExpr condition, VbsIfShape shape)
    => new(condition, shape.Then, shape.ElseIfs, shape.Else, keyword.Line, keyword.Column);

  private static VbsSelectStmt Select(VBScriptToken keyword, VbsExpr value, VbsSelectShape shape)
    => new(value, shape.Cases, shape.Else, keyword.Line, keyword.Column);

  private VbsDoLoopStmt Do(VBScriptToken keyword, VbsDoTest? pre, List<VbsStmt> body, VbsDoTest? post) {
    if (pre is not null && post is not null)
      this.Error(keyword, "Do...Loop cannot specify both a pre-condition and a post-condition");

    return post is not null
      ? new(IsPostCondition: true, IsUntil: post.Until, Condition: post.Condition, Body: body, keyword.Line, keyword.Column)
      : new(IsPostCondition: false, IsUntil: pre?.Until == true, Condition: pre?.Condition, Body: body, keyword.Line, keyword.Column);
  }

  private static VbsExitStmt Exit(VBScriptToken keyword, VBScriptToken kind) => new(kind.Kind switch {
    VBScriptTokenKind.KwFor => VbsExitKind.For,
    VBScriptTokenKind.KwDo => VbsExitKind.Do,
    VBScriptTokenKind.KwFunction => VbsExitKind.Function,
    VBScriptTokenKind.KwProperty => VbsExitKind.Property,
    _ => VbsExitKind.Sub
  }, keyword.Line, keyword.Column);

  private static VbsCallStmt CallStatement(VBScriptToken keyword, VbsExpr target)
    => target is VbsCallOrIndexExpr call ? new(call.Target, call.Arguments, keyword.Line, keyword.Column) : new(target, [], keyword.Line, keyword.Column);

  private static VbsStmt OnError(VBScriptToken keyword, VBScriptToken target) => target.Kind switch {
    VBScriptTokenKind.KwResume => new VbsOnErrorStmt(ResumeNext: true, keyword.Line, keyword.Column),
    VBScriptTokenKind.KwGoTo => new VbsUnsupportedStmt("On Error GoTo label", keyword.Line, keyword.Column),
    _ => new VbsOnErrorStmt(ResumeNext: false, keyword.Line, keyword.Column)
  };

  private static VbsStmt CallOrAssign(VBScriptToken start, VbsExpr subject, VbsCallTail tail) {
    if (tail.Assign) {
      return start.Kind == VBScriptTokenKind.LParen
        ? new VbsUnsupportedStmt("parenthesized assignment target", start.Line, start.Column)
        : new VbsAssignStmt(subject, tail.Values![0], IsSet: false, start.Line, start.Column);
    }

    // A statement in parentheses calls what they hold.
    if (subject is VbsParenExpr { Inner: var inner })
      subject = inner;
    if (tail.Values is { } arguments)
      return new VbsCallStmt(subject, arguments, start.Line, start.Column);

    // The parentheses of a call statement without Call around one argument make it a value: Inc(k) passes k by value.
    return subject is VbsCallOrIndexExpr call
      ? new VbsCallStmt(call.Target, call.Arguments is [var only] ? [Parenthesized(only)] : call.Arguments, start.Line, start.Column)
      : new VbsCallStmt(subject, [], start.Line, start.Column);
  }

  /// <summary>An expression in parentheses: kept as such where it could otherwise be passed by reference, a name, an element or a call.</summary>
  private static VbsExpr Parenthesized(VbsExpr inner)
    => inner is VbsIdentExpr or VbsCallOrIndexExpr or VbsMemberExpr ? new VbsParenExpr(inner, inner.Line, inner.Column) : inner;

  private static VbsBinaryOp Comparison(VBScriptToken token) => token.Kind switch {
    VBScriptTokenKind.Equal => VbsBinaryOp.Equal,
    VBScriptTokenKind.NotEqual => VbsBinaryOp.NotEqual,
    VBScriptTokenKind.Less => VbsBinaryOp.Less,
    VBScriptTokenKind.LessEqual => VbsBinaryOp.LessEqual,
    VBScriptTokenKind.Greater => VbsBinaryOp.Greater,
    VBScriptTokenKind.GreaterEqual => VbsBinaryOp.GreaterEqual,
    _ => VbsBinaryOp.Is
  };

  private static VbsExpr Fold(VbsExpr left, List<VbsOperation>? operations) {
    if (operations is null)
      return left;

    foreach (var operation in operations)
      left = new VbsBinaryExpr(operation.Operator, left, operation.Right, operation.Token.Line, operation.Token.Column);

    return left;
  }

  private static VbsExpr Suffixes(VbsExpr primary, List<VbsSuffix>? suffixes) {
    if (suffixes is null)
      return primary;

    foreach (var suffix in suffixes)
      primary = suffix.Member is { } member ? new VbsMemberExpr(primary, member.Text, member.Line, member.Column) : new VbsCallOrIndexExpr(primary, suffix.Arguments!, primary.Line, primary.Column);

    return primary;
  }

}
