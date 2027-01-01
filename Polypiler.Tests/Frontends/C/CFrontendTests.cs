using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.C;
using Polypiler.Core.Frontends.C.Syntax;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// Test design 3: the frontend's surface - the codes and exit codes of its two diagnostics, the import
/// that refuses what parses, the nesting limit, the tie of a lexical error with a parse error - and the
/// reading of single expressions where C's grammar is ambiguous: a cast against a parenthesized
/// operand, which only the typedef names in scope decide (§6.7.8), and the precedence of the binary
/// operators (§6.5.5 to §6.5.14).
/// </summary>
[TestFixture]
public sealed class CFrontendTests {

  [Test]
  public void ANullSource_IsRefusedByTheCaller()
    => Assert.Throws<ArgumentNullException>(() => CFrontend.Parse("a.c", null!));

  [Test]
  public void ASyntaxError_IsPly1300AtClangsPlace() {
    var result = CFrontend.Parse("a.c", "int f(void) {\n  return 1\n}\n");
    var diagnostic = result.Diagnostics.Single();
    Assert.Multiple(() => {
      Assert.That(result.Tree, Is.Null);
      Assert.That(diagnostic.Code, Is.EqualTo(CFrontend.SyntaxError));
      Assert.That((diagnostic.File, diagnostic.Line, diagnostic.Column), Is.EqualTo(("a.c", 2, 11)));
      Assert.That(diagnostic.Message, Does.Contain("expected ';' after return statement"));
      Assert.That(CFrontend.SyntaxErrorDescriptor.ExitCode, Is.EqualTo(ExitCode.InvalidSource));
    });
  }

  [Test]
  public void ADirective_IsPly1301Naming() {
    var diagnostic = CFrontend.Parse("a.c", "#define N 1\n").Diagnostics.Single();
    Assert.Multiple(() => {
      Assert.That(diagnostic.Code, Is.EqualTo(CFrontend.UnsupportedConstruct));
      Assert.That(diagnostic.Message, Does.Contain("the preprocessor directive '#define'"));
      Assert.That(CFrontend.UnsupportedConstructDescriptor.ExitCode, Is.EqualTo(ExitCode.UnsupportedConstruct));
    });
  }

  [TestCase("")]
  [TestCase("/* nothing */\n")]
  public void AnEmptyUnit_ParsesToAnEmptyTree(string source)
    => Assert.That(CFrontend.Parse("a.c", source).Tree!.Children, Is.Empty);

