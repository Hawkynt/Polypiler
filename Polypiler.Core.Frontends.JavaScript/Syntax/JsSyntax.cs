using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>The kind of a node - the name the golden trees print as their header.</summary>
public enum NodeType {
  Unknown,
  AccessorProperty,
  ArrayExpression,
  ArrayPattern,
  ArrowFunctionExpression,
  AssignmentExpression,
  AssignmentPattern,
  AwaitExpression,
  BinaryExpression,
  BlockStatement,
  BreakStatement,
  CallExpression,
  CatchClause,
  ChainExpression,
  ClassBody,
  ClassDeclaration,
  ClassExpression,
  ConditionalExpression,
  ContinueStatement,
  DebuggerStatement,
  Decorator,
  DoWhileStatement,
  EmptyStatement,
  ExportAllDeclaration,
  ExportDefaultDeclaration,
  ExportNamedDeclaration,
  ExportSpecifier,
  ExpressionStatement,
  ForInStatement,
  ForOfStatement,
  ForStatement,
  FunctionDeclaration,
  FunctionExpression,
  Identifier,
  IfStatement,
  ImportDeclaration,
  ImportDefaultSpecifier,
  ImportExpression,
  ImportNamespaceSpecifier,
  ImportSpecifier,
  LabeledStatement,
  Literal,
  LogicalExpression,
  MemberExpression,
  MetaProperty,
  MethodDefinition,
  NewExpression,
  ObjectExpression,
  ObjectPattern,
  PrivateIdentifier,
  Program,
  Property,
  PropertyDefinition,
  RestElement,
  ReturnStatement,
  SequenceExpression,
  SpreadElement,
  StaticBlock,
  StringLiteral,
  Super,
  SwitchCase,
  SwitchStatement,
  TaggedTemplateExpression,
  TemplateElement,
  TemplateLiteral,
  ThisExpression,
  ThrowStatement,
  TryStatement,
  UnaryExpression,
  UpdateExpression,
  VariableDeclaration,
  VariableDeclarator,
  WhileStatement,
  WithStatement,
  YieldExpression,
}

/// <summary>The operator of a binary, logical, unary, update or assignment expression.</summary>
public enum Operator {
  Unknown,
  Assignment,
  NullishCoalescingAssignment,
  LogicalOrAssignment,
  LogicalAndAssignment,
  BitwiseOrAssignment,
  BitwiseXorAssignment,
  BitwiseAndAssignment,
  LeftShiftAssignment,
  RightShiftAssignment,
  UnsignedRightShiftAssignment,
  AdditionAssignment,
  SubtractionAssignment,
  MultiplicationAssignment,
  DivisionAssignment,
  RemainderAssignment,
  ExponentiationAssignment,
  NullishCoalescing,
  LogicalOr,
  LogicalAnd,
  BitwiseOr,
  BitwiseXor,
  BitwiseAnd,
  Equality,
  Inequality,
  StrictEquality,
  StrictInequality,
  LessThan,
  LessThanOrEqual,
  GreaterThan,
  GreaterThanOrEqual,
  In,
  InstanceOf,
  LeftShift,
  RightShift,
  UnsignedRightShift,
  Addition,
  Subtraction,
  Multiplication,
  Division,
  Remainder,
  Exponentiation,
  Increment,
  Decrement,
  LogicalNot,
  BitwiseNot,
  UnaryPlus,
  UnaryNegation,
  TypeOf,
  Void,
  Delete,
}

/// <summary>The kind of an object-literal or class member.</summary>
public enum PropertyKind {
  Unknown,
  Init,
  Get,
  Set,
  Constructor,
  Method,
  Property,
}

/// <summary>The binding declaration of a <c>var</c>, <c>let</c>, <c>const</c> statement.</summary>
public enum VariableDeclarationKind {
  Unknown,
  Var,
  Let,
  Const,
  Using,
  AwaitUsing,
}

/// <summary>The goal symbol a program was parsed as.</summary>
public enum SourceType {
  Unknown,
  Script,
  Module,
}

/// <summary>The kind of a token - the lexer's alphabet and, for a literal, its spelling class.</summary>
public enum TokenKind {
  Unknown,
  EOF,
  Identifier,
  PrivateIdentifier,
  NullLiteral,
  BooleanLiteral,
  StringLiteral,
  NumericLiteral,
  BigIntLiteral,
  RegExpLiteral,
  Template,
  Illegal,
  SingleLineComment,
  MultiLineComment,
  HashbangComment,
}

/// <summary>A position in the source: a line and a column, both zero-based like the golden prints them.</summary>
public readonly struct Position {

  /// <summary>The line.</summary>
  public int Line { get; }

  /// <summary>The column on the line.</summary>
  public int Column { get; }

  /// <summary>A position.</summary>
  public Position(int line, int column) {
    this.Line = line;
    this.Column = column;
  }

  /// <summary>The text <c>line,column</c>.</summary>
  public override string ToString()
    => string.Concat(this.Line.ToString(CultureInfo.InvariantCulture), ",", this.Column.ToString(CultureInfo.InvariantCulture));

}

