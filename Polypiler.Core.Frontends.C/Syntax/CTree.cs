using System;
using System.Collections.Generic;
using System.Text;

namespace Polypiler.Core.Frontends.C.Syntax;

/// <summary>
/// What a node of the syntax tree is. The parse layer gives one uniform tree (<see cref="CNode"/>)
/// of these kinds, close to the productions of ISO/IEC 9899:2018 §6.5 to §6.9; the lowering of the
/// FE-C issues reads it into the IR.
/// </summary>
public enum CKind {

  /// <summary>The file: its external declarations.</summary>
  TranslationUnit,
  /// <summary>A declaration: its specifiers and its declarators, each with its initializer.</summary>
  Declaration,
  /// <summary>A function definition: its specifiers, its declarator and its body.</summary>
  FunctionDefinition,
  /// <summary><c>_Static_assert</c>: the condition and the message.</summary>
  StaticAssert,
  /// <summary>A <c>;</c> where a declaration or a statement may stand.</summary>
  Empty,
  /// <summary>The declaration specifiers, or the specifiers and qualifiers of a type name.</summary>
  Specifiers,
  /// <summary>A storage-class specifier; the text is the keyword.</summary>
  StorageClass,
  /// <summary>A type specifier keyword; the text is the keyword.</summary>
  TypeSpecifier,
  /// <summary>A typedef name used as a type; the text is the name.</summary>
  TypedefName,
  /// <summary>A type qualifier; the text is the keyword.</summary>
  Qualifier,
  /// <summary>A function specifier; the text is the keyword.</summary>
  FunctionSpecifier,
  /// <summary><c>_Alignas</c> of a type or an expression.</summary>
  Alignas,
  /// <summary><c>_Atomic(</c>type<c>)</c>.</summary>
  Atomic,
  /// <summary>A structure specifier; the text is the tag, the children its members.</summary>
  Struct,
  /// <summary>A union specifier; the text is the tag, the children its members.</summary>
  Union,
  /// <summary>An enumeration specifier; the text is the tag, the children its enumerators.</summary>
  Enum,
  /// <summary>A member declaration of a structure or union: its specifiers and declarators.</summary>
  Member,
  /// <summary>A bit-field: the declarator, if any, and the width.</summary>
  BitField,
  /// <summary>An enumerator; the text is its name, the child its value.</summary>
  Enumerator,
  /// <summary>A declarator with its initializer.</summary>
  InitDeclarator,
  /// <summary>A declarator: its pointers, its name or nested declarator, and its suffixes; without a name, an abstract one.</summary>
  Declarator,
  /// <summary>The identifier a declarator declares; the text is the name.</summary>
  Name,
  /// <summary>A parenthesized declarator.</summary>
  Nested,
  /// <summary>A <c>*</c> with its qualifiers.</summary>
  Pointer,
  /// <summary>An array suffix: <c>static</c>, the qualifiers and the size, <c>*</c> for a variable length of unspecified size.</summary>
  Array,
  /// <summary>A function suffix: its parameters, none for <c>()</c>.</summary>
  Function,
  /// <summary>A parameter declaration: its specifiers and its declarator.</summary>
  Parameter,
  /// <summary>The <c>...</c> of a variadic function.</summary>
  Ellipsis,
  /// <summary>A type name: specifiers and qualifiers, and an abstract declarator.</summary>
  TypeName,
  /// <summary>A braced initializer list.</summary>
  InitializerList,
  /// <summary>A designated initializer: the designators, then the value.</summary>
  Designation,
  /// <summary><c>.member</c>; the text is the name.</summary>
  MemberDesignator,
  /// <summary><c>[index]</c>.</summary>
  IndexDesignator,
  /// <summary>A compound statement.</summary>
  Compound,
  /// <summary>An expression statement.</summary>
  ExpressionStatement,
  /// <summary><c>if</c>: the condition, the statement and the <c>else</c> statement.</summary>
  If,
  /// <summary><c>switch</c>.</summary>
  Switch,
  /// <summary><c>case</c>: the value and the statement.</summary>
  Case,
  /// <summary><c>default</c>: the statement.</summary>
  Default,
  /// <summary><c>while</c>.</summary>
  While,
  /// <summary><c>do</c> … <c>while</c>: the statement and the condition.</summary>
  Do,
  /// <summary><c>for</c>: the initialization, the condition, the step - each an <see cref="Empty"/> where it is left out - and the statement.</summary>
  For,
  /// <summary><c>goto</c>; the text is the label.</summary>
  Goto,
  /// <summary><c>continue</c>.</summary>
  Continue,
  /// <summary><c>break</c>.</summary>
  Break,
  /// <summary><c>return</c> and its value.</summary>
  Return,
  /// <summary>A labeled statement; the text is the label.</summary>
  Label,
  /// <summary>The comma operator; at the comma.</summary>
  Comma,
  /// <summary>An assignment; the text is the operator, at the operator.</summary>
  Assignment,
  /// <summary>The conditional operator, at the <c>?</c>.</summary>
  Conditional,
  /// <summary>A binary operator; the text is the operator, at the operator.</summary>
  Binary,
  /// <summary>A prefix operator; the text is the operator.</summary>
  Unary,
  /// <summary>A postfix <c>++</c> or <c>--</c>; the text is the operator, at the operator.</summary>
  Postfix,
  /// <summary>A cast: the type name and the operand.</summary>
  Cast,
  /// <summary><c>sizeof</c> of an expression.</summary>
  SizeofExpression,
  /// <summary><c>sizeof</c> of a type name.</summary>
  SizeofType,
  /// <summary><c>_Alignof</c> of a type name.</summary>
  Alignof,
  /// <summary>A call: the function, then the arguments; at the parenthesis.</summary>
  Call,
  /// <summary>A subscript: the array and the index; at the bracket.</summary>
  Index,
  /// <summary><c>.</c> or <c>-&gt;</c>; the text is the operator and the member, at the operator.</summary>
  MemberAccess,
  /// <summary>A compound literal: the type name and the initializer list.</summary>
  CompoundLiteral,
  /// <summary><c>_Generic</c>: the controlling expression and the associations.</summary>
  Generic,
  /// <summary>A generic association: the type name, none for <c>default</c>, and the expression.</summary>
  Association,
  /// <summary><c>va_arg</c> of <c>&lt;stdarg.h&gt;</c>: the list and the type name.</summary>
  VaArg,
  /// <summary><c>offsetof</c> of <c>&lt;stddef.h&gt;</c>: the type name, then the designators of the member.</summary>
  Offsetof,
  /// <summary>An identifier in an expression; the text is the name.</summary>
  Identifier,
  /// <summary>An integer constant, or <c>true</c> and <c>false</c> of <c>&lt;stdbool.h&gt;</c>; the text as written.</summary>
  Integer,
  /// <summary>A floating constant; the text as written.</summary>
  Floating,
  /// <summary>A character constant; the text as written.</summary>
  Character,
  /// <summary>A string literal, its pieces concatenated; the text is their spellings joined by a space.</summary>
  String,
  /// <summary>A parenthesized expression.</summary>
  Parenthesized

}

/// <summary>
/// A node of the syntax tree: its kind, where clang would point at it - the operator of a binary
/// expression, an assignment, a conditional, a call, a subscript or a member access, the first token
/// of anything else - its text, and its children.
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="At">Where it is.</param>
/// <param name="Text">The text the kind gives it, or <see langword="null"/>.</param>
/// <param name="Children">The children, in source order.</param>
public sealed record CNode(CKind Kind, CPosition At, string? Text, IReadOnlyList<CNode> Children) {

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
