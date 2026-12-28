using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Variables declared where they get their value (#3949). <c>be-go-null.feature</c> runs a package with them.
/// </summary>
[TestFixture]
public sealed class LateDeclarationTests {

  /// <summary>The body of a function behind the pass; every <c>=</c> in it gives its variable the type, or none does.</summary>
  private static string Joined(string body, bool givesType = true, bool isHelper = false) {
    var read = GoSyntaxReader.ReadFile("package p\n\nfunc F(a int32, b []int32) int32 {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n");
    var function = (GoFuncDecl)read.Declarations[0];
    IReadOnlyList<GoStmt> Marked(IReadOnlyList<GoStmt> statements) => [.. statements.Select(statement => statement is GoAssign { Op: "=" } assignment ? assignment with { GivesType = givesType } : statement)];
    var tree = read with { Declarations = [function with { IsHelper = isHelper, Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Marked) }] };
    var text = GoPrinter.Print(GoLateDeclarations.Run(tree).Declarations[0]);
    return string.Join('\n', text.TrimEnd('\n').Split('\n')[1..^1].Select(line => line[1..]));
  }

  [TestCase("var t int32\nt = a\nreturn t", "t := a\nreturn t", TestName = "Late declaration: the next statement")]
  [TestCase("var t int32\na++\nif a > 3 {\n\treturn 1\n}\nt = b[a]\nreturn t", "a++\nif a > 3 {\n\treturn 1\n}\nt := b[a]\nreturn t", TestName = "Late declaration: statements between")]
  [TestCase("var t int32\nvar u int32\nt = a\nu = t\nreturn u", "t := a\nu := t\nreturn u", TestName = "Late declaration: two variables")]
  [TestCase("var t int32\nvar u int32\nu = a\nt = u\nreturn t", "u := a\nt := u\nreturn t", TestName = "Late declaration: two in the other order")]
  [TestCase("var t int32\nt = a\nt = t + 1\nreturn t", "t := a\nt = t + 1\nreturn t", TestName = "Late declaration: written again")]
  [TestCase("for a < 5 {\n\tvar t int32\n\tt = a\n\ta += t\n}\nreturn a", "for a < 5 {\n\tt := a\n\ta += t\n}\nreturn a", TestName = "Late declaration: in a loop")]
  [TestCase("g := func() int32 {\n\tvar t int32\n\tt = a\n\treturn t\n}\nreturn g()", "g := func() int32 {\n\tt := a\n\treturn t\n}\nreturn g()", TestName = "Late declaration: in a closure")]
  [TestCase("switch a {\ncase 1:\n\tvar t int32\n\tt = a\n\treturn t\n}\nreturn a", "switch a {\ncase 1:\n\tt := a\n\treturn t\n}\nreturn a", TestName = "Late declaration: in a clause")]
  public void TheFirstAssignment_IsTheDeclaration(string body, string expected) => Assert.That(Joined(body), Is.EqualTo(expected));

  [TestCase("var t int32\nif a > 3 {\n\tt = a\n}\nreturn t", TestName = "Late declaration stays: assigned in a branch")]
  [TestCase("var t int32\nfor a > 3 {\n\tt = a\n\ta--\n}\nreturn t", TestName = "Late declaration stays: assigned in a loop")]
  [TestCase("var t int32\nb[0] = t\nt = a\nreturn t", TestName = "Late declaration stays: read before")]
  [TestCase("var t int32\nt = t + a\nreturn t", TestName = "Late declaration stays: read in the value")]
  [TestCase("var t int32\nt += a\nreturn t", TestName = "Late declaration stays: another operator")]
  [TestCase("var t int32\nt, a = a, 1\nreturn t", TestName = "Late declaration stays: two places")]
  [TestCase("var t []int32\nt[0] = a\nreturn a", TestName = "Late declaration stays: an element")]
  [TestCase("var t int32\ng := func() {\n\tt = a\n}\ng()\nt = 1\nreturn t", TestName = "Late declaration stays: a closure between")]
  [TestCase("var t int32\nreturn a", TestName = "Late declaration stays: no assignment")]
  [TestCase("var t int32 = 1\nt = a\nreturn t", TestName = "Late declaration stays: a value of its own")]
  [TestCase("a = 3\nvar b2 int32\n// what follows\nb[0] = b2\nreturn a", TestName = "Late declaration stays: read by an element")]
  [TestCase("// of the source\nvar t int32\nt = a\nreturn t", TestName = "Late declaration stays: a comment on it")]
  public void AnotherFirstUse_LeavesIt(string body) => Assert.That(Joined(body), Is.EqualTo(body));

  [Test]
  public void AValueOfAnotherType_LeavesIt() => Assert.That(Joined("var t int32\nt = 5\nreturn t", givesType: false), Is.EqualTo("var t int32\nt = 5\nreturn t"));

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.That(Joined("var t int32\nt = a\nreturn t", isHelper: true), Is.EqualTo("var t int32\nt = a\nreturn t"));

  [Test]
  public void ATree_IsAskedFor() => Assert.That(() => GoLateDeclarations.Run(null!), Throws.InstanceOf<ArgumentNullException>());

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.I32);

  /// <summary>The Go of a function with a local <c>t</c>, which the body declares and then gives its value.</summary>
  private static string Written(params IrStmt[] body) => Emit(new("M", [new IrFunction("f", true, IrType.I32, [_n], [_t], new IrBlock(body))]));

  [Test]
  public void AVariableOfTheIr_IsDeclaredWithItsValue() => Assert.Multiple(() => {
    var product = Bin(IrBinaryOp.Multiply, R(_n), R(_n));
    Assert.That(Written(new IrDeclare(_t, null), new IrAssign(_t, product), new IrReturn(R(_t))), Does.Contain("\tt := n * n\n").And.Not.Contain("var t"));
    Assert.That(Written(new IrDeclare(_t, null), new IrReturn(Bin(IrBinaryOp.Add, new IrBind(_t, product), R(_t)))), Does.Contain("\tt := n * n\n").And.Not.Contain("var t"), "an assignment that is a value");
    Assert.That(Written(new IrDeclare(_t, null), new IrAssign(_t, I(5)), new IrReturn(R(_t))), Does.Contain("\tvar t int32\n\tt = 5\n"), "a constant would be an int");
  });

}
