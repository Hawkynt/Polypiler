using System.Collections.Generic;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>An array written as a binding target.</summary>
public sealed class ArrayPattern : Expression {

  /// <summary>An array pattern at the range.</summary>
  public ArrayPattern(IEnumerable<Node?> elements, Range range)
    : base(range) {
    this.Elements = new NodeList<Node?>();
    foreach (var element in elements)
      this.Elements.Add(element);

    this.AddChildren(this.Elements!);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ArrayPattern;

  /// <summary>The places, the absent ones standing for holes.</summary>
  public NodeList<Node?> Elements { get; }

}

/// <summary>An object written as a binding target.</summary>
public sealed class ObjectPattern : Expression {

  /// <summary>An object pattern at the range.</summary>
  public ObjectPattern(IEnumerable<Node> properties, Range range)
    : base(range) {
    this.Properties = new NodeList<Node>(properties);
    this.AddChildren(this.Properties);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ObjectPattern;

  /// <summary>The places, in order.</summary>
  public NodeList<Node> Properties { get; }

}

/// <summary>A place with the value it falls back to.</summary>
public sealed class AssignmentPattern : Expression {

  /// <summary>A fallback at the range.</summary>
  public AssignmentPattern(Node left, Expression right, Range range)
    : base(range) {
    this.Left = left;
    this.Right = right;
    this.AddChild(left);
    this.AddChild(right);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.AssignmentPattern;

  /// <summary>The place.</summary>
  public Node Left { get; }

  /// <summary>Where the equals sign of a shorthand property stands, which only a pattern may have; -1 elsewhere.</summary>
  internal int InitializerAt { get; init; } = -1;

  /// <summary>The value taken when the incoming one is undefined.</summary>
  public Expression Right { get; }

}

/// <summary>The remaining elements or properties gathered into one name.</summary>
public sealed class RestElement : Expression {

  /// <summary>A rest at the range.</summary>
  public RestElement(Node argument, Range range)
    : base(range) {
    this.Argument = argument;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.RestElement;

  /// <summary>The gathered place.</summary>
  public Node Argument { get; }

}

/// <summary>A function written as an arrow.</summary>
public sealed class ArrowFunctionExpression : Expression, IFunction {

  /// <summary>An arrow at the range; the body is a block or the single expression.</summary>
  public ArrowFunctionExpression(IEnumerable<Node> @params, Node body, bool isExpression, bool isAsync, Range range)
    : base(range) {
    this.Params = new NodeList<Node>(@params);
    this.Body = body;
    this.Expression = isExpression;
    this.Async = isAsync;
    this.AddChildren(this.Params);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ArrowFunctionExpression;

  /// <inheritdoc/>
  public Identifier? Id => null;

  /// <inheritdoc/>
  public NodeList<Node> Params { get; }

  /// <inheritdoc/>
  public Node Body { get; }

  /// <summary>Whether the body is a single expression rather than a block.</summary>
  public bool Expression { get; }

  /// <inheritdoc/>
  public bool Async { get; }

  /// <inheritdoc/>
  public bool Generator => false;

}

/// <summary>A value handed out of a generator, or the one it waits for.</summary>
public sealed class YieldExpression : Expression {

  /// <summary>A yield at the range, with or without the value.</summary>
  public YieldExpression(Expression? argument, bool delegateFlag, Range range)
    : base(range) {
    this.Argument = argument;
    this.Delegate = delegateFlag;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.YieldExpression;

  /// <summary>The yielded value.</summary>
  public Expression? Argument { get; }

  /// <summary>Whether the yielded iterable is spread out.</summary>
  public bool Delegate { get; }

}

/// <summary>A value waited for.</summary>
public sealed class AwaitExpression : Expression {

  /// <summary>An await at the range.</summary>
  public AwaitExpression(Expression argument, Range range)
    : base(range) {
    this.Argument = argument;
    this.AddChild(argument);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.AwaitExpression;

  /// <summary>The awaited expression.</summary>
  public Expression Argument { get; }

}

/// <summary>A name that belongs to the class body alone.</summary>
public sealed class PrivateIdentifier : Expression {

  /// <summary>A private name at the range.</summary>
  public PrivateIdentifier(string name, Range range)
    : base(range) => this.Name = name;

  /// <inheritdoc/>
  public override NodeType Type => NodeType.PrivateIdentifier;

  /// <summary>The name, without the hash.</summary>
  public string Name { get; }

}

/// <summary>The members of a class.</summary>
public sealed class ClassBody : Node {

