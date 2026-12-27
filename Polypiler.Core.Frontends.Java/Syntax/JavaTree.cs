using System;
using System.Collections.Generic;
using System.Text;

namespace Polypiler.Core.Frontends.Java.Syntax;

/// <summary>
/// What a node of the syntax tree is. The parse layer gives one uniform tree (<see cref="JavaNode"/>)
/// of these kinds; the lowering of the frontend issues reads it into the IR.
/// </summary>
public enum JavaKind {

  /// <summary>The file: the package, the imports and the declarations.</summary>
  CompilationUnit,
  /// <summary><c>package</c> and its annotations; the text is the name.</summary>
  Package,
  /// <summary><c>import</c>; the text is the name, with <c>.*</c> for an import on demand and <c>static </c> before a static one.</summary>
  Import,
  /// <summary>A modifier keyword; the text is the keyword, <c>non-sealed</c> as one.</summary>
  Modifier,
  /// <summary>An annotation; the text is its name, the children its elements.</summary>
  Annotation,
  /// <summary>An element of an annotation, <c>name = value</c>; the text is the name.</summary>
  ElementValuePair,
  /// <summary>The braces of an element value, <c>{a, b}</c>.</summary>
  ElementValueArray,
  /// <summary>A class; the text is its name.</summary>
  Class,
  /// <summary>An interface; the text is its name.</summary>
  Interface,
  /// <summary>An enum; the text is its name.</summary>
  Enum,
  /// <summary>A record; the text is its name.</summary>
  Record,
  /// <summary>An annotation interface, <c>@interface</c>; the text is its name.</summary>
  AnnotationType,
  /// <summary>A constant of an enum; the text is its name, the children its arguments and body.</summary>
  EnumConstant,
  /// <summary>A component of a record header; the text is its name.</summary>
  RecordComponent,
  /// <summary>The modifiers and annotations of a declaration.</summary>
  Modifiers,
  /// <summary>A type parameter; the text is its name, the children its bounds.</summary>
  TypeParameter,
  /// <summary>The type parameters of a declaration.</summary>
  TypeParameters,
  /// <summary>The <c>extends</c> clause.</summary>
  Extends,
  /// <summary>The <c>implements</c> clause.</summary>
  Implements,
  /// <summary>The <c>permits</c> clause.</summary>
  Permits,
  /// <summary>The <c>throws</c> clause.</summary>
  Throws,
  /// <summary>The members of a type.</summary>
  Body,
  /// <summary>A field declaration: modifiers, type and its variables.</summary>
  Field,
  /// <summary>One variable of a declaration; the text is its name, <c>[]</c> appended per dimension after it.</summary>
  Variable,
  /// <summary>A method; the text is its name.</summary>
  Method,
  /// <summary>A constructor; the text is its name.</summary>
  Constructor,
  /// <summary>The compact constructor of a record; the text is its name.</summary>
  CompactConstructor,
  /// <summary>An initializer block; the text is <c>static</c> for a static one.</summary>
  Initializer,
  /// <summary>A formal parameter; the text is its name, <c>...</c> before it for a variable arity one.</summary>
  Parameter,
  /// <summary>The parameters of a method, constructor or lambda.</summary>
  Parameters,
  /// <summary>The default value of an element of an annotation interface.</summary>
  DefaultValue,
  /// <summary>A primitive type or <c>void</c>; the text is the keyword.</summary>
  PrimitiveType,
  /// <summary>A class or interface type; the text is its dotted name, the children its type arguments.</summary>
  ClassType,
  /// <summary>The type arguments of a type, a call or a creation; none for the diamond.</summary>
  TypeArguments,
  /// <summary>A wildcard; the text is <c>?</c>, <c>? extends</c> or <c>? super</c>, the child its bound.</summary>
  Wildcard,
  /// <summary>An array type; the child is its element type.</summary>
  ArrayType,
  /// <summary>An intersection of types, as a cast or a bound reads them.</summary>
  IntersectionType,
  /// <summary>A block.</summary>
  Block,
  /// <summary>A local variable declaration.</summary>
  LocalVariable,
  /// <summary>The empty statement.</summary>
  Empty,
  /// <summary><c>if</c>.</summary>
  If,
  /// <summary><c>while</c>.</summary>
  While,
  /// <summary><c>do</c> … <c>while</c>.</summary>
  DoWhile,
  /// <summary>The basic <c>for</c>: its initializers, condition, updates and body.</summary>
  For,
  /// <summary>The enhanced <c>for</c>: the variable, the expression and the body.</summary>
  ForEach,
  /// <summary>The parts of a basic <c>for</c>: initializers or updates.</summary>
  ForPart,
  /// <summary>A labelled statement; the text is the label.</summary>
  Labeled,
  /// <summary><c>break</c>; the text is its label.</summary>
  Break,
  /// <summary><c>continue</c>; the text is its label.</summary>
  Continue,
  /// <summary><c>return</c>.</summary>
  Return,
  /// <summary><c>throw</c>.</summary>
  Throw,
  /// <summary><c>yield</c>.</summary>
  Yield,
  /// <summary><c>synchronized</c>.</summary>
  Synchronized,
  /// <summary><c>try</c>: its resources, block, catches and finally.</summary>
  Try,
  /// <summary>The resources of a <c>try</c>.</summary>
  Resources,
  /// <summary>A <c>catch</c> clause: the parameter, its types and the block.</summary>
  Catch,
  /// <summary>A <c>finally</c> clause.</summary>
  Finally,
  /// <summary><c>assert</c>.</summary>
  Assert,
  /// <summary>An expression statement.</summary>
  ExpressionStatement,
  /// <summary>A <c>switch</c> statement.</summary>
  Switch,
  /// <summary>A <c>switch</c> expression.</summary>
  SwitchExpression,
  /// <summary>A group or rule of a switch block; the text is <c>:</c> or <c>-&gt;</c>.</summary>
  Case,
  /// <summary>The labels of a case.</summary>
  Labels,
  /// <summary>The label <c>default</c>.</summary>
  Default,
  /// <summary>The guard of a pattern label, <c>when</c>.</summary>
  Guard,
  /// <summary>A name; the text is the identifier.</summary>
  Name,
  /// <summary>A literal; the text is as written.</summary>
  Literal,
  /// <summary>An assignment; the text is the operator.</summary>
  Assignment,
  /// <summary><c>?:</c>.</summary>
  Conditional,
  /// <summary>A binary operator; the text is the operator.</summary>
  Binary,
  /// <summary>A prefix operator; the text is the operator.</summary>
  Unary,
  /// <summary>A postfix <c>++</c> or <c>--</c>; the text is the operator.</summary>
  Postfix,
  /// <summary>A cast: the type and the operand.</summary>
  Cast,
  /// <summary><c>instanceof</c> with a type or a pattern.</summary>
  InstanceOf,
  /// <summary>A type pattern; the text is the name it binds.</summary>
  TypePattern,
  /// <summary>A record pattern: the type and the component patterns.</summary>
  RecordPattern,
  /// <summary>A lambda: its parameters and its body.</summary>
  Lambda,
  /// <summary>A method reference; the text is the method's name or <c>new</c>.</summary>
  MethodReference,
  /// <summary>A field access; the text is the field's name.</summary>
  FieldAccess,
  /// <summary>A method call; the text is the method's name.</summary>
  MethodCall,
  /// <summary>An array access.</summary>
  ArrayAccess,
  /// <summary>A class instance creation: the type, the arguments, and the body of an anonymous class.</summary>
  NewClass,
  /// <summary>An array creation: the element type, the dimensions, and the initializer.</summary>
  NewArray,
  /// <summary>An array initializer.</summary>
  ArrayInitializer,
  /// <summary>A dimension of an array creation without its expression, <c>[]</c>.</summary>
  Dimension,
  /// <summary>A class literal, <c>T.class</c>.</summary>
  ClassLiteral,
  /// <summary><c>this</c>; a child qualifies it.</summary>
  This,
  /// <summary><c>super</c>; a child qualifies it.</summary>
  Super,
  /// <summary>A parenthesized expression.</summary>
  Parenthesized,
  /// <summary>The arguments of a call or creation.</summary>
  Arguments

}

