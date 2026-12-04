using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;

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
  Constructor,
}

internal sealed record BinaryTailData(JsParserToken Op, Node Right);

internal sealed record ConditionalTailData(Node Consequent, Node Alternate);

internal sealed record ForTailData(ForTailKind Kind, JsParserToken? Keyword, Node? First, Node? Second, Node Body);

internal sealed record AssignTailData(object Op, Node Right);

internal sealed record TemplatePieceData(object Expression, object Chunk);

internal sealed record OptionsData(object Source, object? Options);

/// <summary>A computed member name: the expression between the brackets.</summary>
internal sealed record ComputedNameData(Node Expression);

/// <summary>A parameter list with the parenthesis it opened at.</summary>
internal sealed record ParamsData(JsParserToken Open, List<Node> Raw) {

  /// <summary>The parameters, without the holes of trailing commas.</summary>
  public List<Node> Items => Raw.Where(i => i is not ElisionNode).ToList();

}

/// <summary>One class member or object property, read before the static word is folded in.</summary>
internal sealed record MemberParts(object Key, MemberUse Use, ParamsData Params, Node? Value, JsParserToken? Generator, JsParserToken? Modifier);

internal sealed record MemberTailMarker(Node Property, bool Optional);

internal sealed record IndexTailMarker(Node Expression, bool Optional, int End);

internal sealed record CallTailMarker(List<Node> Arguments, bool Optional, int End);

internal sealed record TaggedTailMarker(Node Quasi);