  /// <summary>A class body at the range.</summary>
  public ClassBody(IEnumerable<Node> body, Range range)
    : base(range) {
    this.Body = new NodeList<Node>(body);
    this.AddChildren(this.Body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ClassBody;

  /// <summary>The members, in order.</summary>
  public NodeList<Node> Body { get; }

}

/// <summary>A class written as a statement of its own.</summary>
public sealed class ClassDeclaration : Statement {

  /// <summary>A declared class at the range.</summary>
  public ClassDeclaration(Identifier id, Expression? superClass, ClassBody body, Range range)
    : base(range) {
    this.Id = id;
    this.SuperClass = superClass;
    this.Body = body;
    this.AddChild(id);
    this.AddChild(superClass);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ClassDeclaration;

  /// <summary>The name.</summary>
  public Identifier Id { get; }

  /// <summary>The parent, absent for a root class.</summary>
  public Expression? SuperClass { get; }

  /// <summary>The members.</summary>
  public ClassBody Body { get; }

}

/// <summary>A class written where a value is expected.</summary>
public sealed class ClassExpression : Expression {

  /// <summary>An expressed class at the range.</summary>
  public ClassExpression(Identifier? id, Expression? superClass, ClassBody body, Range range)
    : base(range) {
    this.Id = id;
    this.SuperClass = superClass;
    this.Body = body;
    this.AddChild(id);
    this.AddChild(superClass);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ClassExpression;

  /// <summary>The name, absent for an anonymous expression.</summary>
  public Identifier? Id { get; }

  /// <summary>The parent, absent for a root class.</summary>
  public Expression? SuperClass { get; }

  /// <summary>The members.</summary>
  public ClassBody Body { get; }

}

/// <summary>One member of a class, be it a method or a field.</summary>
public abstract class ClassProperty : Node {

  /// <summary>A member at the range.</summary>
  protected ClassProperty(Node key, bool computed, PropertyKind kind, bool isStatic, Range range)
    : base(range) {
    this.Key = key;
    this.Computed = computed;
    this.Kind = kind;
    this.Static = isStatic;
  }

  /// <summary>The key: a name, a private name, a string, a number or, when computed, an expression.</summary>
  public Node Key { get; }

  /// <summary>Whether the key was written in brackets.</summary>
  public bool Computed { get; }

  /// <summary>What kind of member it is.</summary>
  public PropertyKind Kind { get; }

  /// <summary>Whether the member belongs to the class rather than its instances.</summary>
  public bool Static { get; }

}

/// <summary>A method of a class.</summary>
public sealed class MethodDefinition : ClassProperty {

  /// <summary>A method at the range.</summary>
  public MethodDefinition(Node key, Function value, PropertyKind kind, bool computed, bool isStatic, Range range)
    : base(key, computed, kind, isStatic, range) {
    this.Value = value;
    this.AddChild(key);
    this.AddChild(value);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.MethodDefinition;

  /// <summary>The function.</summary>
  public Function Value { get; }

}

/// <summary>A field of a class, with or without its initial value.</summary>
public sealed class PropertyDefinition : ClassProperty {

  /// <summary>A field at the range, with or without the value.</summary>
  public PropertyDefinition(Node key, Expression? value, PropertyKind kind, bool computed, bool isStatic, Range range)
    : base(key, computed, kind, isStatic, range) {
    this.Value = value;
    this.AddChild(key);
    this.AddChild(value);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.PropertyDefinition;

  /// <summary>The initial value.</summary>
  public Expression? Value { get; }

}

/// <summary>A run of statements executed once when the class is defined.</summary>
public sealed class StaticBlock : BlockStatement {

  /// <summary>A static block at the range.</summary>
  public StaticBlock(IEnumerable<Node> body, Range range)
    : base(body, range) {
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.StaticBlock;

}

/// <summary>A value read from the program between backticks, with the values interleaved.</summary>
public sealed class TemplateLiteral : Expression {

  /// <summary>A template at the range.</summary>
  public TemplateLiteral(IEnumerable<TemplateElement> quasis, IEnumerable<Expression> expressions, Range range)
    : base(range) {
    this.Quasis = new NodeList<TemplateElement>(quasis);
    this.Expressions = new NodeList<Expression>(expressions);
    var quasisList = new List<TemplateElement>(this.Quasis);
    var expressionsList = new List<Expression>(this.Expressions);
    for (var index = 0; index < quasisList.Count; ++index) {
      this.AddChild(quasisList[index]);
      if (index < expressionsList.Count)
        this.AddChild(expressionsList[index]);
    }
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.TemplateLiteral;

  /// <summary>The literal parts, one more than the values.</summary>
  public NodeList<TemplateElement> Quasis { get; }

  /// <summary>The values, in order.</summary>
  public NodeList<Expression> Expressions { get; }

}

/// <summary>The cooked text of a template part, falling back to its raw text.</summary>
public readonly struct TemplateValue {

  private readonly string? raw;

  /// <summary>A value.</summary>
  public TemplateValue(string? cooked, string raw) {
    this.Cooked = cooked;
    this.raw = raw;
  }

  /// <summary>The text with the escapes read, null when an escape says the part is not a string.</summary>
  public string? Cooked { get; }

  /// <summary>The text as written.</summary>
  public string Raw => this.raw ?? string.Empty;

  /// <summary>The cooked text, or the raw one when there is no cooked.</summary>
  public override string ToString() => this.Cooked ?? this.Raw;

}

/// <summary>One literal part of a template.</summary>
public sealed class TemplateElement : Node {

  /// <summary>A template part at the range.</summary>
  public TemplateElement(TemplateValue value, bool tail, Range range)
    : base(range) {
    this.Value = value;
    this.Tail = tail;
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.TemplateElement;

  /// <summary>The text.</summary>
  public TemplateValue Value { get; }

  /// <summary>Whether the part closes the template.</summary>
  public bool Tail { get; }

}

/// <summary>A template run through a function.</summary>
public sealed class TaggedTemplateExpression : Expression {

  /// <summary>A tagged template at the range.</summary>
  public TaggedTemplateExpression(Expression tag, TemplateLiteral quasi, Range range)
    : base(range) {
    this.Tag = tag;
    this.Quasi = quasi;
    this.AddChild(tag);
    this.AddChild(quasi);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.TaggedTemplateExpression;

  /// <summary>The function.</summary>
  public Expression Tag { get; }

  /// <summary>The template.</summary>
  public TemplateLiteral Quasi { get; }

}

/// <summary>A choice between labelled branches on one value.</summary>
public sealed class SwitchStatement : Statement {

  /// <summary>A switch at the range.</summary>
  public SwitchStatement(Expression discriminant, IEnumerable<Node> cases, Range range)
    : base(range) {
    this.Discriminant = discriminant;
    this.Cases = new NodeList<Node>(cases);
    this.AddChild(discriminant);
    this.AddChildren(this.Cases);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.SwitchStatement;

  /// <summary>The value compared.</summary>
  public Expression Discriminant { get; }

  /// <summary>The branches, in order.</summary>
  public NodeList<Node> Cases { get; }

}

/// <summary>One branch of a switch: a label and the statements it runs into.</summary>
public sealed class SwitchCase : Node {

  /// <summary>A branch at the range; the absent label is the default.</summary>
  public SwitchCase(Expression? test, IEnumerable<Node> consequent, Range range)
    : base(range) {
    this.Test = test;
    this.Consequent = new NodeList<Node>(consequent);
    this.AddChild(test);
    this.AddChildren(this.Consequent);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.SwitchCase;

  /// <summary>The value compared, absent for the default.</summary>
  public Expression? Test { get; }

  /// <summary>The statements, falling through to the next branch.</summary>
  public NodeList<Node> Consequent { get; }

}

/// <summary>A run that may fail, its handler and its closing part.</summary>
public sealed class TryStatement : Statement {

  /// <summary>A try at the range, with or without the handler and the finisher.</summary>
  public TryStatement(BlockStatement block, CatchClause? handler, BlockStatement? finalizer, Range range)
    : base(range) {
    this.Block = block;
    this.Handler = handler;
    this.Finalizer = finalizer;
    this.AddChild(block);
    this.AddChild(handler);
    this.AddChild(finalizer);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.TryStatement;

  /// <summary>The guarded run.</summary>
  public BlockStatement Block { get; }

  /// <summary>The handler.</summary>
  public CatchClause? Handler { get; }

  /// <summary>The part that runs either way.</summary>
  public BlockStatement? Finalizer { get; }

}

/// <summary>The handler of a try.</summary>
public sealed class CatchClause : Node {

  /// <summary>A handler at the range, with or without the caught name.</summary>
  public CatchClause(Node? param, BlockStatement body, Range range)
    : base(range) {
    this.Param = param;
    this.Body = body;
    this.AddChild(param);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.CatchClause;

  /// <summary>The caught value's place.</summary>
  public Node? Param { get; }

  /// <summary>The handling.</summary>
  public BlockStatement Body { get; }

}

/// <summary>A statement with a label.</summary>
public sealed class LabeledStatement : Statement {

  /// <summary>A labelled statement at the range.</summary>
  public LabeledStatement(Identifier label, Statement body, Range range)
    : base(range) {
    this.Label = label;
    this.Body = body;
    this.AddChild(label);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.LabeledStatement;

  /// <summary>The label.</summary>
  public Identifier Label { get; }

  /// <summary>The statement.</summary>
  public Statement Body { get; }

}

/// <summary>A run whose free names resolve against one object.</summary>
public sealed class WithStatement : Statement {

  /// <summary>A with at the range.</summary>
  public WithStatement(Expression @object, Statement body, Range range)
    : base(range) {
    this.Object = @object;
    this.Body = body;
    this.AddChild(@object);
    this.AddChild(body);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.WithStatement;

  /// <summary>The object.</summary>
  public Expression Object { get; }

  /// <summary>The statement.</summary>
  public Statement Body { get; }

}
