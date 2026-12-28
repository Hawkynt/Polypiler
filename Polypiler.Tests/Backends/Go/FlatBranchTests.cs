using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A choice that gives its variable the value itself (#3959) and what follows an arm that leaves, outdented (#3961).
/// <c>be-go-null.feature</c> runs packages with both.
/// </summary>
[TestFixture]
public sealed class FlatBranchTests {

  /// <summary>The body of a function behind a pass; every <c>=</c> in it gives its variable the type, or none does.</summary>
  private static string Flat(Func<GoFile, GoFile> pass, string body, bool givesType = true, bool isHelper = false, string head = "func F(a int32, b []int32) int32") {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + head + " {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n");
    var function = (GoFuncDecl)read.Declarations[0];
    IReadOnlyList<GoStmt> Marked(IReadOnlyList<GoStmt> statements) => [.. statements.Select(statement => statement is GoAssign { Op: "=" } assignment ? assignment with { GivesType = givesType } : statement)];
    var tree = read with { Declarations = [function with { IsHelper = isHelper, Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Marked) }] };
    var text = GoPrinter.Print(pass(tree).Declarations[0]);
    return string.Join('\n', text.TrimEnd('\n').Split('\n')[1..^1].Select(line => line[1..]));
  }

  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = b[0]\n}\na = t\nreturn a", "if a > 3 {\n\ta = a\n} else {\n\ta = b[0]\n}\nreturn a", TestName = "Handed value: two arms")]
  [TestCase("var r int32\nif a > 3 {\n\tr = a\n} else {\n\tvar t int32\n\tif a > 2 {\n\t\tt = 5\n\t} else {\n\t\tt = 6\n\t}\n\tr = t\n}\nreturn r", "var r int32\nif a > 3 {\n\tr = a\n} else if a > 2 {\n\tr = 5\n} else {\n\tr = 6\n}\nreturn r", TestName = "Handed value: a choice in a choice")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else if a > 2 {\n\ta++\n\tt = b[0]\n} else {\n\tt = 1\n}\nb[1] = 2\nreturn a", "var t int32\nif a > 3 {\n\tt = a\n} else if a > 2 {\n\ta++\n\tt = b[0]\n} else {\n\tt = 1\n}\nb[1] = 2\nreturn a", TestName = "Handed value: nothing takes it")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else if a > 2 {\n\ta++\n\tt = b[0]\n} else {\n\tpanic(1)\n}\nx := t\nreturn x", "var x int32\nif a > 3 {\n\tx = a\n} else if a > 2 {\n\ta++\n\tx = b[0]\n} else {\n\tpanic(1)\n}\nreturn x", TestName = "Handed value: a variable declared with it, an arm that leaves")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n\tif t > 5 {\n\t\tt++\n\t}\n}\nx := t\nreturn x", "var x int32\nif a > 3 {\n\tx = a\n\tif x > 5 {\n\t\tx++\n\t}\n}\nreturn x", TestName = "Handed value: a variable declared with it has its name in every arm")]
  [TestCase("var t int32\nif a > 3 {\n\ta++\n\t{\n\t\tt = a\n\t}\n} else {\n\tt = 2\n}\na = t\nreturn a", "if a > 3 {\n\ta++\n\t{\n\t\ta = a\n\t}\n} else {\n\ta = 2\n}\nreturn a", TestName = "Handed value: an arm that ends in a block")]
  [TestCase("for {\n\tvar t int32\n\tif a > 3 {\n\t\tcontinue\n\t} else {\n\t\tt = 2\n\t}\n\ta = t\n}", "for {\n\tif a > 3 {\n\t\tcontinue\n\t} else {\n\t\ta = 2\n\t}\n}", TestName = "Handed value: an arm that goes on with the loop")]
  [TestCase("b[0] = 1\nvar t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 2\n}\na = t", "b[0] = 1\nif a > 3 {\n\ta = a\n} else {\n\ta = 2\n}", TestName = "Handed value: the last statements")]
  [TestCase("var t int32\nb[0] = 1\nif a > 3 {\n\tt = a\n} else {\n\tt = 2\n}\na = t", "b[0] = 1\nif a > 3 {\n\ta = a\n} else {\n\ta = 2\n}", TestName = "Handed value: the last statements, declared further up")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 2\n}\na = t\nvar u int32\nif a > 4 {\n\tu = a\n} else {\n\tu = 5\n}\na = u", "if a > 3 {\n\ta = a\n} else {\n\ta = 2\n}\nif a > 4 {\n\ta = a\n} else {\n\ta = 5\n}", TestName = "Handed value: two in a row, the last statements")]
  public void AChoice_GivesTheVariableItsValue(string body, string expected) => Assert.That(Flat(GoHandedValues.Run, body), Is.EqualTo(expected));

  [TestCase("int32", "", "0", TestName = "Handed value: no other arm, int32")]
  [TestCase("float64", "", "0.0", TestName = "Handed value: no other arm, float64")]
  [TestCase("string", "", "\"\"", TestName = "Handed value: no other arm, string")]
  [TestCase("bool", "", "false", TestName = "Handed value: no other arm, bool")]
  [TestCase("*int32", "", "nil", TestName = "Handed value: no other arm, pointer to int32")]
  [TestCase("int32", " = -1", "-1", TestName = "Handed value: no other arm, int32 with a value")]
  [TestCase("float64", " = 1.5", "1.5", TestName = "Handed value: no other arm, float64 with a value")]
  [TestCase("string", " = \"x\"", "\"x\"", TestName = "Handed value: no other arm, string with a value")]
  [TestCase("bool", " = true", "true", TestName = "Handed value: no other arm, bool with a value")]
  public void WhatTheVariableIsDeclaredWith_IsTheOtherArm(string type, string value, string held) => Assert.Multiple(() => {
    Assert.That(Flat(GoHandedValues.Run, $"var t {type}{value}\nif a > 3 {{\n\tt = u\n}} else if a > 2 {{\n\tt = w\n}}\nr = t\nreturn a"), Is.EqualTo($"if a > 3 {{\n\tr = u\n}} else if a > 2 {{\n\tr = w\n}} else {{\n\tr = {held}\n}}\nreturn a"));
    Assert.That(Flat(GoHandedValues.Run, $"var t {type}{value}\nif a > 3 {{\n\tt = u\n}}\nr := t\nreturn r"), Is.EqualTo($"var r {type}{value}\nif a > 3 {{\n\tr = u\n}}\nreturn r"));
  });
  [TestCase("var t int32 = b[0]\nif a > 3 {\n\tt = a\n}\na = t\nreturn a", TestName = "Handed value stays: declared with a value that is no constant")]
  [TestCase("var t T\nif a > 3 {\n\tt = a\n}\na = t\nreturn a", TestName = "Handed value stays: no other arm, a type whose zero is not known")]
  [TestCase("var t int32\nif a > 3 {\n\tif a > 5 {\n\t\tt = a\n\t}\n}\na = t\nreturn a", TestName = "Handed value stays: an arm that may keep the zero")]

  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tb[0] = 1\n}\na = t\nreturn a", TestName = "Handed value stays: an arm without a value")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n}\na = t\nreturn a", TestName = "Handed value stays: an empty arm")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n\ta++\n} else {\n\tt = 1\n}\na = t\nreturn a", TestName = "Handed value stays: a statement behind it")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = t + 1\n}\na = t\nreturn a", TestName = "Handed value stays: read in a value")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt += 1\n}\na = t\nreturn a", TestName = "Handed value stays: another operator")]
  [TestCase("var t int32\nif t < a {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a", TestName = "Handed value stays: read in the condition")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn t", TestName = "Handed value stays: read again")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t + 1\nreturn a", TestName = "Handed value stays: a part of a value")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na += t\nreturn a", TestName = "Handed value stays: added")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\nb[0] = t\nreturn a", TestName = "Handed value stays: an element")]
  [TestCase("var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\n_ = t\nreturn a", TestName = "Handed value stays: nothing takes it by name")]
  [TestCase("var t int32\nif a > 3 {\n\ta := b[0]\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a", TestName = "Handed value stays: an arm declares the name")]
  [TestCase("var t int32\nif a > 3 {\n\tt = x\n} else {\n\tt = 1\n}\nx := t\nreturn x", TestName = "Handed value stays: an arm reads another variable of the name")]
  [TestCase("var t int32\nt = 1\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a", TestName = "Handed value stays: a value before")]
  [TestCase("// of the source\nvar t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a", TestName = "Handed value stays: a comment")]
  public void AnotherUse_LeavesTheChoice(string body) => Assert.That(Flat(GoHandedValues.Run, body), Is.EqualTo(body));

  [Test]
  public void AVariableOfAnotherType_LeavesTheChoice() {
    const string Body = "var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a";
    Assert.That(Flat(GoHandedValues.Run, Body, givesType: false), Is.EqualTo(Body));
  }

  [TestCase("if a > 3 {\n\treturn 1\n} else {\n\tt := a\n\treturn t\n}", "if a > 3 {\n\treturn 1\n}\nt := a\nreturn t", TestName = "Outdented: a declaration")]
  [TestCase("if a > 3 {\n\tpanic(1)\n} else {\n\tvar t int32\n\tt += a\n\ta = t\n}\nreturn a", "if a > 3 {\n\tpanic(1)\n}\nvar t int32\nt += a\na = t\nreturn a", TestName = "Outdented: behind a panic, statements follow")]
  [TestCase("for {\n\tif a > 3 {\n\t\tbreak\n\t} else {\n\t\ta++\n\t}\n}\nreturn a", "for {\n\tif a > 3 {\n\t\tbreak\n\t}\n\ta++\n}\nreturn a", TestName = "Outdented: behind a break")]
  [TestCase("if a > 3 {\n\treturn 1\n} else if a > 2 {\n\treturn 2\n} else {\n\treturn 3\n}", "if a > 3 {\n\treturn 1\n}\nif a > 2 {\n\treturn 2\n}\nreturn 3", TestName = "Outdented: a chain")]
  [TestCase("if a > 3 {\n\tif a > 5 {\n\t\treturn 1\n\t} else {\n\t\treturn 2\n\t}\n} else {\n\treturn 3\n}", "if a > 3 {\n\tif a > 5 {\n\t\treturn 1\n\t}\n\treturn 2\n}\nreturn 3", TestName = "Outdented: an arm that leaves in both of its own")]
  [TestCase("if a > 3 {\n\tif a > 5 {\n\t\treturn 1\n\t} else {\n\t\ta++\n\t}\n} else {\n\tb[0] = 1\n}\nreturn a", "if a > 3 {\n\tif a > 5 {\n\t\treturn 1\n\t}\n\ta++\n} else {\n\tb[0] = 1\n}\nreturn a", TestName = "Outdented: the inner one alone")]
  [TestCase("if t := a; t > 3 {\n\treturn t\n} else {\n\treturn a\n}", "if t := a; t > 3 {\n\treturn t\n}\nreturn a", TestName = "Outdented: does not read what the if declares")]
  [TestCase("g := func(x int32) int32 {\n\tif x > 3 {\n\t\treturn 1\n\t} else {\n\t\ta := x\n\t\treturn a\n\t}\n}\nreturn g(a)", "g := func(x int32) int32 {\n\tif x > 3 {\n\t\treturn 1\n\t}\n\ta := x\n\treturn a\n}\nreturn g(a)", TestName = "Outdented: a name of the function around a closure")]
  [TestCase("switch a {\ncase 1:\n\tif b[0] > 3 {\n\t\treturn 1\n\t} else {\n\t\tt := a\n\t\treturn t\n\t}\n}\nreturn a", "switch a {\ncase 1:\n\tif b[0] > 3 {\n\t\treturn 1\n\t}\n\tt := a\n\treturn t\n}\nreturn a", TestName = "Outdented: in a clause")]
  [TestCase("if a > 3 {\n\t{\n\t\treturn 1\n\t}\n} else {\n\ta++\n}\nreturn a", "if a > 3 {\n\t{\n\t\treturn 1\n\t}\n}\na++\nreturn a", TestName = "Outdented: behind a block that leaves")]
  [TestCase("if a > 3 {\n\tt := b[0]\n\tif t > 5 {\n\t\treturn 1\n\t} else {\n\t\tt := b[1]\n\t\treturn t\n\t}\n} else {\n\ta++\n}\nreturn a", "if a > 3 {\n\tt := b[0]\n\tif t > 5 {\n\t\treturn 1\n\t} else {\n\t\tt := b[1]\n\t\treturn t\n\t}\n}\na++\nreturn a", TestName = "Outdented: behind an if that leaves in both arms and keeps its else")]
  public void BehindAnArmThatLeaves_TheOtherIsOutdented(string body, string expected) => Assert.That(Flat(GoOutdentedElse.Run, body), Is.EqualTo(expected));

  [TestCase("if a > 3 {\n\ta++\n} else {\n\ta--\n}\nreturn a", TestName = "Else stays: the arm goes on")]
  [TestCase("if a > 3 {\n} else {\n\ta--\n}\nreturn a", TestName = "Else stays: an empty arm")]
  [TestCase("if t := a; t > 3 {\n\treturn 1\n} else {\n\treturn t\n}", TestName = "Else stays: reads what the if declares")]
  [TestCase("if a > 3 {\n\treturn 1\n} else {\n\ta := b[0]\n\treturn a\n}", TestName = "Else stays: declares the name of a parameter")]
  [TestCase("t := b[1]\nif t > 3 {\n\treturn 1\n} else {\n\tt := b[0]\n\treturn t\n}", TestName = "Else stays: declares a name of the block")]
  [TestCase("if a > 3 {\n\treturn 1\n} else {\n\tt := b[0]\n\ta = t\n}\nreturn a + t", TestName = "Else stays: declares a name read behind it")]
  [TestCase("if a > 3 {\n\treturn 1\n} else {\n\tt := b[0]\n\ta = t\n}\nt := a\nreturn t", TestName = "Else stays: declares a name declared behind it")]
  [TestCase("g := func(x int32) int32 {\n\tif a > 3 {\n\t\treturn 1\n\t} else {\n\t\tx := a\n\t\treturn x\n\t}\n}\nreturn g(a)", TestName = "Else stays: declares the name of a parameter of a closure")]
  public void WhereANameOrTheFlowForbidsIt_TheElseStays(string body) => Assert.That(Flat(GoOutdentedElse.Run, body), Is.EqualTo(body));

  [Test]
  public void TheReceiverAndTheResults_AreNamesOfTheBlock() => Assert.Multiple(() => {
    const string Receiver = "if a > 3 {\n\treturn 1\n} else {\n\ts := a\n\treturn s\n}";
    Assert.That(Flat(GoOutdentedElse.Run, Receiver, head: "func (s *S) F(a int32) int32"), Is.EqualTo(Receiver));
    Assert.That(Flat(GoOutdentedElse.Run, Receiver, head: "func F(a int32) (s int32)"), Is.EqualTo(Receiver));
  });

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.Multiple(() => {
    const string Handed = "var t int32\nif a > 3 {\n\tt = a\n} else {\n\tt = 1\n}\na = t\nreturn a";
    const string Else = "if a > 3 {\n\treturn 1\n} else {\n\treturn 2\n}";
    Assert.That(Flat(GoHandedValues.Run, Handed, isHelper: true), Is.EqualTo(Handed));
    Assert.That(Flat(GoOutdentedElse.Run, Else, isHelper: true), Is.EqualTo(Else));
  });

  [Test]
  public void ATree_IsAskedFor() => Assert.Multiple(() => {
    Assert.That(() => GoHandedValues.Run(null!), Throws.InstanceOf<ArgumentNullException>());
    Assert.That(() => GoOutdentedElse.Run(null!), Throws.InstanceOf<ArgumentNullException>());
  });

}
