using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>A name: a variable, a property, a label - anything the program spells out.</summary>
public sealed class Identifier : Expression {

  /// <summary>A name at the range.</summary>
  public Identifier(string name, Range range)
    : base(range) => this.Name = name;

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Identifier;

  /// <summary>The name as spelled.</summary>
  public string Name { get; }

}

/// <summary>A value written in the program: a string, number, bigint, boolean, null or regular expression.</summary>
public class Literal : Expression {

  /// <summary>A literal of a kind at the range.</summary>
  public Literal(TokenKind kind, Range range)
    : base(range) => this.Kind = kind;

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Literal;

  /// <summary>The spelling class of the literal.</summary>
  public TokenKind Kind { get; }

  /// <summary>The value: a string, a boxed double, a boxed bool - null for the literals that hold their value elsewhere.</summary>
  public object? Value { get; set; }

  /// <summary>The source text of the literal, kept only when the parser was told to.</summary>
  public string? Raw { get; set; }

}

/// <summary>A regular expression literal - the pattern and flags live beside the rendered tree.</summary>
public sealed class RegExpLiteral : Literal {

  /// <summary>A regular expression at the range.</summary>
  public RegExpLiteral(Range range)
    : base(TokenKind.RegExpLiteral, range) {
  }

  /// <summary>The literal as written, its delimiters and flags among them.</summary>
  public RegExpValue? RegExp { get; set; }

  /// <summary>The reading of the literal; the sealed trees print it under the oracle's own name.</summary>
  public RegExpParseResult ParseResult { get; } = new();

  /// <summary>The pattern, read for the lowering.</summary>
  internal string Pattern { get; set; } = string.Empty;

  /// <summary>The flags, read for the lowering.</summary>
  internal string Flags { get; set; } = string.Empty;

  /// <summary>The reading of a regular expression literal - the recorded trees name the reading this way.</summary>
  public sealed class RegExpParseResult {

    /// <inheritdoc/>
    public override string ToString() => "Acornima.RegExpParseResult";

  }

  /// <summary>A regular expression as written in the source.</summary>
  public sealed class RegExpValue {

    /// <summary>The literal <paramref name="raw"/> as written.</summary>
    public RegExpValue(string raw) => this.Raw = raw;

    private string Raw { get; }

    /// <inheritdoc/>
    public override string ToString() => this.Raw;

  }

}

/// <summary>A text written in quotes.</summary>
public sealed class StringLiteral : Literal {

  /// <summary>A string at the range.</summary>
  public StringLiteral(string value, Range range)
    : base(TokenKind.StringLiteral, range) => this.Value = value;

}

/// <summary>A number written in the program.</summary>
public sealed class NumericLiteral : Literal {

  /// <summary>A number at the range.</summary>
  public NumericLiteral(double value, Range range)
    : base(TokenKind.NumericLiteral, range) => this.Value = value;

}

/// <summary>A whole number written with the <c>n</c> suffix.</summary>
public sealed class BigIntLiteral : Literal {

  /// <summary>A bigint at the range, the digits read in every radix ES2022 writes them in.</summary>
  public BigIntLiteral(string digits, Range range)
    : base(TokenKind.BigIntLiteral, range) => this.Value = Parse(digits);

