using System;
using System.Collections.Generic;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>The lexical tokens of JavaScript (ECMA-262 "Lexical goal"), literals in every form of ES2022.</summary>
public enum JsTokenKind {
  EndOfFile,
  Name,
  PrivateName,
  Numeric,
  BigInt,
  String,
  RegularExpression,
  TemplateMid,
  TemplateEnd,

  OpenParen,
  CloseParen,
  OpenBracket,
  CloseBracket,
  OpenBrace,
  CloseBrace,
  Semicolon,
  Comma,
  Period,
  Ellipsis,
  Arrow,
  Colon,
  QuestionDot,
  Question,
  Assign,
  PlusAssign,
  MinusAssign,
  MultiplyAssign,
  DivideAssign,
  RemainderAssign,
  ExponentAssign,
  LeftShiftAssign,
  RightShiftAssign,
  UnsignedRightShiftAssign,
  BitwiseAndAssign,
  BitwiseOrAssign,
  BitwiseXorAssign,
  LogicalAndAssign,
  LogicalOrAssign,
  CoalesceAssign,
  Plus,
  Minus,
  Multiply,
  Divide,
  Remainder,
  Exponent,
  Increment,
  Decrement,
  LeftShift,
  RightShift,
  UnsignedRightShift,
  BitwiseAnd,
  BitwiseOr,
  BitwiseXor,
  BitwiseNot,
  LogicalAnd,
  LogicalOr,
  Coalesce,
  Not,
  Equal,
  NotEqual,
  StrictEqual,
  StrictNotEqual,
  LessThan,
  LessThanOrEqual,
  GreaterThan,
  GreaterThanOrEqual,
}

/// <summary>The spelling of the punctuators and the keyword context of names.</summary>
public static class JsTokens {

  /// <summary>Names that end an expression: after them a <c>/</c> divides, anywhere else it opens a regular expression.</summary>
  private static readonly HashSet<string> _expressionEndingNames = new(StringComparer.Ordinal) {
    "this", "super", "true", "false", "null",
  };

  /// <summary>The reserved words that never end an expression, so a <c>/</c> after one opens a regular expression.</summary>
  private static readonly HashSet<string> _reservedWords = new(StringComparer.Ordinal) {
    "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else",
    "enum", "export", "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new",
    "null", "return", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while",
    "with", "yield",
  };

  /// <summary>Whether a token ends an expression: after it a <c>/</c> divides, before it a <c>/</c> opens a regular expression.</summary>
  /// <remarks>
  /// The set ECMA-262's goal-symbol directions imply, with every closing brace read as an expression's end: a
  /// regular expression that starts a statement right behind a block is not read as one yet, as the oracle does.
  /// </remarks>
  public static bool EndsExpression(JsTokenKind kind, string text) => kind switch {
    JsTokenKind.PrivateName or JsTokenKind.Numeric or JsTokenKind.BigInt or JsTokenKind.String or JsTokenKind.RegularExpression or JsTokenKind.TemplateEnd => true,
    JsTokenKind.Name => !_reservedWords.Contains(text) || _expressionEndingNames.Contains(text),
    JsTokenKind.CloseParen or JsTokenKind.CloseBracket or JsTokenKind.CloseBrace or JsTokenKind.Increment or JsTokenKind.Decrement => true,
    _ => false,
  };

}

/// <summary>
/// A token as the generated parser reads it: its kind, its place, its text - the decoded value of a
/// string, the digits of a number - and the two flags the scanner's context carries: a line break
/// before the token, which is where automatic semicolon insertion may cut, and the close of a
/// template, which is where the template's last part stands.
/// </summary>
internal readonly struct JsParserToken : IToken<JsTokenKind> {

  /// <summary>A token.</summary>
  public JsParserToken(JsTokenKind kind, SourcePosition start, SourcePosition end, string text, bool newlineBefore, bool closed) {
    this.Kind = kind;
    this.Start = start;
    this.End = end;
    this.Text = text;
    this.NewlineBefore = newlineBefore;
    this.Closed = closed;
  }

  /// <inheritdoc/>
  public JsTokenKind Kind { get; }

  /// <inheritdoc/>
  public string Text { get; }

  /// <inheritdoc/>
  public SourcePosition Start { get; }

  /// <inheritdoc/>
  public SourcePosition End { get; }

  /// <summary>Whether a line break stands before the token.</summary>
  public bool NewlineBefore { get; }

  /// <summary>Whether a template part is closed by a backtick rather than by an interpolation.</summary>
  public bool Closed { get; }

}
