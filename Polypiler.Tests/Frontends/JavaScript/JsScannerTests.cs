using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript.Syntax;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>The scanner of the JavaScript frontend: every token of the lexical goal, the context that reads a <c>/</c> right, the parts of a template, and where automatic semicolon insertion may cut.</summary>
[TestFixture]
public sealed class JsScannerTests {

  private static List<JsParserToken> Tokens(string text) {
    var scanner = new JsScanner(new JsSource(text));
    var tokens = new List<JsParserToken>();
    for (var token = scanner.Next(); token.Kind != JsTokenKind.EndOfFile; token = scanner.Next())
      tokens.Add(token);

    return tokens;
  }

  private static (JsTokenKind Kind, string Text)[] Shape(string text)
    => Tokens(text).Select(token => (token.Kind, token.Text)).ToArray();

  private static string Error(string text) {
    var scanner = new JsScanner(new JsSource(text));
    var exception = Assert.Throws<JsSyntaxException>(() => {
      while (scanner.Next().Kind != JsTokenKind.EndOfFile) { }
    });
    return exception!.Message;
  }

  [Test]
  public void EveryPunctuator_IsItsOwnToken() {
    var operators = new[] {
      "(", ")", "[", "]", "{", "}", ";", ",", "...", ".", "=>", ":", "?.", "?", "=", "+=", "-=", "*=", "/=", "%=", "**=", "<<=", ">>=",
      ">>>=", "&=", "|=", "^=", "&&=", "||=", "??=", "+", "-", "*", "/", "%", "**", "++", "--", "<<", ">>", ">>>", "&", "|", "^", "~",
      "&&", "||", "??", "!", "==", "!=", "===", "!==", "<", "<=", ">", ">=",
    };
    var kinds = new[] {
      JsTokenKind.OpenParen, JsTokenKind.CloseParen, JsTokenKind.OpenBracket, JsTokenKind.CloseBracket, JsTokenKind.OpenBrace,
      JsTokenKind.CloseBrace, JsTokenKind.Semicolon, JsTokenKind.Comma, JsTokenKind.Ellipsis, JsTokenKind.Period, JsTokenKind.Arrow,
      JsTokenKind.Colon, JsTokenKind.QuestionDot, JsTokenKind.Question, JsTokenKind.Assign, JsTokenKind.PlusAssign,
      JsTokenKind.MinusAssign, JsTokenKind.MultiplyAssign, JsTokenKind.DivideAssign, JsTokenKind.RemainderAssign,
      JsTokenKind.ExponentAssign, JsTokenKind.LeftShiftAssign, JsTokenKind.RightShiftAssign, JsTokenKind.UnsignedRightShiftAssign,
      JsTokenKind.BitwiseAndAssign, JsTokenKind.BitwiseOrAssign, JsTokenKind.BitwiseXorAssign, JsTokenKind.LogicalAndAssign,
      JsTokenKind.LogicalOrAssign, JsTokenKind.CoalesceAssign, JsTokenKind.Plus, JsTokenKind.Minus, JsTokenKind.Multiply,
      JsTokenKind.Divide, JsTokenKind.Remainder, JsTokenKind.Exponent, JsTokenKind.Increment, JsTokenKind.Decrement,
      JsTokenKind.LeftShift, JsTokenKind.RightShift, JsTokenKind.UnsignedRightShift, JsTokenKind.BitwiseAnd, JsTokenKind.BitwiseOr,
      JsTokenKind.BitwiseXor, JsTokenKind.BitwiseNot, JsTokenKind.LogicalAnd, JsTokenKind.LogicalOr, JsTokenKind.Coalesce,
      JsTokenKind.Not, JsTokenKind.Equal, JsTokenKind.NotEqual, JsTokenKind.StrictEqual, JsTokenKind.StrictNotEqual,
      JsTokenKind.LessThan, JsTokenKind.LessThanOrEqual, JsTokenKind.GreaterThan, JsTokenKind.GreaterThanOrEqual,
    };
    var source = "a " + string.Join(" a ", operators) + " a";
    var tokens = Tokens(source).Where(token => token.Kind != JsTokenKind.Name).ToList();
    Assert.That(tokens.Select(token => token.Kind), Is.EqualTo(kinds));
    Assert.That(tokens.Select(token => token.Text), Is.EqualTo(operators));
  }

