using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.Java;
using Polypiler.Core.Frontends.Java.Syntax;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>
/// Test design 3: the frontend's surface - the releases, the codes and exit codes of its two
/// diagnostics, the import that refuses what parses, the nesting limit - and the reading of single
/// expressions where javac's grammar is ambiguous: casts against parenthesized operands (§15.16),
/// and a <c>&lt;</c> after a name.
/// </summary>
[TestFixture]
public sealed class JavaFrontendTests {

  [TestCase(17)]
  [TestCase(21)]
  public void AReleaseTheGrammarReads_IsAccepted(int release)
    => Assert.That(JavaFrontend.Parse("A.java", "class A { }", release).Tree, Is.Not.Null);

  [TestCase(16)]
  [TestCase(18)]
  [TestCase(22)]
  public void AnyOtherRelease_IsRefusedByTheCaller(int release)
    => Assert.Throws<ArgumentOutOfRangeException>(() => JavaFrontend.Parse("A.java", "class A { }", release));

  [Test]
  public void ANullSource_IsRefusedByTheCaller()
    => Assert.Throws<ArgumentNullException>(() => JavaFrontend.Parse("A.java", null!));

  [Test]
  public void TheDefaultRelease_IsTheNewest()
    => Assert.That(JavaFrontend.DefaultRelease, Is.EqualTo(21).And.EqualTo(JavaFrontend.Releases[^1]));

  [Test]
  public void ASyntaxError_IsPly2000AtJavacsPlace() {
    var result = JavaFrontend.Parse("A.java", "class A {\n  int f( = 1;\n}\n");
    var diagnostic = result.Diagnostics[0];
    Assert.Multiple(() => {
      Assert.That(result.Tree, Is.Null);
      Assert.That(diagnostic.Code, Is.EqualTo(JavaFrontend.SyntaxError));
      Assert.That((diagnostic.File, diagnostic.Line, diagnostic.Column), Is.EqualTo(("A.java", 2, 10)));
      Assert.That(JavaFrontend.SyntaxErrorDescriptor.ExitCode, Is.EqualTo(ExitCode.InvalidSource));
    });
  }

  [Test]
  public void AModuleDeclaration_IsPly2001Naming() {
    var diagnostic = JavaFrontend.Parse("module-info.java", "module m { }\n").Diagnostics[0];
    Assert.Multiple(() => {
      Assert.That(diagnostic.Code, Is.EqualTo(JavaFrontend.UnsupportedConstruct));
      Assert.That(diagnostic.Message, Does.Contain("module declaration"));
      Assert.That(JavaFrontend.UnsupportedConstructDescriptor.ExitCode, Is.EqualTo(ExitCode.UnsupportedConstruct));
    });
  }

  [TestCase("")]
  [TestCase("// nothing\n")]
  public void AnEmptyUnit_ParsesToAnEmptyTree(string source)
    => Assert.That(JavaFrontend.Parse("A.java", source).Tree!.Children, Is.Empty);

  [Test]
  public void AnEmptyDeclaration_IsKeptAsANode()
    => Assert.That(JavaFrontend.Parse("A.java", ";;\n").Tree!.Children.Select(child => child.Kind), Is.EqualTo(new[] { JavaKind.Empty, JavaKind.Empty }));

  [Test]
  public void ImportingWhatParses_IsRefusedNamingTheLowering() {
    var result = JavaFrontend.Import("A.java", "class A { }");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics[0].Code, Is.EqualTo(JavaFrontend.UnsupportedConstruct));
      Assert.That(result.Diagnostics[0].Message, Does.Contain("lowering"));
    });
  }

  [Test]
  public void ImportingWhatDoesNotParse_KeepsTheSyntaxError()
    => Assert.That(JavaFrontend.Import("A.java", "class A {").Diagnostics[0].Code, Is.EqualTo(JavaFrontend.SyntaxError));

  [TestCase(1_200, true)]
  [TestCase(1_500, false)]
  public void NestingBeyondTheLimit_IsPly2001(int depth, bool parses) {
    var source = "class A { int f(int x) { return " + new string('(', depth) + "x" + new string(')', depth) + "; } }";
    var result = JavaFrontend.Parse("A.java", source);
    Assert.That(result.Tree is not null, Is.EqualTo(parses));
    if (!parses)
      Assert.That(result.Diagnostics[0].Code, Is.EqualTo(JavaFrontend.UnsupportedConstruct));
  }

  [TestCase("(x) * y", "(Binary 1:5 \"*\" (Parenthesized 1:1 (Name 1:2 \"x\")) (Name 1:7 \"y\"))")]
  [TestCase("(int) x * y", "(Binary 1:9 \"*\" (Cast 1:1 (PrimitiveType 1:2 \"int\") (Name 1:7 \"x\")) (Name 1:11 \"y\"))")]
  [TestCase("(a & b) * c", "(Binary 1:9 \"*\" (Parenthesized 1:1 (Binary 1:4 \"&\" (Name 1:2 \"a\") (Name 1:6 \"b\"))) (Name 1:11 \"c\"))")]
  [TestCase("(int)(o)", "(Cast 1:1 (PrimitiveType 1:2 \"int\") (Parenthesized 1:6 (Name 1:7 \"o\")))")]
  [TestCase("(a)-b", "(Binary 1:4 \"-\" (Parenthesized 1:1 (Name 1:2 \"a\")) (Name 1:5 \"b\"))")]
  [TestCase("(A)-b", "(Binary 1:4 \"-\" (Parenthesized 1:1 (Name 1:2 \"A\")) (Name 1:5 \"b\"))")]
  [TestCase("(A)~b", "(Cast 1:1 (ClassType 1:2 \"A\") (Unary 1:4 \"~\" (Name 1:5 \"b\")))")]
  [TestCase("a < b", "(Binary 1:3 \"<\" (Name 1:1 \"a\") (Name 1:5 \"b\"))")]
  public void AnAmbiguousExpression_ReadsAsJavacReadsIt(string expression, string tree)
    => Assert.That(Flat(JavaGrammarParser.ParseOneExpression(expression, 21)), Is.EqualTo(tree));

  [TestCase("a b", "1:3", "one expression expected")]
  [TestCase(")", "1:1", "illegal start of expression")]
  [TestCase("#", "1:1", "illegal character: '#'")]
  public void WhatIsNotOneExpression_IsRefusedWhereItEnds(string text, string at, string reason) {
    var exception = Assert.Throws<JavaSyntaxException>(() => JavaGrammarParser.ParseOneExpression(text, 21))!;
    Assert.That((exception.At.ToString(), exception.Reason, exception.OutsideSubset), Is.EqualTo((at, reason, false)));
  }

  [Test]
  public void AToken_SpansItsText() {
    var token = JavaLexer.Tokens("  name\n")[0];
    Assert.That((token.Start.Line, token.Start.Column, token.End.Line, token.End.Column), Is.EqualTo((1, 3, 1, 7)));
  }

  private static string Flat(JavaNode node) {
    var text = node.Print().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    return string.Join(" ", text).Replace(" )", ")", StringComparison.Ordinal);
  }

}