/// <summary>The hole of an elision: a list element the parser drops before the tree is built.</summary>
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

  /// <summary>The contexts the open hooks hold: bit 0 <c>no_in</c>, bit 1 yieldable, bit 2 awaitable.</summary>
  private int _flags;

  private readonly Stack<int> _hookStates = new();

  /// <summary>The list element an elision captures.</summary>
  internal static readonly ElisionNode Hole = ElisionNode.Instance;

  private const int NoIn = 1;
  private const int Yieldable = 2;
  private const int Awaitable = 4;

  internal JsParser(JsSource source)
    : base(new JsLexer(source)) => this._source = source;

  /// <summary>The stack of the thread <see cref="ParseFileOnItsOwnStack"/> parses on, as deep as Go's.</summary>
  public const int ParseStackSize = 64 * 1024 * 1024;

  /// <summary>Parses a source on a thread of its own with a stack of <see cref="ParseStackSize"/>.</summary>
  /// <param name="source">The source.</param>
  /// <returns>The program.</returns>
  public static Program ParseFileOnItsOwnStack(JsSource source) {
    Program? program = null;
    ExceptionDispatchInfo? failure = null;
    var thread = new Thread(() => {
      try {
        program = ParseFile(source);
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
  /// <returns>The program.</returns>
  public static Program ParseFile(JsSource source) => new JsParser(source).ParseProgram();

  // ---------------------------------------------------------------------------------------------
  // Guards - the questions the grammar asks the moment it stands before a token

  private bool after_nl() => this.Peek().NewlineBefore;

  private bool no_nl() => !this.Peek().NewlineBefore;

  private bool in_allowed() => (this._flags & NoIn) == 0;

  private bool in_yieldable() => (this._flags & Yieldable) != 0;

  private bool in_awaitable() => (this._flags & Awaitable) != 0;

  private bool let_declared() {
    var token = this.Peek();
    return !token.NewlineBefore
      && token.Kind is JsTokenKind.Name or JsTokenKind.OpenBracket or JsTokenKind.OpenBrace
      && token.Text is not ("in" or "of");
  }

  private bool method_after_kw()
    => this.Peek().Kind is JsTokenKind.Name or JsTokenKind.String or JsTokenKind.Numeric or JsTokenKind.BigInt or JsTokenKind.OpenBracket;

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

  private void EnterYieldable() => this.Enter(Yieldable);

  private void LeaveYieldable() => this.Leave();

  private void EnterAwaitable() => this.Enter(Awaitable);

  private void LeaveAwaitable() => this.Leave();

  private void EnterPlain() {
    this._hookStates.Push(this._flags);
    this._flags &= NoIn;
    this.RecomputeState();
  }

  private void LeavePlain() => this.Leave();

  private void EnterUnawaited() {
    this._hookStates.Push(this._flags);
    this._flags &= ~Awaitable;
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

    var module = false;
    foreach (var statement in body)
      module |= statement is ImportOrExportDeclaration;

    program.SourceType = module ? SourceType.Module : SourceType.Script;
    program.Strict = module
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
    => this.At(new DoWhileStatement((Statement)body, (Expression)test, Span(keyword, test)));

  private Statement ForNode(JsParserToken keyword, JsParserToken? awaitToken, object? preamble, object tailData) {
    var init = preamble is Node node ? node : null;
    var tail = (ForTailData)tailData;
    var body = (Statement)tail.Body;
    return tail.Kind switch {
      ForTailKind.In => this.At(new ForInStatement(init!, (Expression)tail.First!, body, Span(keyword, body))),
      ForTailKind.Of => this.At(new ForOfStatement(init!, (Expression)tail.First!, body, Span(keyword, body), awaitToken.HasValue)),
      _ => this.At(new ForStatement(init, (Expression?)tail.First, (Expression?)tail.Second, body, Span(keyword, body))),
    };
  }

  private Statement BreakOrContinue(JsParserToken keyword, Node? label, bool isContinue) {
    var range = new Range(keyword.Start.Offset, label?.Range.End ?? keyword.End.Offset);
    return isContinue
      ? this.At(new ContinueStatement((Identifier?)label, range))
      : this.At(new BreakStatement((Identifier?)label, range));
  }

  private Statement ReturnNode(JsParserToken keyword, Node? argument)
    => this.At(new ReturnStatement((Expression?)argument, new Range(keyword.Start.Offset, argument?.Range.End ?? keyword.End.Offset)));

  private Statement ThrowNode(JsParserToken keyword, Node argument)
    => this.At(new ThrowStatement((Expression)argument, Span(keyword, argument)));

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

  private Statement DebuggerNode(JsParserToken keyword) => this.At(new DebuggerStatement(new Range(keyword.Start.Offset, keyword.End.Offset)));

  private Statement VarNode(object keyword, List<Node> declarations) {
    var token = (JsParserToken)keyword;
    var kind = token.Text switch {
      "var" => VariableDeclarationKind.Var,
      "let" => VariableDeclarationKind.Let,
      _ => VariableDeclarationKind.Const,
    };
    return this.At(new VariableDeclaration(kind, declarations, Span(token, declarations[declarations.Count - 1])));
  }

  private Node DeclaratorNode(Node binding, Node? init)
    => this.At(new VariableDeclarator(binding, (Expression?)init, Span(binding, init?.Range.End ?? binding.Range.End)));

  private Statement LabeledNode(Node label, Node body)
    => this.At(new LabeledStatement((Identifier)label, (Statement)body, Span(label, body)));

  private Statement ExpressionStatementNode(Node expression)
    => this.At(new ExpressionStatement((Expression)expression, expression.Range));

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

  private Node ClassBodyNode(JsParserToken open, List<Node> members) => this.At(new ClassBody(members, Span(open, this.Here())));

  private Node StaticBlockNode(JsParserToken staticToken, List<Statement> body) => this.At(new StaticBlock(body, Span(staticToken, this.Here())));

  private MemberParts MethodParts(object key, object parameters, Node body, MemberUse use, JsParserToken? star, JsParserToken? modifier)
    => new(key, use, (ParamsData)parameters, body, star, modifier);

  private MemberParts FieldParts(object key, Node? initializer)
    => new(key, MemberUse.Field, new ParamsData(default, []), initializer, null, null);

  private Node MemberDone(MemberParts parts, JsParserToken? staticToken) {
    var (key, computed) = this.Key(parts.Key);
    var isStatic = staticToken.HasValue;
    if (parts.Use == MemberUse.Field)
      return this.At(new PropertyDefinition(key, (Expression?)parts.Value, PropertyKind.Init, computed, isStatic,
          new Range(StartOf(parts, key), parts.Value?.Range.End ?? key.Range.End)));

    var function = this.MemberFunction(parts, key);
    var kind = parts.Use switch {
      MemberUse.Get => PropertyKind.Get,
      MemberUse.Set => PropertyKind.Set,
      MemberUse.Constructor => PropertyKind.Constructor,
      _ => PropertyKind.Init,
    };
    return this.At(new MethodDefinition(key, function, kind, computed, isStatic, new Range(StartOf(parts, key), parts.Value!.Range.End)));
  }

  private static int StartOf(MemberParts parts, Node key) => parts.Modifier?.Start.Offset ?? parts.Generator?.Start.Offset ?? key.Range.Start;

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
    var start = modifier?.Start.Offset ?? star?.Start.Offset ?? name.Range.Start;
    return this.At(new Property(name, function, kind, computed, true, false, new Range(start, body.Range.End)));
  }

  private Node ObjectPropNode(object key, Node value) {
    var (name, computed) = this.Key(key);
    return this.At(new Property(name, value, PropertyKind.Init, computed, false, false, Span(name, value)));
  }

  private Node ObjectShortNode(Node name, Node? initializer)
    => initializer is null
      ? this.At(new Property(name, name, PropertyKind.Init, false, false, true, name.Range))
      : this.At(new Property(name, this.At(new AssignmentPattern(name, (Expression)initializer, Span(name, initializer))),
          PropertyKind.Init, false, false, true, Span(name, initializer)));

  private Node PrivateIdent(JsParserToken token)
    => this.At(new PrivateIdentifier(token.Text.Substring(1), new Range(token.Start.Offset, token.End.Offset)));

  private object ComputedName(Node expression) => new ComputedNameData(expression);

  private (Node Key, bool Computed) Key(object key)
    => key is ComputedNameData computed ? (computed.Expression, true) : ((Node)key, false);

  // ---------------------------------------------------------------------------------------------
  // Modules

  private Statement ImportNode(JsParserToken keyword, object clause, Node source)
    => this.At(new ImportDeclaration((IEnumerable<Node>)clause, (StringLiteral)source, Span(keyword, source)));

  private Statement ImportBareNode(JsParserToken keyword, Node source)
    => this.At(new ImportDeclaration([], (StringLiteral)source, Span(keyword, source)));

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

  private List<Node> ImportBraceNode(List<Node> specifiers) => Filled(specifiers);

  private Node ImportDefault(Node name) => this.At(new ImportDefaultSpecifier(name, name.Range));

  private Node ImportStar(Node name) => this.At(new ImportNamespaceSpecifier(name, name.Range));

  private Node ImportSpecNode(Node imported, Node local)
    => this.At(new ImportSpecifier(imported, local, Span(imported, local)));

  private Statement ExportDeclarations(JsParserToken keyword, Node declaration)
    => this.At(new ExportNamedDeclaration((Statement)declaration, [], null, Span(keyword, declaration)));

  private Statement ExportNames(JsParserToken keyword, List<Node> specifiers, Node? from)
    => this.At(new ExportNamedDeclaration(null, specifiers, (StringLiteral?)from, new Range(keyword.Start.Offset, from?.Range.End ?? this.Here())));

  private Statement ExportAll(JsParserToken keyword, Node? exported, Node source)
    => this.At(new ExportAllDeclaration(exported, (StringLiteral)source, Span(keyword, source)));

  private Node ExportSpecNode(Node local, Node exported)
    => this.At(new ExportSpecifier(local, exported, Span(local, exported)));

  private Statement ExportDefault(JsParserToken keyword, Node expression)
    => this.At(new ExportDefaultDeclaration(expression, Span(keyword, expression)));

  private Statement ExportDefaultFunction(JsParserToken keyword, JsParserToken? star, Node? name, object parameters, Node body, bool isAsync)
    => this.At(new ExportDefaultDeclaration(
        this.At(new FunctionDeclaration((Identifier?)name, ((ParamsData)parameters).Items, body, isAsync, star.HasValue, Span(keyword, body))),
        new Range(keyword.Start.Offset, body.Range.End)));

  private Statement ExportDefaultClass(JsParserToken keyword, Node? name, Node? heritage, Node body)
    => this.At(new ExportDefaultDeclaration(
        this.At(new ClassDeclaration((Identifier)name!, (Expression?)heritage, (ClassBody)body, Span(keyword, body))),
        new Range(keyword.Start.Offset, body.Range.End)));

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

  private Node Bind(Node name, Node? default_)
    => default_ is null ? name : this.At(new AssignmentPattern(name, (Expression)default_, Span(name, default_)));

  private Node ArrayBind(JsParserToken open, List<Node> elements, Node? default_) {
    var pattern = this.At(new ArrayPattern(Filled(elements).Select(e => (Node?)e), Span(open, this.Here())));
    return default_ is null ? pattern : this.At(new AssignmentPattern(pattern, (Expression)default_, Span(pattern, default_)));
  }

  private Node ObjectBind(JsParserToken open, List<Node> properties, Node? default_) {
    var pattern = this.At(new ObjectPattern(properties, Span(open, this.Here())));
    return default_ is null ? pattern : this.At(new AssignmentPattern(pattern, (Expression)default_, Span(pattern, default_)));
  }

  private Node RestNode(JsParserToken dots, Node target) => this.At(new RestElement(target, Span(dots, target)));

  private Node BindingPropNode(object key, Node target) {
    var (name, computed) = this.Key(key);
    return this.At(new Property(name, target, PropertyKind.Init, computed, false, false, Span(name, target)));
  }

  private Node BindingShortNode(Node name, Node? default_)
    => default_ is null
      ? this.At(new Property(name, name, PropertyKind.Init, false, false, true, name.Range))
      : this.At(new Property(name, this.At(new AssignmentPattern(name, (Expression)default_, Span(name, default_))),
          PropertyKind.Init, false, false, true, Span(name, default_)));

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
        return regex;
      }
    }
  }

  private Node SequenceNode(Node first, List<Node> rest) {
    var expressions = Prepend(first, rest);
    return this.At(new SequenceExpression(expressions, Span(first, rest[rest.Count - 1])));
  }

  private Node AssignmentNode(Node target, object tailData) {
    var tail = (AssignTailData)tailData;
    return this.At(new AssignmentExpression(AssignmentOperatorOf(((JsParserToken)tail.Op).Text), target, (Expression)tail.Right,
        Span(target, tail.Right)));
  }

  private Node YieldNode(JsParserToken keyword, Node? argument, bool delegates)
    => this.At(new YieldExpression((Expression?)argument, delegates, new Range(keyword.Start.Offset, argument?.Range.End ?? keyword.End.Offset)));

  private Node ConditionalNode(Node test, ConditionalTailData? tail)
    => tail is null ? test
      : this.At(new ConditionalExpression((Expression)test, (Expression)tail.Consequent, (Expression)tail.Alternate, Span(test, tail.Alternate)));

  private Node BinaryChain(Node first, object? tailData) {
    var current = first;
    switch (tailData) {
      case List<object> tails:
        foreach (BinaryTailData tail in tails)
          current = this.Binary(current, tail);

        break;
      case BinaryTailData single:
        current = this.Binary(current, single);
        break;
    }

    return current;
  }

  private Node Binary(Node left, BinaryTailData tail) {
    var @operator = BinaryOperatorOf(tail.Op.Text);
    var range = Span(left, tail.Right);
    return @operator is Operator.LogicalAnd or Operator.LogicalOr or Operator.NullishCoalescing
      ? this.At(new LogicalExpression(@operator, (Expression)left, (Expression)tail.Right, range))
      : this.At(new BinaryExpression(@operator, (Expression)left, (Expression)tail.Right, range));
  }

  private Node UnaryNode(JsParserToken token, Node argument)
    => this.At(new UnaryExpression(UnaryOperatorOf(token.Text), (Expression)argument, true, Span(token, argument)));

  private Node AwaitNode(JsParserToken keyword, Node argument)
    => this.At(new AwaitExpression((Expression)argument, Span(keyword, argument)));

  private Node UpdateNode(JsParserToken? token, Node argument, bool prefix) {
    var @operator = token!.Value.Text == "++" ? Operator.Increment : Operator.Decrement;
    var range = prefix
      ? new Range(token.Value.Start.Offset, argument.Range.End)
      : new Range(argument.Range.Start, token.Value.End.Offset);
    return this.At(new UpdateExpression(@operator, (Expression)argument, prefix, range));
  }

  private Node EndPrimary(Node start, List<object> tails) {
    var current = start;
    var chained = false;
    foreach (var tail in tails) {
      switch (tail) {
        case MemberTailMarker member:
          chained |= member.Optional;
          current = this.At(new MemberExpression((Expression)current, (Expression)member.Property, false, member.Optional, Span(current, member.Property)));
          break;
        case IndexTailMarker index:
          chained |= index.Optional;
          current = this.At(new MemberExpression((Expression)current, (Expression)index.Expression, true, index.Optional, Span(current, index.End)));
          break;
        case CallTailMarker call: {
          chained |= call.Optional;
          current = this.At(new CallExpression((Expression)current, Arguments(call.Arguments), call.Optional, Span(current, call.End)));
          break;
        }

        case TaggedTailMarker tagged:
          current = this.At(new TaggedTemplateExpression((Expression)current, (TemplateLiteral)tagged.Quasi, Span(current, tagged.Quasi)));
          break;
      }
    }

    return chained ? this.At(new ChainExpression((Expression)current, current.Range)) : current;
  }

  private Node EndNewCallee(Node start, List<object> tails) {
    var current = start;
    foreach (var tail in tails) {
      switch (tail) {
        case MemberTailMarker member:
          current = this.At(new MemberExpression((Expression)current, (Expression)member.Property, false, false, Span(current, member.Property)));
          break;
        case IndexTailMarker index:
          current = this.At(new MemberExpression((Expression)current, (Expression)index.Expression, true, false, Span(current, index.End)));
          break;
      }
    }

    return current;
  }

  private static IEnumerable<Node> Arguments(List<Node> arguments) {
    foreach (var argument in arguments) {
      if (argument is not null and not ElisionNode)
        yield return argument;
    }
  }

  private static List<Node> Filled(IEnumerable<Node> items) {
    var kept = new List<Node>();
    foreach (var item in items) {
      if (item is not ElisionNode)
        kept.Add(item);
    }

    return kept;
  }

  private object MemberTail(Node name, bool optional) => new MemberTailMarker(name, optional);

  private object IndexTail(Node expression, bool optional) => new IndexTailMarker(expression, optional, this.Here());

  private object CallTail(List<Node> arguments, bool optional) => new CallTailMarker(arguments, optional, this.Here());

  private object TaggedTail(Node quasi) => new TaggedTailMarker(quasi);

  private Node NewNode(Node callee, List<Node>? arguments)
    => this.At(new NewExpression((Expression)callee, Arguments(arguments ?? []), new Range(callee.Range.Start, arguments is null ? callee.Range.End : this.Here())));

  private Node SpreadNode(JsParserToken dots, Node argument) => this.At(new SpreadElement((Expression)argument, Span(dots, argument)));

  private Node ArrayNode(JsParserToken open, List<Node> elements) => this.At(new ArrayExpression(Filled(elements).Select(e => (Node?)e), Span(open, this.Here())));

  private Node ObjectNode(JsParserToken open, List<Node> properties) => this.At(new ObjectExpression(Filled(properties), Span(open, this.Here())));

  private Node AsyncParenArrow(JsParserToken asyncToken, List<Node> parameters, Node body) {
    var list = Filled(parameters);
    return this.At(new ArrowFunctionExpression(list, body, body is not BlockStatement, true, Span(asyncToken, body)));
  }

  private Node ArrowNode(JsParserToken? asyncToken, List<Node> parameters, Node body, bool isAsync) {
    var start = asyncToken?.Start.Offset ?? parameters[0].Range.Start;
    return this.At(new ArrowFunctionExpression(parameters, body, body is not BlockStatement, isAsync, new Range(start, body.Range.End)));
  }

  private Node ArrowParamsDone(JsParserToken open, List<Node> parameters, Node body) {
    var list = Filled(parameters);
    return this.At(new ArrowFunctionExpression(list, body, body is not BlockStatement, false, Span(open, body)));
  }

  private Node ArrowBodyBlock(Node body) => body;

  private Node ArrowBodyExpr(Node expression) => expression;

  private Node PlainTemplate(Node template) => template;

  private Node TemplateDone(object head, List<object> pieces) {
    var chunks = new List<JsParserToken> { (JsParserToken)head };
    var expressions = new List<Expression>();
    foreach (TemplatePieceData piece in pieces) {
      expressions.Add((Expression)piece.Expression);
      chunks.Add((JsParserToken)piece.Chunk);
    }

    var quasis = new List<TemplateElement>();
    foreach (var chunk in chunks)
      quasis.Add(this.At(new TemplateElement(new TemplateValue(CookTemplate(chunk.Text), chunk.Text),
        chunk.Kind == JsTokenKind.TemplateEnd, new Range(chunk.Start.Offset, chunk.End.Offset))));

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
    if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || digits.StartsWith("0X", StringComparison.OrdinalIgnoreCase))
      return Convert.ToInt64(digits.Substring(2), 16);

    if (digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
      return Convert.ToInt64(digits.Substring(2), 2);

    if (digits.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
      return Convert.ToInt64(digits.Substring(2), 8);

    if (digits.Length > 1 && digits[0] == '0' && digits.All(IsOctalDigit) && !digits.Contains('.') && !HasExponent(digits))
      return Convert.ToInt64(digits.Substring(1), 8);

    return double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
  }

  private static bool IsOctalDigit(char ch) => ch is >= '0' and <= '7';

  private static bool HasExponent(string text) => text.Contains('e', StringComparison.OrdinalIgnoreCase);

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


  /// <summary>The cooked text of a template chunk; <see langword="null"/> where an escape is invalid.</summary>
  private static string? CookTemplate(string raw) {
    try {
      var value = new StringBuilder(raw.Length);
      for (var i = 0; i < raw.Length; ++i) {
        var ch = raw[i];
        if (ch != '\\') {
          value.Append(ch);
          continue;
        }

        ++i;
        if (i >= raw.Length)
          break;

        var escape = raw[i];
        switch (escape) {
          case 'n': value.Append('\n'); break;
          case 'r': value.Append('\r'); break;
          case 't': value.Append('\t'); break;
          case 'b': value.Append('\b'); break;
          case 'f': value.Append('\f'); break;
          case 'v': value.Append('\v'); break;
          case '\n': break;
          case '\r': i += i + 1 < raw.Length && raw[i + 1] == '\n' ? 1 : 0; break;
          case 'x': value.Append((char)Hex(raw, ref i, 2)); break;
          case 'u': AppendUnicodeEscape(raw, ref i, value); break;
          default: value.Append(escape); break;
        }
      }

      return value.ToString();
    } catch (Exception exception) when (exception is FormatException or IndexOutOfRangeException) {
      return null;
    }
  }

  private static void AppendUnicodeEscape(string text, ref int i, StringBuilder value) {
    if (i + 1 < text.Length && text[i + 1] == '{') {
      ++i;
      var end = text.IndexOf('}', i + 1);
      var code = Hex(text, ref i, end - i - 1);
      if (code > 0x10FFFF)
        throw new FormatException();

      ++i;
      value.Append(code <= 0xFFFF ? ((char)code).ToString() : char.ConvertFromUtf32(code));
      return;
    }

    var unit = Hex(text, ref i, 4);
    value.Append((char)unit);
  }


  private static int Hex(string text, ref int i, int count) {
    var code = 0;
    for (var n = 0; n < count; ++n) {
      var digit = HexDigit(text[i + 1 + n]);
      if (digit < 0)
        throw new FormatException();

      code = (code * 16) + digit;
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
