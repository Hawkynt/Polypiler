using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>The for-head the preamble hands to the tail.</summary>
internal enum ForTailKind {
  In,
  Of,
  Classic,
}

/// <summary>What a class member or object property reads as.</summary>
internal enum MemberUse {
  Field,
  Method,
  Get,
  Set,
}

internal sealed record BinaryTailData(JsParserToken Op, Node Right, int End);

internal sealed record ConditionalTailData(Node Consequent, Node Alternate, int End);

internal sealed record ForTailData(ForTailKind Kind, JsParserToken? Keyword, Node? First, Node? Second, Node Body);

internal sealed record AssignTailData(object Op, Node Right, int End);

internal sealed record TemplatePieceData(object Expression, object Chunk);

internal sealed record OptionsData(object Source, object? Options);

/// <summary>A computed member name: the expression between the brackets.</summary>
internal sealed record ComputedNameData(Node Expression, int Open);

/// <summary>A parameter list with the parenthesis it opened at.</summary>
internal sealed record ParamsData(JsParserToken Open, List<Node> Raw) {

  /// <summary>The parameters.</summary>
  public List<Node> Items => this.Raw;

}

/// <summary>One class member or object property, read before the static word is folded in.</summary>
internal sealed record MemberParts(object Key, MemberUse Use, ParamsData Params, Node? Value, JsParserToken? Generator, JsParserToken? Modifier);

internal sealed record MemberTailMarker(Node Property, bool Optional);

internal sealed record IndexTailMarker(Node Expression, bool Optional, int End);

internal sealed record CallTailMarker(List<Node> Arguments, bool Optional, int End);

internal sealed record TaggedTailMarker(Node Quasi);

/// <summary>The comma of an array that separates or leaves a hole, and the member a stray separator leaves none for.</summary>
internal sealed class ElisionNode : Expression {

  private ElisionNode()
    : base(default) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Unknown;

  /// <summary>The one instance every elision captures.</summary>
  internal static readonly ElisionNode Instance = new();

}

/// <summary>
/// The hand-written half of the JavaScript parser: the node builders the actions of <c>js.pgram</c>
/// call, the guards the grammar reads, the hooks that thread the contexts ECMA-262 carries through
/// its goals, and the literals' cooking. The generated half reads; this one gives meaning.
/// </summary>
internal partial class JsParser {

  private readonly JsSource _source;

  /// <summary>The contexts the open hooks hold: bit 0 <c>no_in</c>, bit 1 yieldable, bit 2 awaitable, bit 3
  /// inside a function, bit 4 in what may be an arrow's parameters.</summary>
  private int _flags;

  private readonly Stack<int> _hookStates = new();

  /// <summary>The list element an elision captures.</summary>
  internal static readonly ElisionNode Hole = ElisionNode.Instance;

  private const int NoIn = 1;
  private const int Yieldable = 2;
  private const int Awaitable = 4;
  private const int FunctionScope = 8;
  private const int ArrowParams = 16;

  /// <summary>Whether the goal reads the module productions and runs the program strict.</summary>
  private readonly bool _module;

  private JsParser(JsSource source, bool module, int maxNesting)
    : base(new JsLexer(source)) {
    this._source = source;
    this._module = module;
    base.MaxNesting = maxNesting;
  }

  /// <summary>The stack of the thread <see cref="ParseFileOnItsOwnStack"/> parses on, as deep as Go's.</summary>
  public const int ParseStackSize = 64 * 1024 * 1024;

  /// <summary>The rules that thread's stack lets nest: some two thousand brackets, each a chain of precedence levels.</summary>
  public new const int MaxNesting = 50_000;

