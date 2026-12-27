using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Line breaks inside <c>${…}</c> of a string template (#3483): the inside of a template is read as
/// Kotlin code is anywhere else, so a line break ends a statement of a lambda there - after a return,
/// a labelled return, a <c>val</c>, an assignment or an expression - and where an expression cannot go
/// on, it ends the expression of the template, which a token after it then refuses. A syntax error
/// inside a template names its place in the file. The expected values are those of kotlinc 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinTemplateNewlinesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A labelled return, a val, an assignment, an expression statement and a return out of the
  // function before a line break; a line break right after ${ and right before }; a member call on
  // the next line; a single expression over several lines.
  [TestCase("fun f(a: Int): String = \"${a.let { if (it < 0) return@let -1\n  it * 2 }}\"", -1, "-1")]
  [TestCase("fun f(a: Int): String = \"${a.let { if (it < 0) return@let -1\n  it * 2 }}\"", 2, "4")]
  [TestCase("fun f(a: Int): String = \"${a.let {\n  it + 1\n}}\"", 1, "2")]
  [TestCase("fun f(a: Int): String = \"${a.let {\n  val b = it + 1\n  b * 2\n}}\"", 1, "4")]
  [TestCase("fun f(a: Int): String = \"${\n  a.let { var c = it\n    c = c + 3\n    c }\n}\"", 1, "4")]
  [TestCase("fun f(a: Int): String = \"${a.let { it + 100\n  it * 3 }}\"", 2, "6")]
  [TestCase("fun f(a: Int): String {\n  return \"<${a.let { if (it < 0) return \"neg\"\n    it + 10 }}>\"\n}", -1, "neg")]
  [TestCase("fun f(a: Int): String {\n  return \"<${a.let { if (it < 0) return \"neg\"\n    it + 10 }}>\"\n}", 1, "<11>")]
  [TestCase("fun f(a: Int): String = \"${\na + 2\n}\"", 1, "3")]
  [TestCase("fun f(a: Int): String = \"${a\n  .coerceAtLeast(5)}\"", 1, "5")]
  [TestCase("fun f(a: Int): String = \"\"\"[${a.let {\n  val b = it - 1\n  b\n}}]\"\"\"", 5, "[4]")]
  [TestCase("fun f(a: Int): String = \"${\"in${a.let {\n  val b = it * 5\n  b\n}}\"}!\"", 2, "in10!")]
  public void ALineBreakInsideATemplate_SeparatesStatementsAsOutsideIt(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The same lambda as the value of a local outside the template computes the same.
  [TestCase("a.let { if (it < 0) return@let -1\n  it * 2 }", -3)]
  [TestCase("a.let { if (it < 0) return@let -1\n  it * 2 }", 3)]
  [TestCase("a.let {\n  val b = it + 1\n  b * 2\n}", 7)]
  public void ALambdaInsideATemplate_ComputesWhatItDoesOutsideIt(string lambda, int a)
    => Assert.That(
      Run($"fun f(a: Int): String = \"${{{lambda}}}\"", a),
      Is.EqualTo(Run($"fun f(a: Int): String {{\n  val v = {lambda}\n  return \"$v\"\n}}", a)));

  // An expression cut short at the end of a line inside a template, an operator on the next line
  // that ends the expression before it, and an error on the line of the template: each refused where
  // it stands in the file.
  [TestCase("fun f(a: Int): String = \"x${a.let {\n  val b = it +\n}}\"", 3, 1)]
  [TestCase("fun f(a: Int): String = \"${a\n  + 1}\"", 2, 3)]
  [TestCase("fun f(a: Int): String = \"ab${a +}\"", 1, 33)]
  [TestCase("fun f(a: Int): String {\n  return \"${a.let {\n    val = 1\n    it\n  }}\"\n}", 3, 9)]
  public void ASyntaxErrorInsideATemplate_IsRefusedWhereItStands(string source, int line, int column) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var error = result.Diagnostics.Single(diagnostic => diagnostic.Code == KotlinFrontend.SyntaxErrorCode);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That((error.Line, error.Column), Is.EqualTo((line, column)), error.ToString());
    });
  }

}
