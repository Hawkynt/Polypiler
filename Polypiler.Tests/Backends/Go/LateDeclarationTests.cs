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
/// Variables declared where they get their value (#3949) and in the block that uses them (#3960).
/// <c>be-go-null.feature</c> runs a package with them.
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

  [TestCase("var t int32\na++\nif a > 3 {\n\tt = a\n\tb[0] = t\n}\nreturn a", "a++\nif a > 3 {\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: an arm")]
  [TestCase("var t int32\nif a > 3 {\n\ta++\n} else {\n\tt = a\n\tb[0] = t\n}\nreturn a", "if a > 3 {\n\ta++\n} else {\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: the other arm")]
  [TestCase("var t int32\nif a > 3 {\n\ta++\n} else if a > 2 {\n\tt = a\n\tb[0] = t\n}\nreturn a", "if a > 3 {\n\ta++\n} else if a > 2 {\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: an arm of a chain")]
  [TestCase("var t int32\nif a > 3 {\n\ta++\n\tif a > 5 {\n\t\tt = a\n\t} else {\n\t\tt = 1\n\t}\n\tb[0] = t\n}\nreturn a", "if a > 3 {\n\ta++\n\tvar t int32\n\tif a > 5 {\n\t\tt = a\n\t} else {\n\t\tt = 1\n\t}\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: in front of a choice")]
  [TestCase("var t int32\nif a > 3 {\n\tt += a\n\tb[0] = t\n}\nreturn a", "if a > 3 {\n\tvar t int32\n\tt += a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: its zero is read in an arm")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tt = b[a]\n\tb[0] += t\n}\nreturn a", "for a > 3 {\n\ta--\n\tt := b[a]\n\tb[0] += t\n}\nreturn a", TestName = "Inner declaration: a loop")]
  [TestCase("var t int32\nfor i := range b {\n\tif i > 3 {\n\t\tt = b[i]\n\t\tb[0] += t\n\t}\n}\nreturn a", "for i := range b {\n\tif i > 3 {\n\t\tt := b[i]\n\t\tb[0] += t\n\t}\n}\nreturn a", TestName = "Inner declaration: an arm in a loop")]
  [TestCase("var t []int32\nfor a > 3 {\n\ta--\n\tt = b\n\tkeep(t[1:])\n}\nreturn a", "for a > 3 {\n\ta--\n\tt := b\n\tkeep(t[1:])\n}\nreturn a", TestName = "Inner declaration: a loop takes a part of a slice")]
  [TestCase("var t int32\nswitch a {\ncase 1:\n\tt = a\n\tb[0] = t\n}\nreturn a", "switch a {\ncase 1:\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: a clause")]
  [TestCase("var t int32\n{\n\tt = a\n\tb[0] = t\n}\nreturn a", "{\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration: a block")]
  [TestCase("{\n\tvar t int32\nL:\n\tfor {\n\t\tt = b[a]\n\t\tif t > 3 {\n\t\t\tbreak L\n\t\t}\n\t\ta++\n\t}\n}\nreturn a", "{\nL:\n\tfor {\n\t\tt := b[a]\n\t\tif t > 3 {\n\t\t\tbreak L\n\t\t}\n\t\ta++\n\t}\n}\nreturn a", TestName = "Inner declaration: a loop with a label")]
  [TestCase("var t int32\na++\nb[0] = a\nif a > 3 {\n\tt = a\n}\nreturn t", "a++\nb[0] = a\nvar t int32\nif a > 3 {\n\tt = a\n}\nreturn t", TestName = "Inner declaration: next to the first use")]
  [TestCase("var t int32\nvar u int32\nif a > 3 {\n\tt = a\n\tu = t\n}\nreturn t + u", "var t int32\nvar u int32\nif a > 3 {\n\tt = a\n\tu = t\n}\nreturn t + u", TestName = "Inner declaration: two keep their order")]
  [TestCase("var t int32\nvar u int32\na++\nif a > 3 {\n\tt = a\n\tu = t\n}\nreturn t + u", "a++\nvar t int32\nvar u int32\nif a > 3 {\n\tt = a\n\tu = t\n}\nreturn t + u", TestName = "Inner declaration: two move and keep their order")]
  public void TheBlockThatUsesIt_DeclaresIt(string body, string expected) => Assert.That(Joined(body), Is.EqualTo(expected));

  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: both arms")]
  [TestCase("var t int32\nif t < a {\n\tt = a\n}\nreturn a", TestName = "Inner declaration stays: the condition")]
  [TestCase("var t int32\nif t = a; a > 3 {\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: the statement in front of a condition")]
  [TestCase("var t int32\nfor t < a {\n\tt = b[t]\n}\nreturn a", TestName = "Inner declaration stays: the condition of a loop")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tt += a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: a loop adds to it")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tif a > 5 {\n\t\tt = a\n\t}\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: a pass reads what one before wrote")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tif a > 5 {\n\t\tb[0] = t\n\t\tt = a\n\t}\n}\nreturn a", TestName = "Inner declaration stays: read first in an arm of a loop")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tt = a\n\tkeep(&t)\n}\nreturn a", TestName = "Inner declaration stays: a loop takes its address")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tt = a\n\tkeep(func() int32 {\n\t\treturn t\n\t})\n}\nreturn a", TestName = "Inner declaration stays: a loop makes a closure of it")]
  [TestCase("var t [4]int32\nfor a > 3 {\n\ta--\n\tt = four(a)\n\tkeep(t[:])\n}\nreturn a", TestName = "Inner declaration stays: a loop takes a part of an array")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\t{\n\t\tt += a\n\t}\n}\nreturn a", TestName = "Inner declaration stays: a block in a loop reads it first")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tif a > 5 {\n\t\ta--\n\t} else {\n\t\tt += a\n\t}\n}\nreturn a", TestName = "Inner declaration stays: the other arm in a loop reads it first")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tfor a > 5 {\n\t\ta--\n\t\tt += a\n\t}\n}\nreturn a", TestName = "Inner declaration stays: a loop in a loop reads it first")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tfor i := range b {\n\t\tt += b[i]\n\t}\n}\nreturn a", TestName = "Inner declaration stays: a range in a loop reads it first")]
  [TestCase("var t int32\nfor a > 3 {\n\ta--\n\tswitch a {\n\tcase 1:\n\t\tt += a\n\t}\n}\nreturn a", TestName = "Inner declaration stays: a clause in a loop reads it first")]
  [TestCase("var t int32\nif a > 3 {\n\tvar t int32 = 5\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: another variable of its name, declared with a type")]
  [TestCase("var t int32\nfor t := range b {\n\tb[0] = int32(t)\n}\nreturn a", TestName = "Inner declaration stays: a range declares its name")]
  [TestCase("var t int32\nswitch t := x.(type) {\ncase int32:\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: a type switch declares its name")]
  [TestCase("var t int32\nfor i := range b[t:] {\n\tt = b[i]\n}\nreturn a", TestName = "Inner declaration stays: what a range runs over")]
  [TestCase("var t Block\nfor a > 3 {\n\ta--\n\tt = four(a)\n\tkeep(t[:])\n}\nreturn a", TestName = "Inner declaration stays: a loop takes a part of a named array")]
  [TestCase("var t int32\nfor t = range b {\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: the variable of a range")]
  [TestCase("var t int32\nswitch t {\ncase 1:\n\tt = a\n}\nreturn a", TestName = "Inner declaration stays: the tag of a switch")]
  [TestCase("var t int32\nswitch a {\ncase t:\n\tt = a\n}\nreturn a", TestName = "Inner declaration stays: a value of a clause")]
  [TestCase("var t int32\nswitch a {\ncase 1:\n\tt = a\n\tb[0] = t\ncase 2:\n\tt = 2\n\tb[1] = t\n}\nreturn a", TestName = "Inner declaration stays: two clauses")]
  [TestCase("var t int32\nif a > 3 {\n\tt := a\n\tb[0] = t\n}\nreturn a", TestName = "Inner declaration stays: another variable of its name")]
  [TestCase("var t T\nif a > 3 {\n\tT := a\n\tt = make2(T)\n\tkeep(t)\n}\nreturn a", TestName = "Inner declaration stays: a variable with the name of its type")]
  [TestCase("{\n\tvar t int32\n\tif a > 3 {\n\t\tgoto L\n\t}\n\tif a > 2 {\n\t\tt = a\n\t\tb[0] = t\n\t}\nL:\n\ta++\n}\nreturn a", TestName = "Inner declaration stays: a function with a goto")]
  public void WhereAnotherPlaceMayNeedIt_ItStays(string body) => Assert.That(Joined(body), Is.EqualTo(body));

  [Test]
  public void AValueOfAnotherType_StandsInTheDeclaration() => Assert.That(Joined("var t int32\nif a > 3 {\n\tt = 5\n\tb[0] = t\n}\nreturn a", givesType: false), Is.EqualTo("if a > 3 {\n\tvar t int32 = 5\n\tb[0] = t\n}\nreturn a"));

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
  public void AValueOfAnotherType_KeepsTheTypeWritten() => Assert.That(Joined("var t int32\nt = 5\nreturn t", givesType: false), Is.EqualTo("var t int32 = 5\nreturn t"));

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.That(Joined("var t int32\nt = a\nreturn t", isHelper: true), Is.EqualTo("var t int32\nt = a\nreturn t"));

  [Test]
  public void ATree_IsAskedFor() => Assert.That(() => GoLateDeclarations.Run(null!), Throws.InstanceOf<ArgumentNullException>());

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _v = L("v", IrType.I32);

  /// <summary>The Go of a function with a local <c>v</c>, which the body declares and then gives its value.</summary>
  private static string Written(params IrStmt[] body) => Emit(new("M", [new IrFunction("f", true, IrType.I32, [_n], [_v], new IrBlock(body))]));

  [Test]
  public void AVariableOfTheIr_IsDeclaredWithItsValue() => Assert.Multiple(() => {
    var product = Bin(IrBinaryOp.Multiply, R(_n), R(_n));
    Assert.That(Written(new IrDeclare(_v, null), new IrAssign(_v, product), new IrReturn(R(_v))), Does.Contain("\tv := n * n\n").And.Not.Contain("var v"));
    Assert.That(Written(new IrDeclare(_v, null), new IrReturn(Bin(IrBinaryOp.Add, new IrBind(_v, product), R(_v)))), Does.Contain("\tv := n * n\n").And.Not.Contain("var v"), "an assignment that is a value");
    Assert.That(Written(new IrDeclare(_v, null), new IrAssign(_v, I(5)), new IrReturn(R(_v))), Does.Contain("\tvar v int32 = 5\n"), "a constant would be an int");
  });

}