  [Test]
  public void ImportingWhatParses_IsRefusedNamingTheLowering() {
    var result = CFrontend.Import("a.c", "int x;\n");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(CFrontend.UnsupportedConstruct));
      Assert.That(result.Diagnostics[0].Message, Does.Contain("lowering"));
    });
  }

  [Test]
  public void ImportingWhatDoesNotParse_KeepsTheSyntaxError()
    => Assert.That(CFrontend.Import("a.c", "int x").Diagnostics.Single().Code, Is.EqualTo(CFrontend.SyntaxError));

  [TestCase(2_000, true)]
  [TestCase(20_000, false)]
  public void NestingBeyondTheLimit_IsPly1301(int depth, bool parses) {
    var source = "int x = " + new string('(', depth) + "1" + new string(')', depth) + ";\n";
    var result = CFrontend.Parse("a.c", source);
    Assert.That(result.Tree is not null, Is.EqualTo(parses));
    if (!parses)
      Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo((CFrontend.UnsupportedConstruct, $"nesting deeper than {CGrammarParser.MaxNesting} rules")));
  }

  [Test]
  public void ALexicalErrorAndAParseErrorAtOnePlace_AreTheLexicalOne() {
    var diagnostic = CFrontend.Parse("a.c", "int '';\n").Diagnostics.Single();
    Assert.That((diagnostic.Line, diagnostic.Column, diagnostic.Message), Is.EqualTo((1, 5, "empty character constant")));
  }

  [TestCase("(x) * y", "(Binary 1:5 \"*\" (Parenthesized 1:1 (Identifier 1:2 \"x\")) (Identifier 1:7 \"y\"))")]
  [TestCase("(int) x * y", "(Binary 1:9 \"*\" (Cast 1:1 (TypeName 1:2 (Specifiers 1:2 (TypeSpecifier 1:2 \"int\"))) (Identifier 1:7 \"x\")) (Identifier 1:11 \"y\"))")]
  [TestCase("(x) - y", "(Binary 1:5 \"-\" (Parenthesized 1:1 (Identifier 1:2 \"x\")) (Identifier 1:7 \"y\"))")]
  [TestCase("a + b * c", "(Binary 1:3 \"+\" (Identifier 1:1 \"a\") (Binary 1:7 \"*\" (Identifier 1:5 \"b\") (Identifier 1:9 \"c\")))")]
  [TestCase("a - b - c", "(Binary 1:7 \"-\" (Binary 1:3 \"-\" (Identifier 1:1 \"a\") (Identifier 1:5 \"b\")) (Identifier 1:9 \"c\"))")]
  [TestCase("a || b && c | d ^ e & f == g < h << i + j * k", "(Binary 1:3 \"||\" (Identifier 1:1 \"a\") (Binary 1:8 \"&&\" (Identifier 1:6 \"b\") (Binary 1:13 \"|\" (Identifier 1:11 \"c\") (Binary 1:17 \"^\" (Identifier 1:15 \"d\") (Binary 1:21 \"&\" (Identifier 1:19 \"e\") (Binary 1:25 \"==\" (Identifier 1:23 \"f\") (Binary 1:30 \"<\" (Identifier 1:28 \"g\") (Binary 1:34 \"<<\" (Identifier 1:32 \"h\") (Binary 1:39 \"+\" (Identifier 1:37 \"i\") (Binary 1:43 \"*\" (Identifier 1:41 \"j\") (Identifier 1:45 \"k\")))))))))))")]
  [TestCase("a = b = c", "(Assignment 1:3 \"=\" (Identifier 1:1 \"a\") (Assignment 1:7 \"=\" (Identifier 1:5 \"b\") (Identifier 1:9 \"c\")))")]
  [TestCase("a ? b : c ? d : e", "(Conditional 1:3 (Identifier 1:1 \"a\") (Identifier 1:5 \"b\") (Conditional 1:11 (Identifier 1:9 \"c\") (Identifier 1:13 \"d\") (Identifier 1:17 \"e\")))")]
  public void AnAmbiguousExpression_ReadsAsClangReadsIt(string expression, string tree)
    => Assert.That(Flat(CGrammarParser.ParseOneExpression(expression)), Is.EqualTo(tree));

  [TestCase("a b", "1:3", "one expression expected")]
  [TestCase(")", "1:1", "expected expression")]
  [TestCase("08", "1:2", "invalid digit '8' in octal constant")]
  public void WhatIsNotOneExpression_IsRefusedWhereItEnds(string text, string at, string reason) {
    var exception = Assert.Throws<CSyntaxException>(() => CGrammarParser.ParseOneExpression(text))!;
    Assert.That((exception.At.ToString(), exception.Reason, exception.OutsideSubset), Is.EqualTo((at, reason, false)));
  }

  [Test]
  public void AToken_SpansItsText() {
    var token = CLexer.Tokens("  name\n").Tokens[0];
    Assert.That((token.Start.Line, token.Start.Column, token.End.Line, token.End.Column), Is.EqualTo((1, 3, 1, 7)));
  }

  [Test]
  public void Places_AreOrderedByLineThenColumn() {
    var (early, late, again) = (new CPosition(1, 9), new CPosition(2, 1), new CPosition(1, 9));
    Assert.Multiple(() => {
      Assert.That(early < late && late > early && early <= again && again >= early, Is.True);
      Assert.That(late <= early || early >= late, Is.False);
    });
  }

  [Test]
  public void AText_IsPrintedWithItsControlCharactersEscaped()
    => Assert.That(new CNode(CKind.String, new(1, 1), "\"\\\u0001\u007f\t\n\r\"", []).Print(), Is.EqualTo("(String 1:1 \"\\\"\\\\\\u0001\\u007f\\t\\n\\r\\\"\")\n"));

  private static string Flat(CNode node) {
    var text = node.Print().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    return string.Join(" ", text).Replace(" )", ")", StringComparison.Ordinal);
  }

}