/// <summary>The interval of a node in the source, in lines and columns.</summary>
public readonly struct SourceLocation {

  /// <summary>The start.</summary>
  public Position Start { get; }

  /// <summary>The end.</summary>
  public Position End { get; }

  /// <summary>A location.</summary>
  public SourceLocation(Position start, Position end) {
    this.Start = start;
    this.End = end;
  }

  /// <summary>
  /// The interval text exactly as the sealed goldens hold it: both coordinates on both sides when the
  /// interval spans lines and the columns differ, dropping the repeated column when they agree, the
  /// single line when it does not span.
  /// </summary>
  public override string ToString() {
    string Format(string text) => "[" + text + ")";
    if (this.Start.Line != this.End.Line)
      return this.Start.Column != this.End.Column
        ? Format($"{this.Start.Line},{this.Start.Column}..{this.End.Line},{this.End.Column}")
        : Format($"{this.Start.Line}..{this.End.Line},{this.Start.Column}");

    return this.Start.Column != this.End.Column
      ? Format($"{this.Start.Line},{this.Start.Column}..{this.End.Column}")
      : Format($"{this.Start.Line},{this.Start.Column}");
  }

}

/// <summary>The interval of a node in the source, in characters.</summary>
public readonly struct Range {

  /// <summary>The first character.</summary>
  public int Start { get; }

  /// <summary>One past the last character.</summary>
  public int End { get; }

  /// <summary>A range.</summary>
  public Range(int start, int end) {
    this.Start = start;
    this.End = end;
  }

}

/// <summary>The ordered children of a node, in document order.</summary>
public sealed class NodeList<T> : IReadOnlyList<T> {

  private readonly List<T> _items;

  /// <summary>An empty list.</summary>
  public NodeList() => _items = new List<T>();

  /// <summary>A list of the items.</summary>
  public NodeList(IEnumerable<T> items) => _items = new List<T>(items);

  /// <summary>The item at the index.</summary>
  public T this[int index] => _items[index];

  /// <summary>How many items.</summary>
  public int Count => _items.Count;

  /// <summary>Appends the item.</summary>
  public void Add(T item) => _items.Add(item);

  /// <summary>The items in order.</summary>
  public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

  IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

}

/// <summary>Anything a parsed program holds: a kind, a place, and children in document order.</summary>
public abstract class Node {

  private readonly NodeList<Node> _children = new();

  /// <summary>A node at the range.</summary>
  protected Node(Range range) => this.Range = range;

  /// <summary>The kind of the node.</summary>
  public abstract NodeType Type { get; }

  /// <summary>The interval of the source the node was read from.</summary>
  public Range Range { get; internal set; }

  /// <summary>Whether parentheses stood around the expression - the one place a coalesce may sit under <c>||</c> or <c>&&</c>.</summary>
  internal bool Parenthesized { get; set; }

  /// <summary>Where the outermost of those parentheses opens.</summary>
  internal int ParenthesizedAt { get; set; }

  /// <summary>The first character of the node.</summary>
  public int Start => this.Range.Start;

  /// <summary>One past the last character of the node.</summary>
  public int End => this.Range.End;

  /// <summary>The interval of the node in lines and columns.</summary>
  public SourceLocation Location { get; set; }

  /// <summary>The children in document order.</summary>
  public NodeList<Node> ChildNodes => _children;

  /// <summary>Anything the pass over the tree hangs on the node.</summary>
  public object? UserData { get; set; }

  /// <summary>Appends the child, dropping it when absent.</summary>
  protected void AddChild(Node? child) {
    if (child is not null)
      _children.Add(child);
  }

  /// <summary>Appends the children, dropping the absent ones.</summary>
  protected void AddChildren(IEnumerable<Node?> children) {
    foreach (var child in children)
      this.AddChild(child);
  }

}

/// <summary>A node that produces a value.</summary>
public abstract class Expression : Node {

  /// <summary>An expression at the range.</summary>
  protected Expression(Range range)
    : base(range) {
  }

}

/// <summary>A node that is executed.</summary>
public abstract class Statement : Node {

  /// <summary>A statement at the range.</summary>
  protected Statement(Range range)
    : base(range) {
  }

  /// <summary>The labels attached to the statement, innermost first.</summary>
  public NodeList<Identifier>? LabelSet { get; set; }

}

/// <summary>A function - a name, parameters and a body, be it declared, expressed or a class member.</summary>
public interface IFunction {

  /// <summary>The name, absent for an anonymous expression.</summary>
  Identifier? Id { get; }

  /// <summary>The parameters.</summary>
  NodeList<Node> Params { get; }

  /// <summary>The body: a block, or the single expression of an arrow.</summary>
  Node Body { get; }

  /// <summary>Whether the function is async.</summary>
  bool Async { get; }

  /// <summary>Whether the function is a generator.</summary>
  bool Generator { get; }

}
