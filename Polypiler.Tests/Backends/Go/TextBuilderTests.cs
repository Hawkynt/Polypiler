using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Strings a loop appends to, in a <c>strings.Builder</c> (#4247). The packages are built and run in <c>tests/features/lang/go/be-go-text-loops.feature</c>.</summary>
[TestFixture]
public sealed class TextBuilderTests {

  /// <summary>The body of a function after the pass, where every string literal, and a variable declared with one or with a call of <c>text</c>, has its type.</summary>
  private static string Body(string body) {
    var function = (GoFuncDecl)GoSyntaxReader.ReadDeclarations($"func F() string {{\n{body}\n}}\n")[0];
    var typed = (GoBlock)GoSyntaxRewriter.Replace(function.Body, expression => expression is GoString or GoCall { Callee: GoIdent { Name: "text" } } ? expression with { Type = IrType.String } : null);
    return Lines(GoPrinter.Print(GoTextBuilders.Run(new([], "p", [], [function with { Body = typed }])).Declarations[0]).Split("{\n", 2)[1]);
  }

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));

  private static void Stays(string body, string? why = null) => Assert.That(Body(body), Is.EqualTo(Lines(body + "\n}")), why);

  private const string _LOOP = "for i := 0; i < n; i++ {\ns += text(i)\n}";

  private const string _BUILT = "for i := 0; i < n; i++ {\nsb.WriteString(text(i))\n}";

  [TestCase($"var s string\n{_LOOP}\nreturn s", $"var sb strings.Builder\n{_BUILT}\nreturn sb.String()")]
  [TestCase($"s := \"\"\n{_LOOP}\nreturn s", $"var sb strings.Builder\n{_BUILT}\nreturn sb.String()")]
  [TestCase($"s := \"a\"\n{_LOOP}\nreturn s", $"var sb strings.Builder\nsb.WriteString(\"a\")\n{_BUILT}\nreturn sb.String()")]
  [TestCase($"var s string = text(1)\n{_LOOP}\nreturn s", $"var sb strings.Builder\nsb.WriteString(text(1))\n{_BUILT}\nreturn sb.String()")]
  [TestCase($"var s string\nfor range n {{\ns += text(1)\n}}\nreturn s", "var sb strings.Builder\nfor range n {\nsb.WriteString(text(1))\n}\nreturn sb.String()")]
  public void AStringALoopAppendsTo_IsBuilt(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  [Test]
  public void EveryPart_IsWrittenAlone() => Assert.Multiple(() => {
    Assert.That(Body("var s string\nfor i := 0; i < n; i++ {\ns = s + text(i) + \",\"\n}\nreturn s"), Is.EqualTo("var sb strings.Builder\nfor i := 0; i < n; i++ {\nsb.WriteString(text(i))\nsb.WriteString(\",\")\n}\nreturn sb.String()"));
    Assert.That(Body("var s string\nfor i := 0; i < n; i++ {\ns += string(rune(i))\n}\nreturn s"), Is.EqualTo("var sb strings.Builder\nfor i := 0; i < n; i++ {\nsb.WriteRune(rune(i))\n}\nreturn sb.String()"));
    Assert.That(Body($"var s string\n{_LOOP}\ns += \"b\"\nreturn s"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}\nsb.WriteString(\"b\")\nreturn sb.String()"));
    Assert.That(Body($"var s string\n{_LOOP}\ns += \"b\" + \"c\"\nreturn s"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}\n{{\nsb.WriteString(\"b\")\nsb.WriteString(\"c\")\n}}\nreturn sb.String()"));
  });

  [Test]
  public void TheFirstStatementThatReadsIt_FindsTheString() => Assert.Multiple(() => {
    Assert.That(Body($"var s string\n{_LOOP}\ng(s)\nreturn s"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}\ns := sb.String()\ng(s)\nreturn s"));
    Assert.That(Body($"var s string\n{_LOOP}\nreturn s + s"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}\ns := sb.String()\nreturn s + s"));
    Assert.That(Body($"var s string\n{_LOOP}\nh()\nreturn \"<\" + s"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}\ns := sb.String()\nh()\nreturn \"<\" + s"));
    Assert.That(Body($"var s string\n{_LOOP}\nif y {{\nreturn s\n}}\nreturn \"\""), Does.Contain("s := sb.String()\nif y {\nreturn s\n}"));
  });

  [Test]
  public void AStringNothingReads_IsNotAskedFor() => Assert.That(Body($"var s string\n{_LOOP}"), Is.EqualTo($"var sb strings.Builder\n{_BUILT}"));

  [Test]
  public void TwoStrings_HaveABuilderEach()
    => Assert.That(Body("var s string\nvar q string\nfor range n {\ns += \"a\"\nfor range 3 {\nq += \"b\"\n}\n}\nreturn s + q"),
      Is.EqualTo("var sb strings.Builder\nvar sb2 strings.Builder\nfor range n {\nsb.WriteString(\"a\")\nfor range 3 {\nsb2.WriteString(\"b\")\n}\n}\nreturn sb.String() + sb2.String()"));

  [Test]
  public void ABodyWithTheName_GetsAnother()
    => Assert.That(Body($"sb := 1\nvar s string\n{_LOOP}\ng(sb)\nreturn s"), Is.EqualTo("sb := 1\nvar sb2 strings.Builder\nfor i := 0; i < n; i++ {\nsb2.WriteString(text(i))\n}\ns := sb2.String()\ng(sb)\nreturn s"));

  [TestCase("var s string\ns += text(1)\nreturn s", "no loop")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns += text(i)\nif len(s) > 9 {\nbreak\n}\n}\nreturn s", "read in the loop")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns += s\n}\nreturn s", "appended to itself")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns = text(i) + s\n}\nreturn s", "put in front")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns = text(i)\n}\nreturn s", "written anew")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns := text(i)\ns += text(1)\ng(s)\n}\nreturn s", "a namesake")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns, t = text(i), 1\n}\nreturn s", "two at once")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\na[i] += text(i)\n}\nreturn s", "another place")]
  [TestCase("var s string\nh := func() {\ns += \"a\"\n}\nfor i := 0; i < n; i++ {\ns += text(i)\nh()\n}\nreturn s", "a closure appends as well")]
  [TestCase("var s string\nfor i := 0; i < n; i++ {\ns += text(i)\nif y {\ngoto end\n}\n}\nend:\nreturn s", "a jump")]
  [TestCase("var s int\nfor i := 0; i < n; i++ {\ns += i\n}\nreturn s", "a number")]
  [TestCase("var s, q string\nfor i := 0; i < n; i++ {\ns += text(i)\n}\nreturn s", "two of one declaration")]
  [TestCase("var s string = f\nfor i := 0; i < n; i++ {\ns += text(i)\n}\nreturn s", "of a value whose type is not known")]
  [TestCase("s := 1\nfor i := 0; i < n; i++ {\ns += i\n}\nreturn s", "a number by its value")]
  public void AnythingElse_Stays(string body, string why) => Stays(body, why);

  [Test]
  public void ThePass_IsAPartOfO0455() {
    var (text, count) = (new IrLocal("r", IrType.String), new IrLocal("n", IrType.I32));
    var append = new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrLocalRef(text), new IrStrConst("ab")]));
    var step = new IrAssign(count, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(count), new IrConst(IrType.I32, 1)));
    var loop = new IrWhile(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(count), new IrConst(IrType.I32, 0)), new([append, step]));
    var module = new IrModule("M", [new("f", true, IrType.String, [count], [text], new([new IrDeclare(text, new IrStrConst("")), loop, new IrReturn(new IrLocalRef(text))]))]);
    string Text(TargetPassOptions passes) => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Select(file => file.Content));
    Assert.Multiple(() => {
      Assert.That(Text(TargetPassOptions.Default), Does.Contain("sb.WriteString(\"ab\")").And.Contain("return sb.String()"));
      Assert.That(Text(TargetPassOptions.None), Does.Not.Contain("strings.Builder"));
      Assert.That(Text(new() { Disabled = new HashSet<string> { GoEmitter.TextBuilders.Id } }), Does.Not.Contain("strings.Builder"));
      Assert.That(GoEmitter.TextBuilders.Id, Is.EqualTo("O0455"));
    });
  }

}