  private static BigInteger Parse(string digits) {
    if (digits.Length > 2 && digits[0] == '0')
      switch (digits[1]) {
        case 'x' or 'X':
          // A literal bigint never carries its sign - the minus stands in front as a unary
          // operator - and the hex digits are unsigned: the zero keeps the high bit out of play.
          return BigInteger.Parse("0" + digits[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        case 'b' or 'B':
          return FromDigits(digits[2..], 2);
        case 'o' or 'O':
          return FromDigits(digits[2..], 8);
      }

    return BigInteger.Parse(digits, CultureInfo.InvariantCulture);
  }

  private static BigInteger FromDigits(string digits, int radix) {
    var value = BigInteger.Zero;
    foreach (var ch in digits)
      value = (value * radix) + (ch - '0');

    return value;
  }

}

/// <summary><c>true</c> or <c>false</c>.</summary>
public sealed class BooleanLiteral : Literal {

  /// <summary>A boolean at the range.</summary>
  public BooleanLiteral(bool value, Range range)
    : base(TokenKind.BooleanLiteral, range) => this.Value = value;

}

/// <summary><c>null</c>.</summary>
public sealed class NullLiteral : Literal {

  /// <summary>A null at the range.</summary>
  public NullLiteral(Range range)
    : base(TokenKind.NullLiteral, range) {
  }

}

/// <summary>The whole parsed file: the goal it was parsed as and its statements.</summary>
public sealed class Program : Node {

  /// <summary>A program at the range.</summary>
  public Program(Range range)
    : base(range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Program;

  /// <summary>The statements, in order.</summary>
  public NodeList<Node> Body { get; } = new();

  /// <summary>The goal the file was parsed as.</summary>
  public SourceType SourceType { get; set; }

  /// <summary>Whether the file parses under strict rules - every module is.</summary>
  public bool Strict { get; set; }

  /// <summary>Appends a statement - the parser fills the program as it reads it.</summary>
  public void AddStatement(Node statement) {
    this.Body.Add(statement);
    this.AddChild(statement);
  }

}

/// <summary>An expression evaluated for its effect.</summary>
public class ExpressionStatement : Statement {

  /// <summary>An expression statement at the range.</summary>
  public ExpressionStatement(Expression expression, Range range)
    : base(range) {
    this.Expression = expression;
    this.AddChild(expression);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ExpressionStatement;

  /// <summary>The expression.</summary>
  public Expression Expression { get; }

}

/// <summary>A list of statements between braces.</summary>
public class BlockStatement : Statement {

  /// <summary>A block at the range.</summary>
  public BlockStatement(IEnumerable<Node> body, Range range)
    : base(range) {
    this.Body = new NodeList<Node>(body);
    this.AddChildren(this.Body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.BlockStatement;

  /// <summary>The statements, in order.</summary>
  public NodeList<Node> Body { get; }

  /// <summary>Whether the block runs under strict rules - the function bodies and directives say so.</summary>
  public bool Strict { get; set; }

}

/// <summary>A statement that does nothing.</summary>
public sealed class EmptyStatement : Statement {

  /// <summary>An empty statement at the range.</summary>
  public EmptyStatement(Range range)
    : base(range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.EmptyStatement;

}

/// <summary>The current object.</summary>
public sealed class ThisExpression : Expression {

  /// <summary>A <c>this</c> at the range.</summary>
  public ThisExpression(Range range)
    : base(range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ThisExpression;

}

/// <summary>The parent object of a method.</summary>
public sealed class Super : Expression {

  /// <summary>A <c>super</c> at the range.</summary>
  public Super(Range range)
    : base(range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Super;

}

/// <summary>A choice: one of two branches on a condition.</summary>
public sealed class IfStatement : Statement {

  /// <summary>A choice at the range, with or without the alternative.</summary>
  public IfStatement(Expression test, Statement consequent, Statement? alternate, Range range)
    : base(range) {
    this.Test = test;
    this.Consequent = consequent;
    this.Alternate = alternate;
    this.AddChild(test);
    this.AddChild(consequent);
    this.AddChild(alternate);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.IfStatement;

  /// <summary>The condition.</summary>
  public Expression Test { get; }

  /// <summary>The branch taken when the condition holds.</summary>
  public Statement Consequent { get; }

  /// <summary>The branch taken when it does not, absent when there is none.</summary>
  public Statement? Alternate { get; }

}

/// <summary>A loop that tests before each turn.</summary>
public sealed class WhileStatement : Statement {

  /// <summary>A while-loop at the range.</summary>
  public WhileStatement(Expression test, Statement body, Range range)
    : base(range) {
    this.Test = test;
    this.Body = body;
    this.AddChild(test);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.WhileStatement;

  /// <summary>The condition.</summary>
  public Expression Test { get; }

  /// <summary>The body.</summary>
  public Statement Body { get; }

}

/// <summary>A loop that tests after each turn.</summary>
public sealed class DoWhileStatement : Statement {

  /// <summary>A do-while at the range.</summary>
  public DoWhileStatement(Statement body, Expression test, Range range)
    : base(range) {
    this.Body = body;
    this.Test = test;
    this.AddChild(body);
    this.AddChild(test);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.DoWhileStatement;

  /// <summary>The body.</summary>
  public Statement Body { get; }

  /// <summary>The condition.</summary>
  public Expression Test { get; }

}

/// <summary>The classic three-part loop.</summary>
public sealed class ForStatement : Statement {

  /// <summary>A for-loop at the range, its parts absent where the source leaves them out.</summary>
  public ForStatement(Node? init, Expression? test, Expression? update, Statement body, Range range)
    : base(range) {
    this.Init = init;
    this.Test = test;
    this.Update = update;
    this.Body = body;
    this.AddChild(init);
    this.AddChild(test);
    this.AddChild(update);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ForStatement;

  /// <summary>The initializer: a declaration or an expression.</summary>
  public Node? Init { get; }

  /// <summary>The condition.</summary>
  public Expression? Test { get; }

  /// <summary>The step.</summary>
  public Expression? Update { get; }

  /// <summary>The body.</summary>
  public Statement Body { get; }

}

/// <summary>The loop over the keys of a value.</summary>
public sealed class ForInStatement : Statement {

  /// <summary>A for-in at the range, its left a declaration or an assignment target.</summary>
  public ForInStatement(Node left, Expression right, Statement body, Range range)
    : base(range) {
    this.Left = left;
    this.Right = right;
    this.Body = body;
    this.AddChild(left);
    this.AddChild(right);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ForInStatement;

  /// <summary>The binding or target the key lands in.</summary>
  public Node Left { get; }

  /// <summary>The value iterated.</summary>
  public Expression Right { get; }

  /// <summary>The body.</summary>
  public Statement Body { get; }

}

/// <summary>The loop over the items of a value.</summary>
public sealed class ForOfStatement : Statement {

  /// <summary>A for-of at the range, its left a declaration or an assignment target.</summary>
  public ForOfStatement(Node left, Expression right, Statement body, Range range, bool hasAwait = false)
    : base(range) {
    this.Left = left;
    this.Right = right;
    this.Body = body;
    this.Await = hasAwait;
    this.AddChild(left);
    this.AddChild(right);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ForOfStatement;

  /// <summary>The binding or target the item lands in.</summary>
  public Node Left { get; }

  /// <summary>The value iterated.</summary>
  public Expression Right { get; }

  /// <summary>The body.</summary>
  public Statement Body { get; }

  /// <summary>Whether the loop awaits its iteration.</summary>
  public bool Await { get; }

}

/// <summary>The statement that asks a debugger to stop.</summary>
public sealed class DebuggerStatement : Statement {

  /// <summary>A debugger statement at the range.</summary>
  public DebuggerStatement(Range range)
    : base(range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.DebuggerStatement;

}

/// <summary>A value handed back from a call.</summary>
public sealed class ReturnStatement : Statement {

  /// <summary>A return at the range, with or without the value.</summary>
  public ReturnStatement(Expression? argument, Range range)
    : base(range) {
    this.Argument = argument;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ReturnStatement;

  /// <summary>The value, absent for a bare return.</summary>
  public Expression? Argument { get; }

}

/// <summary>A transfer out of the enclosing loops, or to the enclosing label.</summary>
public sealed class BreakStatement : Statement {

  /// <summary>A break at the range, with or without the label.</summary>
  public BreakStatement(Identifier? label, Range range)
    : base(range) {
    this.Label = label;
    this.AddChild(label);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.BreakStatement;

  /// <summary>The label, absent for a plain break.</summary>
  public Identifier? Label { get; }

}

/// <summary>A transfer to the next turn of the enclosing loop, or of the enclosing label.</summary>
public sealed class ContinueStatement : Statement {

  /// <summary>A continue at the range, with or without the label.</summary>
  public ContinueStatement(Identifier? label, Range range)
    : base(range) {
    this.Label = label;
    this.AddChild(label);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ContinueStatement;

  /// <summary>The label, absent for a plain continue.</summary>
  public Identifier? Label { get; }

}

/// <summary>An exception thrown.</summary>
public sealed class ThrowStatement : Statement {

  /// <summary>A throw at the range.</summary>
  public ThrowStatement(Expression argument, Range range)
    : base(range) {
    this.Argument = argument;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ThrowStatement;

  /// <summary>The thrown value.</summary>
  public Expression Argument { get; }

}

/// <summary>One binding statement: several names declared the same way.</summary>
public sealed class VariableDeclaration : Statement {

  /// <summary>A declaration at the range.</summary>
  public VariableDeclaration(VariableDeclarationKind kind, IEnumerable<Node> declarations, Range range)
    : base(range) {
    this.Kind = kind;
    this.Declarations = new NodeList<Node>(declarations);
    this.AddChildren(this.Declarations);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.VariableDeclaration;

  /// <summary>The binding.</summary>
  public VariableDeclarationKind Kind { get; }

  /// <summary>The names, in order.</summary>
  public NodeList<Node> Declarations { get; }

}

/// <summary>One name of a declaration, with or without its value.</summary>
public sealed class VariableDeclarator : Node {

  /// <summary>A declarator at the range, with or without the value.</summary>
  public VariableDeclarator(Node id, Expression? init, Range range)
    : base(range) {
    this.Id = id;
    this.Init = init;
    this.AddChild(id);
    this.AddChild(init);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.VariableDeclarator;

  /// <summary>The name or pattern.</summary>
  public Node Id { get; }

  /// <summary>The value, absent when the name starts undefined.</summary>
  public Expression? Init { get; }

}

/// <summary>A function: parameters and a body, named or not.</summary>
public class Function : Expression, IFunction {

  /// <summary>A function at the range.</summary>
  protected Function(Identifier? id, IEnumerable<Node> @params, Node body, bool isAsync, bool generator, Range range)
    : base(range) {
    this.Id = id;
    this.Params = new NodeList<Node>(@params);
    this.Body = body;
    this.Async = isAsync;
    this.Generator = generator;
    this.AddChild(id);
    this.AddChildren(this.Params);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.FunctionExpression;

  /// <inheritdoc/>
  public Identifier? Id { get; }

  /// <inheritdoc/>
  public NodeList<Node> Params { get; }

  /// <inheritdoc/>
  public Node Body { get; }

  /// <inheritdoc/>
  public bool Async { get; }

  /// <inheritdoc/>
  public bool Generator { get; }

}

/// <summary>A function written as a statement of its own.</summary>
public sealed class FunctionDeclaration : Statement {

  /// <summary>A declared function at the range.</summary>
  public FunctionDeclaration(Identifier? id, IEnumerable<Node> @params, Node body, bool isAsync, bool generator, Range range)
    : base(range) {
    this.Id = id;
    this.Params = new NodeList<Node>(@params);
    this.Body = body;
    this.Async = isAsync;
    this.Generator = generator;
    this.AddChild(id);
    this.AddChildren(this.Params);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.FunctionDeclaration;

  /// <summary>The name, absent for a default export.</summary>
  public Identifier? Id { get; }

  /// <summary>The parameters.</summary>
  public NodeList<Node> Params { get; }

  /// <summary>The body.</summary>
  public Node Body { get; }

  /// <summary>Whether the function awaits.</summary>
  public bool Async { get; }

  /// <summary>Whether the function yields values.</summary>
  public bool Generator { get; }

}

/// <summary>A function written where a value is expected.</summary>
public sealed class FunctionExpression : Function {

  /// <summary>An expressed function at the range, its name absent for an anonymous one.</summary>
  public FunctionExpression(Identifier? id, IEnumerable<Node> @params, Node body, bool isAsync, bool generator, Range range)
    : base(id, @params, body, isAsync, generator, range) {
  }

}

/// <summary>An object read from the program: a member, a call, a chain of either.</summary>
public abstract class MemberExpressionBase : Expression {

  /// <summary>A member read at the range.</summary>
  protected MemberExpressionBase(Expression @object, Expression property, bool computed, bool optional, Range range)
    : base(range) {
    this.Object = @object;
    this.Property = property;
    this.Computed = computed;
    this.Optional = optional;
    this.AddChild(@object);
    this.AddChild(property);
  }

  /// <summary>The object read.</summary>
  public Expression Object { get; }

  /// <summary>The member: a name or, when computed, the index expression.</summary>
  public Expression Property { get; }

  /// <summary>Whether the member was read with brackets.</summary>
  public bool Computed { get; }

  /// <summary>Whether the read is optional - part of a chain that stops at null.</summary>
  public bool Optional { get; }

}

/// <summary>A property read: <c>o.k</c> or <c>o[k]</c>, optionally chained.</summary>
public sealed class MemberExpression : MemberExpressionBase {

  /// <summary>A member read at the range.</summary>
  public MemberExpression(Expression @object, Expression property, bool computed, bool optional, Range range)
    : base(@object, property, computed, optional, range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.MemberExpression;

}

/// <summary>A call: a callee and its arguments.</summary>
public class CallExpression : Expression {

  /// <summary>A call at the range.</summary>
  public CallExpression(Expression callee, IEnumerable<Node> arguments, bool optional, Range range)
    : base(range) {
    this.Callee = callee;
    this.Arguments = new NodeList<Node>(arguments);
    this.Optional = optional;
    this.AddChild(callee);
    this.AddChildren(this.Arguments);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.CallExpression;

  /// <summary>The callee.</summary>
  public Expression Callee { get; }

  /// <summary>The arguments, in order.</summary>
  public NodeList<Node> Arguments { get; }

  /// <summary>Whether the call is optional - part of a chain that stops at null.</summary>
  public bool Optional { get; }

}

/// <summary>An object made by calling a constructor.</summary>
public sealed class NewExpression : CallExpression {

  /// <summary>A construction at the range.</summary>
  public NewExpression(Expression callee, IEnumerable<Node> arguments, Range range)
    : base(callee, arguments, false, range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.NewExpression;

}

/// <summary>An array written out, holes included.</summary>
public sealed class ArrayExpression : Expression {

  /// <summary>An array literal at the range.</summary>
  public ArrayExpression(IEnumerable<Node?> elements, Range range)
    : base(range) {
    this.Elements = new NodeList<Node?>();
    foreach (var element in elements)
      this.Elements.Add(element);

    this.AddChildren(this.Elements!);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ArrayExpression;

  /// <summary>The elements, the absent ones standing for holes.</summary>
  public NodeList<Node?> Elements { get; }

}

/// <summary>An object written out.</summary>
public sealed class ObjectExpression : Expression {

  /// <summary>An object literal at the range.</summary>
  public ObjectExpression(IEnumerable<Node> properties, Range range)
    : base(range) {
    this.Properties = new NodeList<Node>(properties);
    this.AddChildren(this.Properties);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ObjectExpression;

  /// <summary>The members, in order.</summary>
  public NodeList<Node> Properties { get; }

}

/// <summary>One member of an object literal.</summary>
public sealed class Property : Node {

  /// <summary>A member at the range.</summary>
  public Property(Node key, Node value, PropertyKind kind, bool computed, bool method, bool shorthand, Range range)
    : base(range) {
    this.Key = key;
    this.Value = value;
    this.Kind = kind;
    this.Computed = computed;
    this.Method = method;
    this.Shorthand = shorthand;
    if (!shorthand)
      this.AddChild(key);

    this.AddChild(value);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.Property;

  /// <summary>The key: a name, a string, a number or, when computed, an expression.</summary>
  public Node Key { get; }

  /// <summary>The value: an expression, a function or an accessor pair.</summary>
  public Node Value { get; }

  /// <summary>What kind of member it is.</summary>
  public PropertyKind Kind { get; }

  /// <summary>Whether the key was written in brackets.</summary>
  public bool Computed { get; }

  /// <summary>Whether the member was written as a method.</summary>
  public bool Method { get; }

  /// <summary>Whether the member was written as its bare name.</summary>
  public bool Shorthand { get; }

}

/// <summary>An operand spread into a call or a literal.</summary>
public sealed class SpreadElement : Expression {

  /// <summary>A spread at the range.</summary>
  public SpreadElement(Expression argument, Range range)
    : base(range) {
    this.Argument = argument;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.SpreadElement;

  /// <summary>Whether a comma stands behind the spread, which no rest element may have.</summary>
  internal bool CommaBehind { get; init; }

  /// <summary>The spread operand.</summary>
  public Expression Argument { get; }

}

/// <summary>An operation on one operand.</summary>
public class UnaryExpression : Expression {

  /// <summary>A unary operation at the range.</summary>
  public UnaryExpression(Operator @operator, Expression argument, bool prefix, Range range)
    : base(range) {
    this.Operator = @operator;
    this.Argument = argument;
    this.Prefix = prefix;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.UnaryExpression;

  /// <summary>The operation.</summary>
  public Operator Operator { get; }

  /// <summary>The operand.</summary>
  public Expression Argument { get; }

  /// <summary>Whether the operator stands before the operand.</summary>
  public bool Prefix { get; }

}

/// <summary>An increment or decrement.</summary>
public sealed class UpdateExpression : UnaryExpression {

  /// <summary>An update at the range.</summary>
  public UpdateExpression(Operator @operator, Expression argument, bool prefix, Range range)
    : base(@operator, argument, prefix, range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.UpdateExpression;

}

/// <summary>An operation on two operands.</summary>
public class BinaryExpression : Expression {

  /// <summary>A binary operation at the range.</summary>
  public BinaryExpression(Operator @operator, Expression left, Expression right, Range range)
    : base(range) {
    this.Operator = @operator;
    this.Left = left;
    this.Right = right;
    this.AddChild(left);
    this.AddChild(right);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.BinaryExpression;

  /// <summary>The operation.</summary>
  public Operator Operator { get; }

  /// <summary>The left operand.</summary>
  public Expression Left { get; }

  /// <summary>The right operand.</summary>
  public Expression Right { get; }

}

/// <summary>A short-circuiting operation on two operands.</summary>
public sealed class LogicalExpression : BinaryExpression {

  /// <summary>A logical operation at the range.</summary>
  public LogicalExpression(Operator @operator, Expression left, Expression right, Range range)
    : base(@operator, left, right, range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.LogicalExpression;

  /// <summary>Where the <c>??</c> of a coalesce stands, kept to refuse an unparenthesized one at its operator.</summary>
  internal int CoalescePosition { get; set; } = -1;

}

/// <summary>A value written to a place.</summary>
public sealed class AssignmentExpression : Expression {

  /// <summary>An assignment at the range.</summary>
  public AssignmentExpression(Operator @operator, Node left, Expression right, Range range)
    : base(range) {
    this.Operator = @operator;
    this.Left = left;
    this.Right = right;
    this.AddChild(left);
    this.AddChild(right);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.AssignmentExpression;

  /// <summary>The operation.</summary>
  public Operator Operator { get; }

  /// <summary>The place: a name or a pattern.</summary>
  public Node Left { get; }

  /// <summary>The value.</summary>
  public Expression Right { get; }

}

/// <summary>A choice of two expressions on a condition.</summary>
public sealed class ConditionalExpression : Expression {

  /// <summary>A conditional at the range.</summary>
  public ConditionalExpression(Expression test, Expression consequent, Expression alternate, Range range)
    : base(range) {
    this.Test = test;
    this.Consequent = consequent;
    this.Alternate = alternate;
    this.AddChild(test);
    this.AddChild(consequent);
    this.AddChild(alternate);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ConditionalExpression;

  /// <summary>The condition.</summary>
  public Expression Test { get; }

  /// <summary>The expression taken when the condition holds.</summary>
  public Expression Consequent { get; }

  /// <summary>The expression taken when it does not.</summary>
  public Expression Alternate { get; }

}

/// <summary>Several expressions in sequence, the last one the value.</summary>
public sealed class SequenceExpression : Expression {

  /// <summary>A sequence at the range.</summary>
  public SequenceExpression(IEnumerable<Node> expressions, Range range)
    : base(range) {
    this.Expressions = new NodeList<Node>(expressions);
    this.AddChildren(this.Expressions);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.SequenceExpression;

  /// <summary>The expressions, in order.</summary>
  public NodeList<Node> Expressions { get; }

}

/// <summary>The optional-chaining wrapper: a read or call that stops at null.</summary>
public sealed class ChainExpression : Expression {

  /// <summary>A chain at the range.</summary>
  public ChainExpression(Expression expression, Range range)
    : base(range) {
    this.Expression = expression;
    this.AddChild(expression);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ChainExpression;

  /// <summary>The chained expression.</summary>
  public Expression Expression { get; }

}