/// <summary>
/// A node of the syntax tree: its kind, where javac would point at it - the operator of a binary
/// expression, an assignment, a conditional or an <c>instanceof</c>, the first token of anything else -
/// its text, and its children.
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="At">Where it is.</param>
/// <param name="Text">The text the kind gives it, or <see langword="null"/>.</param>
/// <param name="Children">The children, in source order.</param>
public sealed record JavaNode(JavaKind Kind, JavaPosition At, string? Text, IReadOnlyList<JavaNode> Children) {

  /// <summary>The tree as text, a node per line indented by its depth: <c>(Kind line:column "text"</c>, its children, <c>)</c>.</summary>
  /// <returns>The text.</returns>
  public string Print() {
    var builder = new StringBuilder();
    this.Print(builder, 0);
    return builder.ToString();
  }

  private void Print(StringBuilder builder, int depth) {
    builder.Append(' ', depth * 2).Append('(').Append(this.Kind).Append(' ').Append(this.At);
    if (this.Text is not null)
      builder.Append(' ').Append(Quote(this.Text));

    if (this.Children.Count == 0) {
      builder.Append(")\n");
      return;
    }

    builder.Append('\n');
    foreach (var child in this.Children)
      child.Print(builder, depth + 1);

    builder.Append(' ', depth * 2).Append(")\n");
  }

  /// <summary>A text in double quotes, with a backslash before a quote and a backslash, and line breaks, tabs and control characters escaped.</summary>
  private static string Quote(string text) {
    var builder = new StringBuilder("\"");
    foreach (var character in text)
      builder.Append(character switch {
        '"' => "\\\"",
        '\\' => "\\\\",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        < ' ' or (>= '\u007f' and <= '\u009f') => $"\\u{(int)character:x4}",
        _ => character.ToString()
      });

    return builder.Append('"').ToString();
  }

}
