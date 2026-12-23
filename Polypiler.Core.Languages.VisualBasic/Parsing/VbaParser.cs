using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.VisualBasic.Parsing;

/// <summary>An <c>Attribute name = value</c> line of a module.</summary>
internal sealed record VbaAttribute(string Name, VbaExpr Value);

/// <summary>The name, type and value of a <c>Const</c>.</summary>
internal sealed record VbaConst(string Name, VbaTypeRef? Type, VbaExpr Value);

/// <summary>The <c>As</c> clause of a <c>Function</c>: its type, and whether it returns an array of it.</summary>
internal sealed record VbaReturn(VbaTypeRef Type, bool IsArray);

/// <summary>A procedure after its <c>Function</c> or <c>Sub</c>: its name, parameters, return and body.</summary>
internal sealed record VbaProcedureParts(bool IsFunction, VbaToken Name, List<VbaParameter>? Parameters, VbaReturn? Returns, List<VbaStatement> Body);

/// <summary>The parentheses after a variable's name: its bounds, or <see langword="null"/> for a dynamic array.</summary>
internal sealed record VbaDimensions(List<VbaBound>? Bounds);

/// <summary>A part of a block: the token it starts at and its lines, or the line number a single-line <c>If</c> goes to.</summary>
internal sealed record VbaPart(VbaToken? Start, List<List<VbaStatement>> Lines, VbaToken? GoTo = null);

/// <summary>An <c>ElseIf</c> of a block <c>If</c>: its condition and its part.</summary>
internal sealed record VbaElseIfPart(VbaExpr Condition, VbaPart Part);

/// <summary>What follows <c>If condition Then</c>.</summary>
internal sealed record VbaIfShape(VbaPart Then, List<VbaElseIfPart> ElseIfs, VbaPart? Else, VbaToken? Close);

/// <summary>A <c>Case</c> of a <c>Select</c>: its clauses, <see langword="null"/> for <c>Case Else</c>, and its part.</summary>
internal sealed record VbaArm(List<VbaCaseClause>? Clauses, VbaPart Part);

/// <summary>The arms of a <c>Select Case</c>.</summary>
internal sealed record VbaSelectShape(List<VbaArm> Arms, VbaToken? Close);

/// <summary>The test of a <c>Do</c> loop: <c>Until</c> or <c>While</c>, and the condition.</summary>
internal sealed record VbaDoTest(bool Until, VbaExpr Condition);

/// <summary>What follows an expression: <c>.member</c> or an argument list.</summary>
internal sealed record VbaSuffix(string? Member, List<VbaExpr>? Arguments);

/// <summary>A binary operator and its right operand.</summary>
internal sealed record VbaOperation(string Operator, VbaExpr Right);

/// <summary>How a statement that starts with an expression goes on.</summary>
internal enum VbaCallForm {

  /// <summary><c>= value</c>: an assignment.</summary>
  Assign,

  /// <summary>Nothing after a call <c>F(a)</c>: the call of <c>F</c> with its arguments.</summary>
  Bare,

  /// <summary>A call <c>F(a)</c> with one argument goes on: <c>F (a) + 1, b</c> passes <c>(a) + 1</c> first.</summary>
  Parenthesized,

  /// <summary>The arguments of the procedure, without parentheses, or none.</summary>
  Arguments

}

/// <summary>What follows the expression a statement starts with.</summary>
internal sealed record VbaCallTail(VbaCallForm Form, List<VbaExpr> Values);

/// <summary>
/// The parser of a classic Visual Basic standard module, generated from <c>vba.pgram</c> - the grammar of
/// [MS-VBAL] section 5 - into <c>VbaParser.g.cs</c>. This is the hand-written half: the lexer as the token
/// source, the tokens the grammar reads by method, the frontend's messages for a missing item, the hook
/// of a single-line <c>If</c>, and the helpers the actions build <see cref="VbaNode"/>s with. Operator and
/// keyword spellings are made canonical, names keep their case. The first error ends the parse with a
/// <see cref="VbaSyntaxException"/> or, for a construct the frontend refuses by name, a
/// <see cref="VbaUnsupportedException"/>.
/// </summary>
internal sealed partial class VbaParser {