  [Test]
  public void Regex_Versus_Division_FollowsThePreviousToken() {
    Assert.That(Shape("1 / 2 / 3"), Is.EqualTo(new[] {
      (JsTokenKind.Numeric, "1"), (JsTokenKind.Divide, "/"), (JsTokenKind.Numeric, "2"), (JsTokenKind.Divide, "/"),
      (JsTokenKind.Numeric, "3"),
    }));
    Assert.That(Shape("x = /ab/g + 1"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "x"), (JsTokenKind.Assign, "="), (JsTokenKind.RegularExpression, "/ab/g"), (JsTokenKind.Plus, "+"),
      (JsTokenKind.Numeric, "1"),
    }));
    Assert.That(Shape("(1) / 2"), Is.EqualTo(new[] {
      (JsTokenKind.OpenParen, "("), (JsTokenKind.Numeric, "1"), (JsTokenKind.CloseParen, ")"), (JsTokenKind.Divide, "/"),
      (JsTokenKind.Numeric, "2"),
    }));
    Assert.That(Shape("typeof /a/.test(y)"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "typeof"), (JsTokenKind.RegularExpression, "/a/"), (JsTokenKind.Period, "."), (JsTokenKind.Name, "test"),
      (JsTokenKind.OpenParen, "("), (JsTokenKind.Name, "y"), (JsTokenKind.CloseParen, ")"),
    }));
    Assert.That(Shape("x++ /y/ z"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "x"), (JsTokenKind.Increment, "++"), (JsTokenKind.Divide, "/"), (JsTokenKind.Name, "y"),
      (JsTokenKind.Divide, "/"), (JsTokenKind.Name, "z"),
    }));
    Assert.That(Shape("x = /[/*]/g"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "x"), (JsTokenKind.Assign, "="), (JsTokenKind.RegularExpression, "/[/*]/g"),
    }));
    Assert.That(Shape("x = /\\/a/g"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "x"), (JsTokenKind.Assign, "="), (JsTokenKind.RegularExpression, "/\\/a/g"),
    }));
  }

  [Test]
  public void Regex_MissingItsClose_IsRefusedAtItsStart()
    => Assert.That(Error("a = /oops\nb"), Is.EqualTo("Invalid regular expression: missing / (1:5)"));

  [Test]
  public void LineBreaks_Where_AutomaticSemicolonInsertion_MayCut_FlagTheTokenBehindThem() {
    Assert.That(Tokens("a\nb")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a\nb")[0].NewlineBefore, Is.False);
    Assert.That(Tokens("a\r\nb")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a" + (char)0x2028 + "b")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a" + (char)0x2029 + "b")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a /* x\ny */ b")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a /* x */ b")[1].NewlineBefore, Is.False);
    Assert.That(Tokens("a // c\nb")[1].NewlineBefore, Is.True);
    Assert.That(Tokens("a b")[1].NewlineBefore, Is.False);
  }

  [Test]
  public void ALineContinuation_InAString_FlagsTheTokenBehindIt() {
    var tokens = Tokens("a = 'x\\\ny' ; b");
    Assert.That(tokens[2].Text, Is.EqualTo("xy"));
    Assert.That(tokens[3].Kind, Is.EqualTo(JsTokenKind.Semicolon));
    Assert.That(tokens[3].NewlineBefore, Is.True);
    Assert.That(tokens[4].NewlineBefore, Is.False);
  }

  [TestCase("0xff", "0xff")]
  [TestCase("0b1_0", "0b1_0")]
  [TestCase("0o17", "0o17")]
  [TestCase("1_000_000", "1_000_000")]
  [TestCase("1.5e-3", "1.5e-3")]
  [TestCase("1e+3", "1e+3")]
  [TestCase("1.", "1.")]
  [TestCase(".5", ".5")]
  [TestCase("0", "0")]
  public void EveryNumberForm_IsOneToken(string text, string expected) {
    var tokens = Shape(text);
    Assert.That(tokens, Is.EqualTo(new[] { (JsTokenKind.Numeric, expected) }));
  }

  [TestCase("10n", "10n")]
  [TestCase("0xFFn", "0xFFn")]
  public void ABigInt_IsOneTokenOfItsOwnKind(string text, string expected)
    => Assert.That(Shape(text), Is.EqualTo(new[] { (JsTokenKind.BigInt, expected) }));

  [TestCase("'a\\nb'", "a\nb")]
  [TestCase("'a\\t'", "a\t")]
  [TestCase("'\\r\\b\\f\\v'", "\r\b\f\v")]
  [TestCase("\"q\\\"\"", "q\"")]
  [TestCase("'\\x41'", "A")]
  [TestCase("'\\u0041'", "A")]
  [TestCase("'\\0'", "\0")]
  [TestCase("'\\13'", "\v")]
  [TestCase("'\\41'", "!")]
  [TestCase("'a\\\nb'", "ab")]
  [TestCase("'\\a'", "a")]
  [TestCase("''", "")]
  public void StringEscapes_Decode(string text, string expected)
    => Assert.That(Shape(text), Is.EqualTo(new[] { (JsTokenKind.String, expected) }));

  [Test]
  public void AnUnterminatedString_IsRefusedWhereTheOracleRefusesIt() {
    // The oracle refuses both ways of leaving a quote open - at the end of input and across a line -
    // and names the opening quote in the position it reports.
    Assert.That(Error("'ab"), Is.EqualTo("Invalid or unexpected token (1:1)"));
    Assert.That(Error("'ab\nc"), Is.EqualTo("Invalid or unexpected token (1:1)"));
    Assert.That(Error("var a = 'ab\n"), Is.EqualTo("Invalid or unexpected token (1:9)"));
    Assert.That(Error("var a = \"ab"), Is.EqualTo("Invalid or unexpected token (1:9)"));
    Assert.That(Shape("'ab' + 'cd'"), Is.EqualTo(new[] {
      (JsTokenKind.String, "ab"), (JsTokenKind.Plus, "+"), (JsTokenKind.String, "cd"),
    }));
  }

  [Test]
  public void ATemplate_SplitsIntoItsPartsAroundTheInterpolations() {
    Assert.That(Shape("`a${b}c`"), Is.EqualTo(new[] {
      (JsTokenKind.TemplateMid, "a"), (JsTokenKind.Name, "b"), (JsTokenKind.CloseBrace, "}"), (JsTokenKind.TemplateEnd, "c"),
    }));
    Assert.That(Tokens("`a${b}c`")[0].Closed, Is.False);
    Assert.That(Tokens("`a${b}c`")[3].Closed, Is.True);
    var only = Tokens("``");
    Assert.That(only.Select(token => (token.Kind, token.Text)), Is.EqualTo(new[] { (JsTokenKind.TemplateEnd, "") }));
    Assert.That(only[0].Closed, Is.True);
    Assert.That(Shape("`x${ {k:1} }y`"), Is.EqualTo(new[] {
      (JsTokenKind.TemplateMid, "x"), (JsTokenKind.OpenBrace, "{"), (JsTokenKind.Name, "k"), (JsTokenKind.Colon, ":"),
      (JsTokenKind.Numeric, "1"), (JsTokenKind.CloseBrace, "}"), (JsTokenKind.CloseBrace, "}"), (JsTokenKind.TemplateEnd, "y"),
    }));
    Assert.That(Shape("`a${`b${c}`}d`"), Is.EqualTo(new[] {
      (JsTokenKind.TemplateMid, "a"), (JsTokenKind.TemplateMid, "b"), (JsTokenKind.Name, "c"), (JsTokenKind.CloseBrace, "}"),
      (JsTokenKind.TemplateEnd, ""), (JsTokenKind.CloseBrace, "}"), (JsTokenKind.TemplateEnd, "d"),
    }));
  }

  [Test]
  public void ATemplateKeepsItsTextVerbatim() {
    Assert.That(Tokens("`a\nb`")[0].Text, Is.EqualTo("a\nb"));
    Assert.That(Tokens("`a\r\nb`")[0].Text, Is.EqualTo("a\r\nb"));
    Assert.That(Tokens("`\\n`")[0].Text, Is.EqualTo("\\n"));
    Assert.That(Tokens("`a\nb` + c")[1].NewlineBefore, Is.False);
  }

  [Test]
  public void AnUnterminatedTemplate_EndsTheInputLikeTheOracle() {
    Assert.That(Error("`abc"), Is.EqualTo("Unexpected end of input (1:5)"));
    Assert.That(Error("`a${b}c"), Is.EqualTo("Unexpected end of input (1:8)"));
    Assert.That(Shape("`a${b"), Is.EqualTo(new[] { (JsTokenKind.TemplateMid, "a"), (JsTokenKind.Name, "b") }));
  }

  [Test]
  public void IdentifierEscapes_DecodeIntoTheName() {
    Assert.That(Shape("var \\u0069d"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "var"), (JsTokenKind.Name, "id"),
    }));
    Assert.That(Shape("\\u{41}\\u0042"), Is.EqualTo(new[] { (JsTokenKind.Name, "AB") }));
    Assert.That(Shape("\\x41"), Is.EqualTo(new[] { (JsTokenKind.Name, "A") }));
    Assert.That(Tokens("\\u{1F600}x")[0].Text, Is.EqualTo(char.ConvertFromUtf32(0x1F600) + "x"));
    Assert.That(Shape("$_x9"), Is.EqualTo(new[] { (JsTokenKind.Name, "$_x9") }));
  }

  [Test]
  public void APrivateName_IsItsOwnKind()
    => Assert.That(Shape("this.#x"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "this"), (JsTokenKind.Period, "."), (JsTokenKind.PrivateName, "x"),
    }));

  [Test]
  public void AnIllegalToken_IsRefusedWhereTheOracleRefusesIt() {
    Assert.That(Error("@"), Is.EqualTo("Invalid or unexpected token (1:1)"));
    Assert.That(Error("#"), Is.EqualTo("Invalid or unexpected token (1:1)"));
    Assert.That(Error("/* x"), Is.EqualTo("Invalid or unexpected token (1:1)"));
    Assert.That(Error("\\u12 x"), Does.StartWith("Invalid escape sequence"));
    Assert.That(Error("\\u{110000}x"), Does.StartWith("Code point out of bounds"));
  }

  [Test]
  public void TheGuards_BeforeAQuestionMarkAndAfterAnEqual_ReadTheLongestToken() {
    Assert.That(Shape("a ?.5"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "a"), (JsTokenKind.Question, "?"), (JsTokenKind.Numeric, ".5"),
    }));
    Assert.That(Shape("a?.b"), Is.EqualTo(new[] {
      (JsTokenKind.Name, "a"), (JsTokenKind.QuestionDot, "?."), (JsTokenKind.Name, "b"),
    }));
    Assert.That(Shape("a ??= b")[1].Kind, Is.EqualTo(JsTokenKind.CoalesceAssign));
    Assert.That(Shape("a ?? b")[1].Kind, Is.EqualTo(JsTokenKind.Coalesce));
    Assert.That(Shape("a >>>= b")[1].Kind, Is.EqualTo(JsTokenKind.UnsignedRightShiftAssign));
    Assert.That(Shape("a >>> b")[1].Kind, Is.EqualTo(JsTokenKind.UnsignedRightShift));
    Assert.That(Shape("a >>= b")[1].Kind, Is.EqualTo(JsTokenKind.RightShiftAssign));
    Assert.That(Shape("x => y")[1].Kind, Is.EqualTo(JsTokenKind.Arrow));
    Assert.That(Shape("...a")[0].Kind, Is.EqualTo(JsTokenKind.Ellipsis));
  }

  [Test]
  public void Positions_CountLinesAndColumnsOfEveryToken() {
    var tokens = Tokens("var x\n  = 1");
    Assert.That(tokens[0].Start.Line, Is.EqualTo(1));
    Assert.That(tokens[0].Start.Column, Is.EqualTo(0));
    Assert.That(tokens[1].Start.Column, Is.EqualTo(4));
    Assert.That(tokens[1].End.Column, Is.EqualTo(5));
    Assert.That(tokens[3].Start.Line, Is.EqualTo(2));
    Assert.That(tokens[3].Start.Column, Is.EqualTo(4));
    Assert.That(tokens[3].Start.Offset, Is.EqualTo(10));
  }

  [Test]
  public void AHashbang_StandsBeforeTheFirstTokenAndLeavesNoToken() {
    var tokens = Tokens("#!/usr/bin/env node\nvar x");
    Assert.That(tokens.Select(token => token.Text), Is.EqualTo(new[] { "var", "x" }));
    Assert.That(tokens[0].Start.Line, Is.EqualTo(2));
  }

  [TestCase(JsTokenKind.Numeric, "1", true)]
  [TestCase(JsTokenKind.BigInt, "1n", true)]
  [TestCase(JsTokenKind.String, "s", true)]
  [TestCase(JsTokenKind.RegularExpression, "/r/", true)]
  [TestCase(JsTokenKind.TemplateEnd, "", true)]
  [TestCase(JsTokenKind.Name, "this", true)]
  [TestCase(JsTokenKind.Name, "super", true)]
  [TestCase(JsTokenKind.Name, "true", true)]
  [TestCase(JsTokenKind.Name, "false", true)]
  [TestCase(JsTokenKind.Name, "null", true)]
  [TestCase(JsTokenKind.Name, "foo", true)]
  [TestCase(JsTokenKind.Name, "return", false)]
  [TestCase(JsTokenKind.Name, "typeof", false)]
  [TestCase(JsTokenKind.Name, "in", false)]
  [TestCase(JsTokenKind.Name, "yield", false)]
  [TestCase(JsTokenKind.CloseParen, ")", true)]
  [TestCase(JsTokenKind.CloseBracket, "]", true)]
  [TestCase(JsTokenKind.CloseBrace, "}", true)]
  [TestCase(JsTokenKind.Increment, "++", true)]
  [TestCase(JsTokenKind.Decrement, "--", true)]
  [TestCase(JsTokenKind.OpenParen, "(", false)]
  [TestCase(JsTokenKind.Comma, ",", false)]
  [TestCase(JsTokenKind.Plus, "+", false)]
  [TestCase(JsTokenKind.EndOfFile, "", false)]
  public void TheExpressionEnds_DecideWhereASlashStarts(JsTokenKind kind, string text, bool ends)
    => Assert.That(JsTokens.EndsExpression(kind, text), Is.EqualTo(ends));

}