  /// <summary>Parses a source on a thread of its own with a stack of <see cref="ParseStackSize"/>.</summary>
  /// <param name="source">The source.</param>
  /// <param name="module">Whether to read the module goal; the script goal is read when it is <c>false</c>.</param>
  /// <returns>The program.</returns>
  public static Program ParseFileOnItsOwnStack(JsSource source, bool module = false) {
    Program? program = null;
    ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() => {
      try {
        program = ParseFile(source, module, MaxNesting);
      } catch (Exception exception) {
        failure = ExceptionDispatchInfo.Capture(exception);
      }
    }, ParseStackSize);
    thread.Start();
    thread.Join();
    failure?.Throw();
    return program!;
  }

  /// <summary>Parses a source on the calling thread.</summary>
  /// <param name="source">The source.</param>
  /// <param name="module">Whether to read the module goal; the script goal is read when it is <c>false</c>.</param>
  /// <returns>The program.</returns>
  public static Program ParseFile(JsSource source, bool module = false) => ParseFile(source, module, DefaultMaxNesting);

  private static Program ParseFile(JsSource source, bool module, int maxNesting) {
    var parser = new JsParser(source, module, maxNesting);
    try {
      var program = parser.ParseProgram();
      parser.ApplyStrictness(program);
      parser.CheckExports(program);
      return program;
    } catch (JsSyntaxException exception) {
      throw new SyntaxErrorException(new SyntaxError(source.Start(exception.Offset), exception.Message));
    } catch (SyntaxErrorException exception) {
      throw ShapeError(source, exception);
    }
  }

  /// <summary>
  /// Gives a refusal from the grammar the shape of the oracle's: the token at the offense is spelled
  /// out - <c>identifier 'a'</c>, <c>'&lt;/&gt;'</c>, <c>number</c> - and the message ends with its
  /// one-based line and column in brackets, as the oracle's raise appends them.
  /// </summary>
  private static SyntaxErrorException ShapeError(JsSource source, SyntaxErrorException exception) {
    var error = exception.Error;
    var message = error.Message switch {
      "Unexpected token" => "Unexpected " + source.DescribeAt(error.Position.Offset),
      _ => error.Message,
    };

    return new SyntaxErrorException(error with { Message = $"{message} ({error.Position.Line}:{error.Position.Column + 1})" });
  }

  /// <summary>
  /// Marks every block that opens a strict run: a function's or arrow's body is strict when the code
  /// around it is or its own first statement is <c>'use strict'</c>; a class runs always strict;
  /// the blocks between are never marked on their own.
  /// </summary>
  private void ApplyStrictness(Program program) {
    this.ApplyStrictness(program, program.Strict, false);
  }

  private void ApplyStrictness(Node node, bool inherited, bool isBody) {
    var strict = node switch {
      Function function => inherited || HasUseStrict(function.Body),
      FunctionDeclaration declaration => inherited || HasUseStrict(declaration.Body),
      ArrowFunctionExpression arrow => inherited || HasUseStrict(arrow.Body),
      ClassDeclaration or ClassExpression => true,
      _ => inherited,
    };

    if (isBody && strict && node is BlockStatement block)
      block.Strict = true;

    if (strict)
      this.CheckStrictShape(node);

    if (node is ObjectExpression shape)
      this.CheckShorthands(shape);

    var underFunction = node is Function or FunctionDeclaration or ArrowFunctionExpression;
    foreach (var child in node.ChildNodes)
      this.ApplyStrictness(child, strict, underFunction && child is BlockStatement);

    static bool HasUseStrict(Node? body)
      => body is BlockStatement statement && statement.Body.Count > 0
        && statement.Body[0] is ExpressionStatement { Expression: StringLiteral { Value: "use strict" } };
  }

  /// <summary>Refuses <c>{ a = 1 }</c> where no assignment made a pattern of it, at the equals sign.</summary>
  private void CheckShorthands(ObjectExpression shape) {
    foreach (var member in shape.Properties)
      if (member is Property { Value: AssignmentPattern { InitializerAt: >= 0 } pattern })
        throw this.Refusal(pattern.InitializerAt, "Invalid shorthand property initializer");
  }

  /// <summary>Refuses a <c>with</c> and a legacy octal literal inside a strict run, as the oracle does from their start.</summary>
  private void CheckStrictShape(Node node) {
    if (node is WithStatement)
      throw this.Refusal(node.Range.Start, "Strict mode code may not include a with statement");

    if (node is not (NumericLiteral or BigIntLiteral))
      return;

    var text = this._source.Text[node.Range.Start..node.Range.End].TrimEnd('n');
    if (text.Length > 1 && text[0] == '0' && char.IsAsciiDigit(text[1]))
      throw new SyntaxErrorException(new SyntaxError(this._source.Start(node.Range.Start), "Octal literals are not allowed in strict mode"));
  }

  /// <summary>
  /// Refuses a name a module exports twice, and a name listed in <c>export { }</c> that the module
  /// never declares - the oracle checks the latter once the module is whole, since the export may
  /// stand before its declaration.
  /// </summary>
  private void CheckExports(Program program) {
    if (program.SourceType != SourceType.Module)
      return;

    var declared = new HashSet<string>(StringComparer.Ordinal);
    var exported = new HashSet<string>(StringComparer.Ordinal);
    foreach (var statement in program.Body) {
      foreach (var name in DeclaredNames(statement))
        declared.Add(name.Name);

      foreach (var (name, at) in ExportedNames(statement))
        if (!exported.Add(name))
          throw this.Refusal(at, $"Duplicate export of '{name}'");
    }

    foreach (var statement in program.Body)
      if (statement is ExportNamedDeclaration { Source: null } export)
        foreach (var specifier in export.Specifiers)
          if (specifier is ExportSpecifier { Local: Identifier local } && !declared.Contains(local.Name))
            throw this.Refusal(local.Range.Start, $"Export '{local.Name}' is not defined in module");
  }

  /// <summary>The names a statement of the module declares at its own level.</summary>
  private static IEnumerable<Identifier> DeclaredNames(Node statement) => statement switch {
    FunctionDeclaration { Id: { } name } => [name],
    ClassDeclaration { Id: { } name } => [name],
    VariableDeclaration declaration => declaration.Declarations.SelectMany(declarator => BoundNames(((VariableDeclarator)declarator).Id)),
    ImportDeclaration declaration => declaration.Specifiers.Select(specifier => (Identifier)((ImportDeclarationSpecifier)specifier).Local),
    ExportNamedDeclaration { Declaration: { } inner } => DeclaredNames(inner),
    ExportDefaultDeclaration export => DeclaredNames(export.Declaration),
    _ => [],
  };

  /// <summary>The names a statement hands out of the module, each with the place a second one is refused at.</summary>
  private static IEnumerable<(string Name, int At)> ExportedNames(Node statement) => statement switch {
    ExportNamedDeclaration { Declaration: { } inner } => DeclaredNames(inner).Select(name => (name.Name, name.Range.Start)),
    ExportNamedDeclaration export => export.Specifiers.Select(specifier => ExportedName(((ExportSpecifier)specifier).Exported)),
    ExportAllDeclaration { Exported: { } name } => [ExportedName(name)],
    ExportDefaultDeclaration export => [("default", export.DefaultAt)],
    _ => [],
  };

  private static (string Name, int At) ExportedName(Node name)
    => (name is Identifier identifier ? identifier.Name : (string)((StringLiteral)name).Value!, name.Range.Start);

  private static IEnumerable<Identifier> BoundNames(Node target) => target switch {
    Identifier identifier => [identifier],
    AssignmentPattern pattern => BoundNames(pattern.Left),
    RestElement rest => BoundNames(rest.Argument),
    ArrayPattern array => array.Elements.OfType<Node>().SelectMany(BoundNames),
    ObjectPattern shape => shape.Properties.SelectMany(BoundNames),
    Property property => BoundNames(property.Value),
    _ => [],
  };

  private SyntaxErrorException Refusal(int offset, string message) => new(new SyntaxError(this._source.Start(offset), message));

  // ---------------------------------------------------------------------------------------------
  // Guards - the questions the grammar asks the moment it stands before a token

  /// <summary>A word of the grammar is a name in the source: a string that spells one is still a string.</summary>
  protected override JsParserToken? ExpectKeyword(string text)
    => this.Peek().Kind == JsTokenKind.Name ? base.ExpectKeyword(text) : this.Expect(JsTokenKind.Name);

  private bool after_nl() => this.Peek().NewlineBefore;

  private bool no_nl() => !this.Peek().NewlineBefore;

  private bool free_name() {
    var token = this.Peek();
    return token.Kind != JsTokenKind.Name || !JsSource.IsReservedWord(token.Text);
  }

  private bool in_module() => this._module;

  private bool await_ok() => this.in_awaitable() || this._module && (this._flags & FunctionScope) == 0;

  // A declared class must carry a name: what follows it instead - the brace, the heritage, anything
  // - is where the oracle points its refusal.
  private bool class_headless() => this.Peek().Kind != JsTokenKind.Name || this.Peek().Text == "extends";

  private bool in_allowed() => (this._flags & NoIn) == 0;

  private bool in_yieldable() => (this._flags & Yieldable) != 0;

  private bool in_awaitable() => (this._flags & Awaitable) != 0;

  private bool let_declared() {
    var token = this.Peek();
    return token.Kind is JsTokenKind.Name or JsTokenKind.OpenBracket or JsTokenKind.OpenBrace
      && token.Text is not ("in" or "of");
  }

  private bool method_after_kw()
    => this.Peek().Kind is JsTokenKind.Name or JsTokenKind.PrivateName or JsTokenKind.String or JsTokenKind.Numeric or JsTokenKind.BigInt or JsTokenKind.OpenBracket;

  // Behind the chunk that closed its template no interpolation follows, whatever stands there.
  private bool piece_open() => this.TokenAt(this.Mark - 1).Kind == JsTokenKind.TemplateMid;

  // A try needs one of its two handlers; before any other token the oracle names what is missing.
  private bool no_handler() => this.Peek() is not { Kind: JsTokenKind.Name, Text: "catch" or "finally" };

  // ---------------------------------------------------------------------------------------------
  // Hooks - the contexts a function opens and closes; the memo table keys on them through @state

  private void RecomputeState() => this.MemoState = this._flags;

  private void Enter(int bits) {
    this._hookStates.Push(this._flags);
    this._flags |= bits;
    this.RecomputeState();
  }

  private void Leave() {
    this._flags = this._hookStates.Pop();
    this.RecomputeState();
  }

  private void EnterNoIn() => this.Enter(NoIn);

  private void LeaveNoIn() => this.Leave();

  // Parentheses open the test again: the for-initializer's no-in restriction does not reach inside them.
  private void EnterInParen() {
    this._hookStates.Push(this._flags);
    this._flags &= ~(NoIn | ArrowParams);
    this.RecomputeState();
  }

  private void LeaveInParen() => this.Leave();

  // What stands between the parentheses may still turn out to be an expression or the arguments of a
  // call to `async`, so nothing in there is refused on the spot.
  private void EnterArrowParams() => this.Enter(ArrowParams);

  private void LeaveArrowParams() => this.Leave();

  // Every hook that opens a function's or arrow's or static block's body marks it: an await is at
  // the module's own level only outside all of them.
  private void EnterYieldable() => this.Enter(Yieldable | FunctionScope);

  private void LeaveYieldable() => this.Leave();

  private void EnterAwaitable() => this.Enter(Awaitable | FunctionScope);

  private void LeaveAwaitable() => this.Leave();

  private void EnterPlain() {
    this._hookStates.Push(this._flags);
    this._flags = this._flags & NoIn | FunctionScope;
    this.RecomputeState();
  }

  private void LeavePlain() => this.Leave();

  private void EnterUnawaited() {
    this._hookStates.Push(this._flags);
    this._flags = this._flags & ~Awaitable | FunctionScope;
    this.RecomputeState();
  }

  private void LeaveUnawaited() => this.Leave();

  // ---------------------------------------------------------------------------------------------
  // Places

  private int Here() => this.TokenAt(this.Mark - 1).End.Offset;

  private static Range Span(Node from, Node to) => new(from.Range.Start, to.Range.End);

  private static Range Span(Node from, int end) => new(from.Range.Start, end);

  private static Range Span(JsParserToken from, Node to) => new(from.Start.Offset, to.Range.End);

  private static Range Span(JsParserToken from, int end) => new(from.Start.Offset, end);

  private T At<T>(T node) where T : Node {
    var (startLine, startColumn) = this._source.Position(node.Range.Start);
    var (endLine, endColumn) = this._source.Position(node.Range.End);
    node.Location = new SourceLocation(new Position(startLine, startColumn), new Position(endLine, endColumn));
    return node;
  }

  // ---------------------------------------------------------------------------------------------
  // Statements

  private Program ProgramNode(List<Statement> body) {
    var program = new Program(new Range(0, this.Here()));
    foreach (var statement in body)
      program.AddStatement(statement);

    program.SourceType = this._module ? SourceType.Module : SourceType.Script;
    program.Strict = this._module
      || body.Count > 0 && body[0] is ExpressionStatement { Expression: StringLiteral { Value: "use strict" } };
    return this.At(program);
  }

  private Statement EmptyNode(JsParserToken token) => this.At(new EmptyStatement(new Range(token.Start.Offset, token.End.Offset)));

  private Statement BlockNode(JsParserToken open, List<Statement> body)
    => this.At(new BlockStatement(body, Span(open, this.Here())));

  private Statement WithNode(JsParserToken keyword, Node value, Node body)
    => this.At(new WithStatement((Expression)value, (Statement)body, Span(keyword, body)));

  private Statement IfNode(JsParserToken keyword, Node test, Node consequent, Node? alternate)
    => this.At(new IfStatement((Expression)test, (Statement)consequent, (Statement?)alternate, Span(keyword, alternate ?? consequent)));

  private Statement WhileNode(JsParserToken keyword, Node test, Node body)
    => this.At(new WhileStatement((Expression)test, (Statement)body, Span(keyword, body)));

  private Statement DoWhileNode(JsParserToken keyword, Node body, JsParserToken whileToken, Node test)
    => this.At(new DoWhileStatement((Statement)body, (Expression)test, new Range(keyword.Start.Offset, this.Here())));

  private Statement ForNode(JsParserToken keyword, JsParserToken? awaitToken, object? preamble, object tailData) {
    var init = preamble is Node node and not ElisionNode ? node : null;
    var tail = (ForTailData)tailData;
    if (tail.Kind != ForTailKind.Classic && init is not (null or VariableDeclaration))
      init = this.Target(init, "Invalid left-hand side in for-loop");

    var body = (Statement)tail.Body;
    return tail.Kind switch {
      ForTailKind.In => this.At(new ForInStatement(init!, (Expression)tail.Second!, body, Span(keyword, body))),
      ForTailKind.Of => this.At(new ForOfStatement(init!, (Expression)tail.Second!, body, Span(keyword, body), awaitToken.HasValue)),
      _ => this.At(new ForStatement(init, (Expression?)tail.First, (Expression?)tail.Second, body, Span(keyword, body))),
    };
  }

  private Statement BreakOrContinue(JsParserToken keyword, Node? label, bool isContinue) {
    var range = new Range(keyword.Start.Offset, this.Here());
    return isContinue
      ? this.At(new ContinueStatement((Identifier?)label, range))
      : this.At(new BreakStatement((Identifier?)label, range));
  }

  private Statement ReturnNode(JsParserToken keyword, Node? argument)
    => this.At(new ReturnStatement((Expression?)argument, new Range(keyword.Start.Offset, this.Here())));

  private Statement ThrowNode(JsParserToken keyword, Node argument)
    => this.At(new ThrowStatement((Expression)argument, new Range(keyword.Start.Offset, this.Here())));

  private Statement TryNode(JsParserToken keyword, Node block, Node? handler, Node? finalizer)
    => this.At(new TryStatement((BlockStatement)block, (CatchClause?)handler, (BlockStatement?)finalizer,
        Span(keyword, finalizer ?? handler ?? block)));

  private Node CatchNode(JsParserToken keyword, Node? parameter, Node body)
    => this.At(new CatchClause(parameter, (BlockStatement)body, Span(keyword, body)));

  private Statement SwitchNode(JsParserToken keyword, Node discriminant, List<Node> cases)
    => this.At(new SwitchStatement((Expression)discriminant, cases, Span(keyword, this.Here())));

  private Node SwitchCaseNode(JsParserToken keyword, Node? test, List<Statement> consequent)
    => this.At(new SwitchCase((Expression?)test, consequent,
        new Range(keyword.Start.Offset, consequent.Count > 0 ? consequent[consequent.Count - 1].Range.End : this.Here())));

  private Statement DebuggerNode(JsParserToken keyword) => this.At(new DebuggerStatement(new Range(keyword.Start.Offset, this.Here())));

  private Statement VarNode(object keyword, List<Node> declarations) {
    var token = (JsParserToken)keyword;
    var kind = token.Text switch {
      "var" => VariableDeclarationKind.Var,
      "let" => VariableDeclarationKind.Let,
      _ => VariableDeclarationKind.Const,
    };
    return this.At(new VariableDeclaration(kind, declarations, new Range(token.Start.Offset, this.Here())));
  }

  // The declarator reaches to the last token its initializer read - the parentheses around the
  // initializer's expression included - as the oracle's does.
  private Node DeclaratorNode(Node binding, Node? init)
    => this.At(new VariableDeclarator(binding, (Expression?)init, new Range(binding.Range.Start, this.Here())));

  private Statement LabeledNode(Node label, Node body)
    => this.At(new LabeledStatement((Identifier)label, (Statement)body, Span(label, body)));

  private Statement ExpressionStatementNode(JsParserToken start, Node expression)
    => this.At(new ExpressionStatement((Expression)expression, new Range(start.Start.Offset, this.Here())));

  // ---------------------------------------------------------------------------------------------
  // Functions and classes

  private Function FunctionExprNode(JsParserToken keyword, JsParserToken? star, Node? name, object parameters, Node body, bool isAsync) {
    var list = ((ParamsData)parameters).Items;
    return this.At(new FunctionExpression((Identifier?)name, list, body, isAsync, star.HasValue, Span(keyword, body)));
  }

  private Statement FunctionDeclNode(JsParserToken keyword, JsParserToken? star, Node? name, object parameters, Node body, bool isAsync) {
    var list = ((ParamsData)parameters).Items;
    return this.At(new FunctionDeclaration((Identifier?)name, list, body, isAsync, star.HasValue, Span(keyword, body)));
  }

  private ClassDeclaration ClassNode(JsParserToken keyword, Node? name, Node? heritage, Node body)
    => this.At(new ClassDeclaration((Identifier)name!, (Expression?)heritage, (ClassBody)body, Span(keyword, body)));

  private ClassExpression ClassExprNode(JsParserToken keyword, Node? name, Node? heritage, Node body)
    => this.At(new ClassExpression((Identifier?)name, (Expression?)heritage, (ClassBody)body, Span(keyword, body)));

  private Node ClassBodyNode(JsParserToken open, List<Node> members) => this.At(new ClassBody(Filled(members), Span(open, this.Here())));

  private Node StaticBlockNode(JsParserToken staticToken, List<Statement> body) => this.At(new StaticBlock(body, Span(staticToken, this.Here())));

  private MemberParts MethodParts(object key, object parameters, Node body, MemberUse use, JsParserToken? star, JsParserToken? modifier)
    => new(key, use, (ParamsData)parameters, body, star, modifier);

  private MemberParts FieldParts(object key, Node? initializer)
    => new(key, MemberUse.Field, new ParamsData(default, []), initializer, null, null);

  private Node MemberDone(MemberParts parts, JsParserToken? staticToken) {
    var (key, computed) = this.Key(parts.Key);
    var isStatic = staticToken.HasValue;
    var start = staticToken.HasValue ? staticToken.Value.Start.Offset : StartOf(parts, key);
    if (parts.Use == MemberUse.Field)
      return this.At(new PropertyDefinition(key, (Expression?)parts.Value, PropertyKind.Property, computed, isStatic,
          new Range(start, this.Here())));

    var function = this.MemberFunction(parts, key);
    var kind = parts.Use switch {
      MemberUse.Get => PropertyKind.Get,
      MemberUse.Set => PropertyKind.Set,
      _ => isStatic || computed || key is not (Identifier { Name: "constructor" } or StringLiteral { Value: "constructor" }) ? PropertyKind.Method : PropertyKind.Constructor,
    };
    return this.At(new MethodDefinition(key, function, kind, computed, isStatic, new Range(start, parts.Value!.Range.End)));
  }

  private static int StartOf(MemberParts parts, Node key) => parts.Modifier?.Start.Offset ?? parts.Generator?.Start.Offset ?? KeyStart(parts.Key, key);

  /// <summary>Where a key begins: a computed one begins at its bracket, the oracle's ranges hold the bracket.</summary>
  private static int KeyStart(object key, Node resolved) => key is ComputedNameData computed ? computed.Open : resolved.Range.Start;

  private FunctionExpression MemberFunction(MemberParts parts, Node key) {
    var parameters = parts.Params.Items;
    var body = parts.Value!;
    var functionRange = new Range(parts.Params.Open.Start.Offset, body.Range.End);
    return this.At(new FunctionExpression(null, parameters, body,
      isAsync: parts.Modifier?.Text == "async", generator: parts.Generator.HasValue, functionRange));
  }

  private Node ObjectMethodNode(object key, object parameters, Node body, MemberUse use, JsParserToken? star, JsParserToken? modifier) {
    var (name, computed) = this.Key(key);
    var parts = new MemberParts(key, use, (ParamsData)parameters, body, star, modifier);
    var function = this.MemberFunction(parts, name);
    var kind = use switch {
      MemberUse.Get => PropertyKind.Get,
      MemberUse.Set => PropertyKind.Set,
      _ => PropertyKind.Init,
    };
    var start = modifier?.Start.Offset ?? star?.Start.Offset ?? KeyStart(key, name);
    // Only a member written bare as a method carries the method flag; an accessor is told by its kind.
    return this.At(new Property(name, function, kind, computed, use == MemberUse.Method, false, new Range(start, body.Range.End)));
  }

  private Node ObjectPropNode(object key, Node value) {
    var (name, computed) = this.Key(key);
    return this.At(new Property(name, value, PropertyKind.Init, computed, false, false, new Range(KeyStart(key, name), this.Here())));
  }

  // The initializer's sign stands behind the name; only an assignment that makes a pattern of the
  // object lets it stand (CheckShorthands).
  private Node ObjectShortNode(Node name, JsParserToken? sign, Node? initializer)
    => initializer is null
      ? this.At(new Property(name, name, PropertyKind.Init, false, false, true, name.Range))
      : this.At(new Property(name, this.At(new AssignmentPattern(name, (Expression)initializer, Span(name, this.Here())) { InitializerAt = sign!.Value.Start.Offset }),
          PropertyKind.Init, false, false, true, Span(name, this.Here())));

  // The scanner keeps the hash out of the token's text: the identifier is the name, the hash its
  // spelling, and the range holds both.
  private Node PrivateIdent(JsParserToken token)
    => this.At(new PrivateIdentifier(token.Text, new Range(token.Start.Offset, token.End.Offset)));

  private object ComputedName(JsParserToken open, Node expression) => new ComputedNameData(expression, open.Start.Offset);

  private (Node Key, bool Computed) Key(object key)
    => key is ComputedNameData computed ? (computed.Expression, true) : ((Node)key, false);

  // ---------------------------------------------------------------------------------------------
  // Modules

  private Statement ImportNode(JsParserToken keyword, object clause, Node source)
    => this.At(new ImportDeclaration((IEnumerable<Node>)clause, (StringLiteral)source, new Range(keyword.Start.Offset, this.Here())));

  private Statement ImportBareNode(JsParserToken keyword, Node source)
    => this.At(new ImportDeclaration([], (StringLiteral)source, new Range(keyword.Start.Offset, this.Here())));

  private List<Node> ImportClauseNode(object? defaultImport, object? named) {
    var specifiers = new List<Node>();
    if (defaultImport is not null)
      specifiers.Add((Node)defaultImport);

    switch (named) {
      case List<Node> list:
        specifiers.AddRange(list);
        break;
      case not null:
        specifiers.Add((Node)named);
        break;
    }

    return specifiers;
  }

  private Node ImportDefault(Node name) => this.At(new ImportDefaultSpecifier(name, name.Range));

  // The namespace specifier is the whole `* as name` span, not only the name.
  private Node ImportStar(JsParserToken star, Node name)
    => this.At(new ImportNamespaceSpecifier(name, new Range(star.Start.Offset, name.Range.End)));

  private Node ImportSpecNode(Node imported, Node local)
    => this.At(new ImportSpecifier(imported, local, Span(imported, local)));

  private Statement ExportDeclarations(JsParserToken keyword, Node declaration)
    => this.At(new ExportNamedDeclaration((Statement)declaration, [], null, Span(keyword, declaration)));

  private Statement ExportNames(JsParserToken keyword, List<Node> specifiers, Node? from)
    => this.At(new ExportNamedDeclaration(null, specifiers, (StringLiteral?)from, new Range(keyword.Start.Offset, this.Here())));

  private Statement ExportAll(JsParserToken keyword, Node? exported, Node source)
    => this.At(new ExportAllDeclaration(exported, (StringLiteral)source, new Range(keyword.Start.Offset, this.Here())));

  private Node ExportSpecNode(Node local, Node exported)
    => this.At(new ExportSpecifier(local, exported, Span(local, exported)));

  private Statement ExportDefault(JsParserToken keyword, JsParserToken word, Node expression)
    => this.At(new ExportDefaultDeclaration(expression, new Range(keyword.Start.Offset, this.Here())) { DefaultAt = word.Start.Offset });

  // The exported declaration keeps its own span - from its own keyword, not the `export` in front.
  private Statement ExportDefaultFunction(JsParserToken outer, JsParserToken word, JsParserToken keyword, JsParserToken? star, Node? name, object parameters, Node body, bool isAsync)
    => this.At(new ExportDefaultDeclaration(
        this.At(new FunctionDeclaration((Identifier?)name, ((ParamsData)parameters).Items, body, isAsync, star.HasValue, Span(keyword, body))),
        new Range(outer.Start.Offset, body.Range.End)) { DefaultAt = word.Start.Offset });

  private Statement ExportDefaultClass(JsParserToken outer, JsParserToken word, JsParserToken keyword, Node? name, Node? heritage, Node body)
    => this.At(new ExportDefaultDeclaration(
        this.At(new ClassDeclaration((Identifier)name!, (Expression?)heritage, (ClassBody)body, Span(keyword, body))),
        new Range(outer.Start.Offset, body.Range.End)) { DefaultAt = word.Start.Offset });

  private Node ImportCallNode(JsParserToken keyword, object options) {
    var data = (OptionsData)options;
    return this.At(new ImportExpression((Node)data.Source, (Node?)data.Options, Span(keyword, this.Here())));
  }

  private Node ImportMeta(JsParserToken keyword) => this.MetaAt(keyword, "meta");

  private Node NewMeta(JsParserToken keyword) => this.MetaAt(keyword, "target");

  private Node MetaAt(JsParserToken keyword, string name) {
    var metaToken = this.TokenAt(this.Mark - 1);
    var meta = this.At(new Identifier(keyword.Text, new Range(keyword.Start.Offset, keyword.End.Offset)));
    var property = this.At(new Identifier(name, new Range(metaToken.Start.Offset, metaToken.End.Offset)));
    return this.At(new MetaProperty(meta, property, new Range(keyword.Start.Offset, metaToken.End.Offset)));
  }

  // ---------------------------------------------------------------------------------------------
  // Bindings

  private Identifier Ident(JsParserToken token)
    => this.At(new Identifier(token.Text, new Range(token.Start.Offset, token.End.Offset)));

  private Node BindDone(Node atom, Node? default_)
    => default_ is null ? atom : this.At(new AssignmentPattern(atom, (Expression)default_, Span(atom, this.Here())));

  private Node ArrayAtom(JsParserToken open, List<Node> elements)
    => this.At(new ArrayPattern(Elements(elements), Span(open, this.Here())));

  private Node ObjectAtom(JsParserToken open, List<Node> properties)
    => this.At(new ObjectPattern(properties, Span(open, this.Here())));

  private Node RestNode(JsParserToken dots, Node target, string refusal) {
    if (this.Peek().Kind == JsTokenKind.Comma && (this._flags & ArrowParams) == 0)
      throw this.Refusal(target.Range.Start, refusal);

    return this.At(new RestElement(target, Span(dots, target)));
  }

  private Node BindingPropNode(object key, Node target) {
    var (name, computed) = this.Key(key);
    var range = new Range(KeyStart(key, name), target.Range.End);
    // The oracle opens a declared place with its default at the key; the same place of an arrow's
    // parameter, which it reads as an expression first, opens at itself.
    if (target is AssignmentPattern pattern && (this._flags & ArrowParams) == 0)
      target = this.At(new AssignmentPattern(pattern.Left, pattern.Right, range));

    return this.At(new Property(name, target, PropertyKind.Init, computed, false, false, range));
  }

  private Node BindingShortNode(Node name, Node? default_)
    => default_ is null
      ? this.At(new Property(name, name, PropertyKind.Init, false, false, true, name.Range))
      : this.At(new Property(name, this.At(new AssignmentPattern(name, (Expression)default_, Span(name, this.Here()))),
          PropertyKind.Init, false, false, true, Span(name, this.Here())));

  // ---------------------------------------------------------------------------------------------
  // Expressions

  private Node ThisNode(JsParserToken token) => this.At(new ThisExpression(new Range(token.Start.Offset, token.End.Offset)));

  private Node SuperNode(JsParserToken token) => this.At(new Super(new Range(token.Start.Offset, token.End.Offset)));

  private Node NullNode(JsParserToken token) => this.At(new NullLiteral(new Range(token.Start.Offset, token.End.Offset)));

  private Node BooleanNode(JsParserToken token)
    => this.At(new BooleanLiteral(token.Text == "true", new Range(token.Start.Offset, token.End.Offset)));

  private Node Literal(JsParserToken token) {
    var range = new Range(token.Start.Offset, token.End.Offset);
    switch (token.Kind) {
      case JsTokenKind.Numeric:
        return this.At(new NumericLiteral(ParseNumeric(token.Text), range));
      case JsTokenKind.BigInt:
        return this.At(new BigIntLiteral(token.Text.Substring(0, token.Text.Length - 1).Replace("_", string.Empty, StringComparison.Ordinal), range));
      case JsTokenKind.String:
        return this.At(new StringLiteral(token.Text, range));
      default: {
        var regex = this.At(new RegExpLiteral(range));
        var (pattern, flags) = RegExpParts(token.Text);
        regex.Pattern = pattern;
        regex.Flags = flags;
        regex.RegExp = new RegExpLiteral.RegExpValue(token.Text);
        return regex;
      }
    }
  }

  private Node SequenceNode(JsParserToken start, Node first, List<Node> rest) {
    if (rest.Count == 0)
      return first;

    var expressions = Prepend(first, rest);
    return this.At(new SequenceExpression(expressions, Span(start, this.Here())));
  }

  private Node AssignmentNode(JsParserToken start, Node target, object tailData) {
    var tail = (AssignTailData)tailData;
    var @operator = AssignmentOperatorOf(((JsParserToken)tail.Op).Text);
    if (@operator == Operator.Assignment)
      target = this.Target(target, "Invalid left-hand side in assignment");
    else if (!IsPlace(target))
      throw this.Refusal(target.Range.Start, "Invalid left-hand side in assignment");

    return this.At(new AssignmentExpression(@operator, target, (Expression)tail.Right,
        new Range(start.Start.Offset, tail.End)));
  }

  /// <summary>Whether a value can be put there: a name or a member, not one behind an optional chain.</summary>
  private static bool IsPlace(Node node) => node is Identifier or MemberExpression;

  /// <summary>
  /// The place an expression names when it stands left of <c>=</c> or in the head of a for-in or
  /// for-of: a name, a member, or the pattern an array or an object written there means.
  /// </summary>
  private Node Target(Node node, string refusal) {
    if (IsPlace(node))
      return node;

    if (node is not (ArrayExpression or ObjectExpression))
      throw this.Refusal(node.Range.Start, refusal);

    if (node.Parenthesized)
      throw this.Refusal(node.ParenthesizedAt, refusal);

    return this.Pattern(node);
  }

  private const string InvalidTarget = "Invalid destructuring assignment target";

  /// <summary>The pattern of a part of a destructuring assignment.</summary>
  private Node Pattern(Node node) {
    if (IsPlace(node))
      return node;

    if (node.Parenthesized)
      throw this.Refusal(node.ParenthesizedAt, InvalidTarget);

    return node switch {
      ArrayExpression array => this.At(new ArrayPattern(array.Elements.Select(this.ElementPattern), array.Range)),
      ObjectExpression shape => this.At(new ObjectPattern(shape.Properties.Select(this.MemberPattern), shape.Range)),
      _ => throw this.Refusal(node.Range.Start, InvalidTarget),
    };
  }

  private Node PatternWithDefault(Node node)
    => node is AssignmentExpression { Operator: Operator.Assignment, Parenthesized: false } assignment
      ? this.At(new AssignmentPattern(assignment.Left, assignment.Right, assignment.Range))
      : this.Pattern(node);

  private Node? ElementPattern(Node? element) {
    if (element is not SpreadElement spread)
      return element is null ? null : this.PatternWithDefault(element);

    if (spread.Argument is AssignmentExpression { Parenthesized: false })
      throw this.Refusal(spread.Range.Start, InvalidTarget);

    var argument = this.Pattern(spread.Argument);
    this.RefuseCommaBehind(spread);
    return this.At(new RestElement(argument, spread.Range));
  }

  private Node MemberPattern(Node member) {
    if (member is SpreadElement spread) {
      if (spread.Argument.Parenthesized)
        this.Pattern(spread.Argument);

      if (!IsPlace(spread.Argument))
        throw this.Refusal(spread.Argument.Range.Start, "`...` must be followed by an assignable reference in assignment contexts");

      this.RefuseCommaBehind(spread);
      return this.At(new RestElement(spread.Argument, spread.Range));
    }

    var property = (Property)member;
    if (property.Shorthand)
      return property;

    if (property.Method || property.Kind != PropertyKind.Init)
      throw this.Refusal(property.Range.Start, InvalidTarget);

    return this.At(new Property(property.Key, this.PatternWithDefault(property.Value), PropertyKind.Init, property.Computed, false, false, property.Range));
  }

  private void RefuseCommaBehind(SpreadElement spread) {
    if (spread.CommaBehind)
      throw this.Refusal(spread.Argument.Range.Start, "Rest element must be last element");
  }

  /// <summary>Refuses the exponentiation written straight after a unary operator, at the operator itself.</summary>
  private Node ExponentNode(JsParserToken start, Node first, object? tailData) {
    var op = (tailData as BinaryTailData)?.Op;
    if (op.HasValue && first is UnaryExpression { Parenthesized: false })
      throw new SyntaxErrorException(new SyntaxError(op.Value.Start,
        "Unary operator used immediately before exponentiation expression. Parenthesis must be used to disambiguate operator precedence"));

    return this.BinaryChain(start, first, tailData);
  }

  /// <summary>Refuses the line break after <c>throw</c> from the end of the keyword, as the oracle numbers it.</summary>
  private Node IllegalNewline(JsParserToken keyword)
    => throw new SyntaxErrorException(new SyntaxError(keyword.End, "Illegal newline after throw"));

  /// <summary>Refuses the token standing before the parser when a production has committed to more.</summary>
  private Statement RaiseUnexpectedPeek()
    => throw this.UnexpectedAt(this.Peek().Start);

  /// <summary>Refuses a try with neither handler, at the token that stands for them.</summary>
  private Statement RaiseMissingHandler() => throw this.Refusal(this.Peek().Start.Offset, "Missing catch or finally after try");

  /// <summary>Refuses what stands between an interpolation's expression and its brace, at the <c>${</c>.</summary>
  private object RaiseMissingBrace(JsParserToken chunk) => throw this.Refusal(chunk.End.Offset - 2, "Missing } in template expression");

  private Node YieldNode(JsParserToken keyword, Node? argument, bool delegates)
    => this.At(new YieldExpression((Expression?)argument, delegates, new Range(keyword.Start.Offset, argument?.Range.End ?? keyword.End.Offset)));

  private Node ConditionalNode(JsParserToken start, Node test, ConditionalTailData? tail)
    => tail is null ? test
      : this.At(new ConditionalExpression((Expression)test, (Expression)tail.Consequent, (Expression)tail.Alternate,
          new Range(start.Start.Offset, tail.End)));

  /// <summary>
  /// The chain of one precedence level, opened at <paramref name="start"/>: the oracle gives every
  /// combined node the bounds of its first token, parentheses among them, while the operands keep
  /// their own.
  /// </summary>
  private Node BinaryChain(JsParserToken start, Node first, object? tailData) {
    var current = first;
    switch (tailData) {
      case IEnumerable<BinaryTailData> tails:
        foreach (var tail in tails)
          current = this.Binary(start, current, tail);

        break;
      case BinaryTailData single:
        current = this.Binary(start, current, single);
        break;
    }

    return current;
  }

  private Node Binary(JsParserToken start, Node left, BinaryTailData tail) {
    var @operator = BinaryOperatorOf(tail.Op.Text);
    var range = new Range(start.Start.Offset, tail.End);
    if (@operator is Operator.LogicalAnd or Operator.LogicalOr or Operator.NullishCoalescing) {
      var logical = this.At(new LogicalExpression(@operator, (Expression)left, (Expression)tail.Right, range));
      if (@operator == Operator.NullishCoalescing)
        logical.CoalescePosition = tail.Op.Start.Offset;

      return logical;
    }

    return this.At(new BinaryExpression(@operator, (Expression)left, (Expression)tail.Right, range));
  }

  /// <summary>
  /// The chain of <c>||</c> or <c>&&</c>: ES refuses a coalesce written straight into one, the oracle
  /// at the operator that does the mixing, while parentheses make the same shape legal again.
  /// </summary>
  private Node LogicalChain(JsParserToken start, Node first, object tailData) {
    var tails = (List<BinaryTailData>)tailData;

    if (tails.Count != 0 && first is LogicalExpression { Operator: Operator.NullishCoalescing } && !first.Parenthesized)
      throw this.UnexpectedAt(tails[0].Op.Start);

    foreach (var tail in tails)
      if (tail.Right is LogicalExpression { Operator: Operator.NullishCoalescing } coalesce && !coalesce.Parenthesized)
        throw this.UnexpectedAt(this._source.Start(coalesce.CoalescePosition));

    return this.BinaryChain(start, first, tailData);
  }

  /// <summary>Marks the operand a pair of parentheses stood around.</summary>
  private Node ParenthesizedNode(JsParserToken open, Node operand) {
    operand.Parenthesized = true;
    operand.ParenthesizedAt = open.Start.Offset;
    return operand;
  }

  /// <summary>The refusal of the source position itself, the wording filled in as the oracle words it.</summary>
  private Exception UnexpectedAt(SourcePosition position)
    => new SyntaxErrorException(new SyntaxError(position, "Unexpected token"));


  // The prefix operators reach to the last token their operand read, the parentheses of a wrapped
  // operand included: the oracle's range runs to Here(), not to the inner node's end.
  private Node UnaryNode(JsParserToken token, Node argument)
    => this.At(new UnaryExpression(UnaryOperatorOf(token.Text), (Expression)argument, true, new Range(token.Start.Offset, this.Here())));

  private Node AwaitNode(JsParserToken keyword, Node argument)
    => this.At(new AwaitExpression((Expression)argument, new Range(keyword.Start.Offset, this.Here())));

  private Node UpdateNode(JsParserToken? start, JsParserToken? token, Node argument, bool prefix) {
    if (!IsPlace(argument))
      throw this.Refusal(argument.Range.Start, $"Invalid left-hand side expression in {(prefix ? "prefix" : "postfix")} operation");

    var @operator = token!.Value.Text == "++" ? Operator.Increment : Operator.Decrement;
    var range = prefix
      ? new Range(token.Value.Start.Offset, this.Here())
      : new Range(start!.Value.Start.Offset, token.Value.End.Offset);
    return this.At(new UpdateExpression(@operator, (Expression)argument, prefix, range));
  }

  private Node EndPrimary(JsParserToken at, Node base2, List<object> tails) {
    var current = base2;
    var chained = false;
    foreach (var tail in tails) {
      switch (tail) {
        case MemberTailMarker member:
          chained |= member.Optional;
          current = this.At(new MemberExpression((Expression)current, (Expression)member.Property, false, member.Optional, new Range(at.Start.Offset, member.Property.Range.End)));
          break;
        case IndexTailMarker index:
          chained |= index.Optional;
          current = this.At(new MemberExpression((Expression)current, (Expression)index.Expression, true, index.Optional, new Range(at.Start.Offset, index.End)));
          break;
        case CallTailMarker call: {
          chained |= call.Optional;
          current = this.At(new CallExpression((Expression)current, call.Arguments, call.Optional, new Range(at.Start.Offset, call.End)));
          break;
        }

        case TaggedTailMarker tagged:
          current = this.At(new TaggedTemplateExpression((Expression)current, (TemplateLiteral)tagged.Quasi, new Range(at.Start.Offset, tagged.Quasi.Range.End)));
          break;
      }
    }

    return chained ? this.At(new ChainExpression((Expression)current, current.Range)) : current;
  }

  private Node EndNewCallee(JsParserToken at, Node callee, List<object> tails) {
    var current = callee;
    foreach (var tail in tails) {
      switch (tail) {
        case MemberTailMarker member:
          current = this.At(new MemberExpression((Expression)current, (Expression)member.Property, false, false, new Range(at.Start.Offset, member.Property.Range.End)));
          break;
        case IndexTailMarker index:
          current = this.At(new MemberExpression((Expression)current, (Expression)index.Expression, true, false, new Range(at.Start.Offset, index.End)));
          break;
      }
    }

    return current;
  }

  private static List<Node> Filled(IEnumerable<Node> items) {
    var kept = new List<Node>();
    foreach (var item in items) {
      if (item is not ElisionNode)
        kept.Add(item);
    }

    return kept;
  }

  /// <summary>The items of a list with what its last comma may lead to: a rest, or nothing.</summary>
  private static List<Node> Items(List<Node>? items, Node? last = null) {
    var all = items ?? [];
    if (last is not null and not ElisionNode)
      all.Add(last);

    return all;
  }

  /// <summary>The elements of an array from its elements and commas: a comma behind an element separates, any other is a hole.</summary>
  private static List<Node?> Elements(List<Node> captured) {
    var elements = new List<Node?>();
    var separates = false;
    foreach (var item in captured) {
      var comma = item is ElisionNode;
      if (!comma)
        elements.Add(item);
      else if (!separates)
        elements.Add(null);

      separates = !comma;
    }

    return elements;
  }

  private object MemberTail(Node name, bool optional) => new MemberTailMarker(name, optional);

  private object IndexTail(Node expression, bool optional) => new IndexTailMarker(expression, optional, this.Here());

  private object CallTail(List<Node> arguments, bool optional) => new CallTailMarker(arguments, optional, this.Here());

  private object TaggedTail(Node quasi) => new TaggedTailMarker(quasi);

  private Node NewNode(JsParserToken keyword, Node callee, List<Node>? arguments)
    => this.At(new NewExpression((Expression)callee, arguments ?? [], new Range(keyword.Start.Offset, this.Here())));


  private Node SpreadNode(JsParserToken dots, Node argument) {
    return this.At(new SpreadElement((Expression)argument, Span(dots, this.Here())) { CommaBehind = this.Peek().Kind == JsTokenKind.Comma });
  }

  private Node ArrayNode(JsParserToken open, List<Node> elements) => this.At(new ArrayExpression(Elements(elements), Span(open, this.Here())));

  private Node ObjectNode(JsParserToken open, List<Node> properties) => this.At(new ObjectExpression(properties, Span(open, this.Here())));

  // An arrow reaches to the last token its body read, the parentheses of a wrapped object body among
  // them: the oracle's range runs to Here(), not to the body node's end.
  private Node AsyncParenArrow(JsParserToken asyncToken, List<Node> parameters, Node body) {
    return this.At(new ArrowFunctionExpression(parameters, body, body is not BlockStatement, true, new Range(asyncToken.Start.Offset, this.Here())));
  }

  private Node ArrowNode(JsParserToken? asyncToken, List<Node> parameters, Node body, bool isAsync) {
    var start = asyncToken?.Start.Offset ?? parameters[0].Range.Start;
    return this.At(new ArrowFunctionExpression(parameters, body, body is not BlockStatement, isAsync, new Range(start, this.Here())));
  }

  private Node ArrowParamsDone(JsParserToken open, List<Node> parameters, Node body) {
    return this.At(new ArrowFunctionExpression(parameters, body, body is not BlockStatement, false, new Range(open.Start.Offset, this.Here())));
  }

  private Node ArrowBodyBlock(Node body) => body;

  private Node ArrowBodyExpr(Node expression) => expression;

  // Only a tag may see an escape that says nothing; the template itself is refused at its backslash.
  private Node PlainTemplate(Node template) {
    foreach (TemplateElement quasi in ((TemplateLiteral)template).Quasis)
      if (quasi.Value.Cooked is null) {
        CookTemplate(this._source.Text[quasi.Range.Start..quasi.Range.End], out var at, out var refusal);
        throw this.Refusal(quasi.Range.Start + at, refusal);
      }

    return template;
  }

  private Node TemplateDone(object head, List<object> pieces) {
    var chunks = new List<JsParserToken> { (JsParserToken)head };
    var expressions = new List<Expression>();
    foreach (TemplatePieceData piece in pieces) {
      expressions.Add((Expression)piece.Expression);
      chunks.Add((JsParserToken)piece.Chunk);
    }

    var quasis = new List<TemplateElement>();
    for (var index = 0; index < chunks.Count; ++index) {
      var chunk = chunks[index];
      // The element spans the raw text between the delimiters. Only the head chunk carries the
      // opening backtick in its token; a chunk behind an interpolation starts at its own first
      // character, and both end inside their delimiter - the `${` or the closing backtick.
      var inner = new Range(
        index == 0 ? chunk.Start.Offset + 1 : chunk.Start.Offset,
        chunk.Kind == JsTokenKind.TemplateMid ? chunk.End.Offset - 2 : chunk.End.Offset - 1);
      // A template reads every line end of the source as a line feed, raw and cooked alike.
      var raw = chunk.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
      quasis.Add(this.At(new TemplateElement(new TemplateValue(CookTemplate(raw, out _, out _), raw),
        chunk.Kind == JsTokenKind.TemplateEnd, inner)));
    }

    var last = chunks[chunks.Count - 1];
    return this.At(new TemplateLiteral(quasis, expressions, new Range(chunks[0].Start.Offset, last.End.Offset)));
  }

  // ---------------------------------------------------------------------------------------------
  // Literals

  private static Operator BinaryOperatorOf(string text) => text switch {
    "||" => Operator.LogicalOr,
    "&&" => Operator.LogicalAnd,
    "??" => Operator.NullishCoalescing,
    "|" => Operator.BitwiseOr,
    "^" => Operator.BitwiseXor,
    "&" => Operator.BitwiseAnd,
    "==" => Operator.Equality,
    "!=" => Operator.Inequality,
    "===" => Operator.StrictEquality,
    "!==" => Operator.StrictInequality,
    "<" => Operator.LessThan,
    "<=" => Operator.LessThanOrEqual,
    ">" => Operator.GreaterThan,
    ">=" => Operator.GreaterThanOrEqual,
    "in" => Operator.In,
    "instanceof" => Operator.InstanceOf,
    "<<" => Operator.LeftShift,
    ">>" => Operator.RightShift,
    ">>>" => Operator.UnsignedRightShift,
    "+" => Operator.Addition,
    "-" => Operator.Subtraction,
    "*" => Operator.Multiplication,
    "/" => Operator.Division,
    "%" => Operator.Remainder,
    "**" => Operator.Exponentiation,
    _ => throw new NotSupportedException(text),
  };

  private static Operator UnaryOperatorOf(string text) => text switch {
    "!" => Operator.LogicalNot,
    "~" => Operator.BitwiseNot,
    "+" => Operator.UnaryPlus,
    "-" => Operator.UnaryNegation,
    "typeof" => Operator.TypeOf,
    "void" => Operator.Void,
    "delete" => Operator.Delete,
    _ => throw new NotSupportedException(text),
  };

  private static Operator AssignmentOperatorOf(string text) => text switch {
    "=" => Operator.Assignment,
    "??=" => Operator.NullishCoalescingAssignment,
    "||=" => Operator.LogicalOrAssignment,
    "&&=" => Operator.LogicalAndAssignment,
    "|=" => Operator.BitwiseOrAssignment,
    "^=" => Operator.BitwiseXorAssignment,
    "&=" => Operator.BitwiseAndAssignment,
    "<<=" => Operator.LeftShiftAssignment,
    ">>=" => Operator.RightShiftAssignment,
    ">>>=" => Operator.UnsignedRightShiftAssignment,
    "+=" => Operator.AdditionAssignment,
    "-=" => Operator.SubtractionAssignment,
    "*=" => Operator.MultiplicationAssignment,
    "/=" => Operator.DivisionAssignment,
    "%=" => Operator.RemainderAssignment,
    "**=" => Operator.ExponentiationAssignment,
    _ => throw new NotSupportedException(text),
  };

  private static double ParseNumeric(string text) {
    var digits = text.Replace("_", string.Empty, StringComparison.Ordinal);
    if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
      return FromRadix(digits.AsSpan(2), 16);

    if (digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
      return FromRadix(digits.AsSpan(2), 2);

    if (digits.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
      return FromRadix(digits.AsSpan(2), 8);

    if (digits.Length > 1 && digits[0] == '0' && digits.All(IsOctalDigit))
      return FromRadix(digits.AsSpan(1), 8);

    return double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
  }

  private static bool IsOctalDigit(char ch) => ch is >= '0' and <= '7';

  /// <summary>The double nearest to the digits' value: read whole, then rounded once.</summary>
  private static double FromRadix(ReadOnlySpan<char> digits, int radix) {
    var value = BigInteger.Zero;
    foreach (var digit in digits)
      value = value * radix + HexDigit(digit);

    return double.Parse(value.ToString(CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture);
  }

  private static (string Pattern, string Flags) RegExpParts(string text) {
    var last = -1;
    var inClass = false;
    for (var i = 1; i < text.Length; ++i) {
      var ch = text[i];
      if (ch == '\\')
        ++i;
      else if (ch == '[')
        inClass = true;
      else if (ch == ']')
        inClass = false;
      else if (ch == '/' && !inClass)
        last = i;
    }

    return last < 0 ? (string.Empty, string.Empty) : (text.Substring(1, last - 1), text.Substring(last + 1));
  }


  /// <summary>
  /// The cooked text of a template chunk; <see langword="null"/> where an escape is invalid, with the
  /// place of its backslash and the oracle's words for it.
  /// </summary>
  private static string? CookTemplate(string raw, out int refusedAt, out string refusal) {
    var value = new StringBuilder(raw.Length);
    refusedAt = -1;
    refusal = string.Empty;
    for (var i = 0; i < raw.Length; ++i) {
      if (raw[i] != '\\') {
        value.Append(raw[i]);
        continue;
      }

      // The scanner takes a backslash together with the character behind it, so one always follows.
      var backslash = i++;
      switch (raw[i]) {
        case 'n': value.Append('\n'); break;
        case 'r': value.Append('\r'); break;
        case 't': value.Append('\t'); break;
        case 'b': value.Append('\b'); break;
        case 'f': value.Append('\f'); break;
        case 'v': value.Append('\v'); break;
        case '\n': break;
        case '\r': i += i + 1 < raw.Length && raw[i + 1] == '\n' ? 1 : 0; break;
        case 'x': refusal = AppendHexEscape(raw, ref i, value); break;
        case 'u': refusal = AppendUnicodeEscape(raw, ref i, value); break;
        case '0' when i + 1 >= raw.Length || !char.IsAsciiDigit(raw[i + 1]): value.Append('\0'); break;
        case >= '0' and <= '7': refusal = "Octal escape sequences are not allowed in template strings"; break;
        case '8' or '9': refusal = "\\8 and \\9 are not allowed in template strings"; break;
        default: value.Append(raw[i]); break;
      }

      if (refusal.Length == 0)
        continue;

      refusedAt = backslash;
      return null;
    }

    return value.ToString();
  }

  private static string AppendHexEscape(string text, ref int i, StringBuilder value) {
    if (Hex(text, ref i, 2) is not { } unit)
      return "Invalid hexadecimal escape sequence";

    value.Append((char)unit);
    return string.Empty;
  }

  private static string AppendUnicodeEscape(string text, ref int i, StringBuilder value) {
    const string invalid = "Invalid Unicode escape sequence";
    if (i + 1 >= text.Length || text[i + 1] != '{') {
      if (Hex(text, ref i, 4) is not { } unit)
        return invalid;

      value.Append((char)unit);
      return string.Empty;
    }

    ++i;
    var digits = text.AsSpan(i + 1).IndexOf('}');
    if (digits <= 0 || Hex(text, ref i, digits) is not { } code)
      return invalid;

    if (code > 0x10FFFF)
      return "Undefined Unicode code-point";

    ++i;
    value.Append(code <= 0xFFFF ? ((char)code).ToString() : char.ConvertFromUtf32(code));
    return string.Empty;
  }

  /// <summary>The value of the hex digits behind <paramref name="i"/>, kept just above the last code point once past it.</summary>
  private static int? Hex(string text, ref int i, int count) {
    var code = 0;
    for (var n = 0; n < count; ++n) {
      var digit = i + 1 + n < text.Length ? HexDigit(text[i + 1 + n]) : -1;
      if (digit < 0)
        return null;

      code = Math.Min((code * 16) + digit, 0x110000);
    }

    i += count;
    return code;
  }

  private static int HexDigit(char ch)
    => ch switch {
      >= '0' and <= '9' => ch - '0',
      >= 'a' and <= 'f' => ch - 'a' + 10,
      >= 'A' and <= 'F' => ch - 'A' + 10,
      _ => -1,
    };

  /// <summary>The items with the first one before them.</summary>
  internal static List<T> Prepend<T>(T first, List<T> rest) {
    var items = new List<T>(rest.Count + 1) { first };
    items.AddRange(rest);
    return items;
  }

}