  /// <summary>The dialect a module is read as unless another is named: VBA 7 on a 64-bit host, which has every form the others have.</summary>
  public const string DefaultDialect = "vba7-64";

  /// <summary>The rules a parse may nest: deeper than any module, so that a source nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 200_000;

  private static readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase) {
    "And", "Or", "Xor", "Eqv", "Imp", "Not", "Mod", "Like", "Is", "To", "Step", "Then", "Else", "ElseIf", "End", "Next", "Loop", "Wend",
    "While", "Until", "Case", "Select", "If", "Do", "For", "Each", "In", "Dim", "Static", "Const", "Exit", "GoTo", "GoSub", "Return", "On",
    "Resume", "ReDim", "Preserve", "Erase", "Function", "Sub", "Property", "Type", "Enum", "Public", "Private", "Global", "Friend",
    "ByVal", "ByRef", "Optional", "ParamArray", "As", "New", "Set", "Let", "Call", "With", "Option", "True", "False", "Nothing", "Empty",
    "Null", "Declare", "Event", "Implements", "Stop"
  };

  private static readonly string[] _spellings = ["GoSub", "GoTo", "Mod", "And", "Or", "Xor", "Eqv", "Imp", "Like", "Is", "Do", "For", "Function", "Sub", "Property", "Return", "Stop", "Set", "With", "Nothing", "Empty", "Null", "New"];

  private readonly Stack<(int Line, VbaExpr Subject)> _subjects = new();
  private int _singleLine;

  private VbaParser(ITokenSource<VbaToken> tokens, string dialect) : base(tokens) {
    this.Profile = new GrammarProfile(new Dictionary<string, string> { ["dialect"] = dialect });
    base.MaxNesting = MaxNesting;
  }

  /// <summary>Reads a module.</summary>
  /// <param name="source">The text of the module.</param>
  /// <param name="dialect">The dialect: <c>vb6</c>, <c>vba6</c>, <c>vba7</c> or <c>vba7-64</c>.</param>
  /// <exception cref="VbaSyntaxException">The text is no module of the grammar.</exception>
  /// <exception cref="VbaUnsupportedException">The module has a construct the frontend refuses by name where it cannot be skipped.</exception>
  public static VbaModule Parse(string source, string dialect = DefaultDialect)
    => new VbaParser(new VbaTokenSource(VbaLexer.Tokenize(source, dialect == DefaultDialect)), dialect).ParseModule();

  /// <summary>A keyword as the Visual Basic editor spells it.</summary>
  internal static string Canonical(string word) => _spellings.FirstOrDefault(spelling => string.Equals(spelling, word, StringComparison.OrdinalIgnoreCase))
    ?? char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private VbaToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  /// <summary>A keyword: a name spelled as it, without regard to case.</summary>
  protected override VbaToken? ExpectKeyword(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == VbaTokenKind.Name && string.Equals(token.Text, text, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>An operator or a delimiter: a symbol spelled as it.</summary>
  protected override VbaToken? ExpectOperator(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == VbaTokenKind.Symbol && token.Text == text);
  }

  private VbaToken? Identifier() => this.Take(this.Peek() is { Kind: VbaTokenKind.Name } token && !_reserved.Contains(token.Text));

  private VbaToken? LineNumber() => this.Take(this.Peek() is { Kind: VbaTokenKind.Integer, Radix: false });

  private VbaToken? Zero() => this.Take(this.Peek() is { Kind: VbaTokenKind.Integer, Integer: 0 });

  private VbaToken? Comparison() => this.Take(this.Peek() is { Kind: VbaTokenKind.Symbol, Text: "=" or "<>" or "<" or "<=" or ">" or ">=" });

  private VbaToken? LineEnd() => this.Take(this.Peek().Kind is VbaTokenKind.End or VbaTokenKind.Eof);

  private VbaToken? Any() => this.Take(this.Peek().Kind is not (VbaTokenKind.End or VbaTokenKind.Eof));

  /// <summary>The token at the position, consumed by nothing: what a node's line and an error's place are taken from.</summary>
  private VbaToken Here() => this.Peek();

  // ---------------------------------------------------------------------------------------------
  // Errors: the frontend's messages

  private VbaSyntaxException Error(string message) => new(this.Peek().Line, message);

  /// <summary>A keyword or a symbol that must follow.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Error($"expected '{expected}' but found '{this.Peek().Describe()}'");

  /// <summary>A construct that must follow, by the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "Primary" => this.Error($"expected an expression but found '{this.Peek().Describe()}'"),
    "TypeRef" => this.Error("expected a type"),
    "MemberName" => this.Error("expected a member name"),
    "ExitWord" => this.Error("expected Do, For, Function, Sub or Property"),
    "COMPARISON" => this.Error("expected a comparison after Is"),
    "StatementTail" or "EndStatement" => this.Error($"unexpected '{this.Peek().Describe()}'"),
    "Declaration" => this.Error($"'{this.Peek().Describe()}' cannot start a declaration of a standard module"),
    // Every other forced construct is a name, or a rule that never fails.
    _ => this.Error($"expected a name but found '{this.Peek().Describe()}'")
  };

  /// <summary>A source nested past <see cref="MaxNesting"/> rules.</summary>
  protected override Exception NestingExceeded() => this.Error($"the module nests deeper than {MaxNesting} levels");

  // ---------------------------------------------------------------------------------------------
  // Hooks and predicates

  private void EnterSingle() => ++this._singleLine;

  private void LeaveSingle() => --this._singleLine;

  /// <summary>Whether the statement ends here: the end of the line, <c>:</c>, or <c>Else</c> in a single-line <c>If</c>.</summary>
  private bool AtStatementEnd {
    get {
      var token = this.Peek();
      return token.Kind is VbaTokenKind.End or VbaTokenKind.Eof || token.Is(":") || this._singleLine > 0 && token.Is("Else");
    }
  }

  private bool more() => !this.AtStatementEnd;

  private bool at_end() => this.AtStatementEnd;

  /// <summary>Whether the declaration skipped is a block, spelled as one: <c>Property</c> or <c>Friend</c>, up to its <c>End</c>.</summary>
  private bool block_unit() => this.TokenAt(this.Mark - 1).Text is "Property" or "Friend";

  private bool subject_call() => this._subjects.Peek().Subject is VbaCall;

  private bool subject_one_argument() => this._subjects.Peek().Subject is VbaCall { Arguments.Count: 1 };

  // ---------------------------------------------------------------------------------------------
  // Nodes

  private VbaModule ModuleNode(List<object> items) {
    string? name = null;
    var declarations = new List<VbaDeclaration>();
    foreach (var item in items) {
      if (item is VbaDeclaration declaration)
        declarations.Add(declaration);
      else if (item is VbaAttribute { Value: VbaString text } attribute && string.Equals(attribute.Name, "VB_Name", StringComparison.OrdinalIgnoreCase))
        name = text.Value;
    }

    return new(name, declarations);
  }

  private static bool IsPublic(VbaToken? modifier) => modifier is not null && (modifier.Is("Public") || modifier.Is("Global"));

  private static bool IsPrivate(VbaToken? modifier) => modifier is not null && modifier.Is("Private");

  private VbaTypeDeclaration TypeDeclaration(VbaToken start, VbaToken? modifier, VbaToken name, List<VbaVariable> fields, VbaToken end)
    => end.Kind == VbaTokenKind.Eof ? throw new VbaSyntaxException(start.Line, "Type has no End Type") : new(!IsPrivate(modifier), name.Text, fields, start.Line);

  private VbaEnumDeclaration EnumDeclaration(VbaToken start, VbaToken? modifier, VbaToken name, List<VbaEnumMember> members, VbaToken end)
    => end.Kind == VbaTokenKind.Eof ? throw new VbaSyntaxException(start.Line, "Enum has no End Enum") : new(!IsPrivate(modifier), name.Text, members, start.Line);

  private VbaProcedure Procedure(VbaToken start, VbaToken? modifier, VbaProcedureParts parts) {
    var returns = parts.IsFunction ? parts.Returns?.Type ?? Suffixed(parts.Name.Suffix, start.Line) : null;
    return new(!IsPrivate(modifier), parts.IsFunction, parts.Name.Text, parts.Parameters ?? [], returns, parts.Returns?.IsArray == true, parts.Body, start.Line);
  }

  private VbaVariable Variable(VbaToken start, VbaToken name, VbaDimensions? dimensions, VbaTypeRef? type)
    => new(name.Text, type ?? Suffixed(name.Suffix, start.Line), dimensions is { Bounds: null }, dimensions?.Bounds ?? [], start.Line);

  /// <summary>The type a type character declares: <c>%</c> Integer, <c>&amp;</c> Long, <c>^</c> LongLong, <c>!</c> Single, <c>#</c> Double, <c>$</c> String, <c>@</c> Currency.</summary>
  private static VbaTypeRef? Suffixed(string suffix, int line) => suffix switch {
    "%" => new("Integer", line),
    "&" => new("Long", line),
    "^" => new("LongLong", line),
    "!" => new("Single", line),
    "#" => new("Double", line),
    "$" => new("String", line),
    "@" => new("Currency", line),
    _ => null
  };

  private static VbaTypeRef TypeName(VbaToken first, List<VbaToken> qualifiers, bool fixedLength) {
    var name = first.Text + string.Concat(qualifiers.Select(qualifier => "." + qualifier.Text));
    return new(fixedLength ? name + " * n" : name, first.Line);
  }

  /// <summary>The statements of a block, which ends at its closing words or, where they are missing, at the end of the module with an error at the line it starts on.</summary>
  private static List<VbaStatement> Block(VbaToken start, List<List<VbaStatement>> lines, VbaToken end, string closer)
    => end.Kind == VbaTokenKind.Eof ? throw new VbaSyntaxException(start.Line, $"the block has no closing {closer}") : Flatten(lines);

  private static List<VbaStatement> Flatten(List<List<VbaStatement>> lines) {
    var statements = new List<VbaStatement>();
    foreach (var line in lines)
      statements.AddRange(line);

    return statements;
  }

  private static List<VbaStatement> Statements(VbaPart part, int line)
    => part.GoTo is { } target ? [new VbaGoTo(target.Text, line)] : Flatten(part.Lines);

  private VbaIfShape IfShape(VbaPart first, List<VbaElseIfPart> elseIfs, VbaPart? otherwise, VbaToken close) {
    if (close.Kind == VbaTokenKind.Eof)
      throw new VbaSyntaxException((otherwise ?? (elseIfs.Count > 0 ? elseIfs[^1].Part : first)).Start!.Line, "the block has no closing End If");

    return new(first, elseIfs, otherwise, close);
  }

  private VbaIf If(VbaToken keyword, VbaExpr condition, VbaIfShape shape) {
    var branches = new List<VbaIfBranch> { new(condition, Statements(shape.Then, keyword.Line)) };
    foreach (var elseIf in shape.ElseIfs)
      branches.Add(new(elseIf.Condition, Flatten(elseIf.Part.Lines)));

    return new(branches, shape.Else is null ? null : Flatten(shape.Else.Lines), keyword.Line);
  }

  private VbaSelectShape SelectShape(VbaArm first, List<VbaArm> more, VbaToken close) {
    var arms = new List<VbaArm>(more.Count + 1) { first };
    arms.AddRange(more);
    if (close.Kind == VbaTokenKind.Eof)
      throw new VbaSyntaxException(arms[^1].Part.Start!.Line, "the block has no closing End Select");

    return new(arms, close);
  }

  private VbaSelect Select(VbaToken keyword, VbaExpr value, VbaSelectShape shape) {
    var cases = new List<VbaCase>();
    List<VbaStatement>? otherwise = null;
    foreach (var arm in shape.Arms) {
      if (arm.Clauses is { } clauses)
        cases.Add(new(clauses, Flatten(arm.Part.Lines)));
      else
        otherwise = Flatten(arm.Part.Lines);
    }

    return new(value, cases, otherwise, keyword.Line);
  }

  private VbaFor For(VbaToken variable, VbaExpr start, VbaExpr end, VbaExpr? step, List<VbaStatement> body, VbaToken? named, VbaToken keyword) {
    if (named is not null && !string.Equals(named.Text, variable.Text, StringComparison.OrdinalIgnoreCase))
      throw this.Error($"Next {named.Text} closes the loop of {variable.Text}");

    return new(variable.Text, start, end, step, body, keyword.Line);
  }

  private static VbaDo Do(VbaToken keyword, VbaDoTest? pre, List<VbaStatement> body, VbaDoTest? post) {
    if (pre is not null && post is not null)
      throw new VbaSyntaxException(keyword.Line, "a Do loop has a test at both ends");

    return post is not null ? new(false, post.Until, post.Condition, body, keyword.Line) : new(true, pre?.Until == true, pre?.Condition, body, keyword.Line);
  }

  private static VbaStatement OnError(VbaToken target, VbaToken keyword) => target switch {
    { Kind: VbaTokenKind.Symbol } => new VbaUnsupported("On Error GoTo -1", keyword.Line),
    { Kind: VbaTokenKind.Integer, Integer: 0 } => new VbaOnError("0", keyword.Line),
    _ => new VbaOnError(target.Text, keyword.Line)
  };

  private static VbaCallStatement CallStatement(VbaExpr called, VbaToken keyword)
    => called is VbaCall call ? new(call.Target, call.Arguments, keyword.Line) : new(called, [], keyword.Line);

  /// <summary><c>Debug.Print</c> and its output list: the call of <c>Debug.Print</c> with the items and separators as its arguments.</summary>
  private static VbaCallStatement Print(VbaToken debug, VbaToken print, List<VbaExpr> items)
    => new(new VbaMember(new VbaName(debug.Text, "", debug.Line), print.Text, debug.Line), items, debug.Line);

  private VbaExpr PushSubject(VbaToken start, VbaExpr subject) {
    this._subjects.Push((start.Line, subject));
    return subject;
  }

  /// <summary>The first argument of a call statement <c>F (a)</c>, as the operand an expression goes on from.</summary>
  private VbaExpr ContinuedHead() {
    var (line, subject) = this._subjects.Peek();
    return new VbaParenthesized(((VbaCall)subject).Arguments[0], line);
  }

  private VbaStatement Finish(VbaCallTail tail) {
    var (line, subject) = this._subjects.Pop();
    return tail.Form switch {
      VbaCallForm.Assign => new VbaAssign(subject, tail.Values[0], line),
      VbaCallForm.Bare => new VbaCallStatement(((VbaCall)subject).Target, [.. ((VbaCall)subject).Arguments], line),
      VbaCallForm.Parenthesized => new VbaCallStatement(((VbaCall)subject).Target, tail.Values, line),
      _ => new VbaCallStatement(subject, tail.Values, line)
    };
  }

  private static VbaExpr Target(VbaToken name, List<VbaToken> members) {
    VbaExpr expression = new VbaName(name.Text, "", name.Line);
    foreach (var member in members)
      expression = new VbaMember(expression, member.Text, name.Line);

    return expression;
  }

  private static string Operator(VbaToken token) => token.Kind == VbaTokenKind.Name ? Canonical(token.Text) : token.Text;

  private static VbaExpr Fold(VbaExpr left, List<VbaOperation>? operations) {
    if (operations is null)
      return left;

    foreach (var operation in operations)
      left = new VbaBinary(left, operation.Operator, operation.Right, left.Line);

    return left;
  }

  private static VbaExpr Suffixes(VbaExpr primary, List<VbaSuffix>? suffixes) {
    if (suffixes is null)
      return primary;

    foreach (var suffix in suffixes)
      primary = suffix.Member is { } member ? new VbaMember(primary, member, primary.Line) : new VbaCall(primary, suffix.Arguments!, primary.Line);

    return primary;
  }

}
