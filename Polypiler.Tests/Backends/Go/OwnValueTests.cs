using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A choice between a value and what it equals (#3972), arms in a row that do the same (#3973), a declaration without the
/// type its value has (#3974) and an element appended to the list itself (#3975). <c>be-go-null.feature</c> runs
/// packages with all four.
/// </summary>
[TestFixture]
public sealed class OwnValueTests {

  /// <summary>The body of a function behind a pass; every <c>=</c> in it gives its variable the type, or none does.</summary>
  private static string Passed(Func<GoFile, GoFile> pass, string body, bool givesType = true, bool isHelper = false, string result = "*T", Func<GoExpr, GoExpr?>? typed = null) {
    var read = GoSyntaxReader.ReadFile("package p\n\nfunc F(u *T, a int32, b []int32) " + result + " {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n");
    var function = (GoFuncDecl)read.Declarations[0];
    IReadOnlyList<GoStmt> Marked(IReadOnlyList<GoStmt> statements) => [.. statements.Select(statement => statement is GoAssign { Op: "=" } assignment ? assignment with { GivesType = givesType } : statement)];
    var tree = read with { Declarations = [function with { IsHelper = isHelper, Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, typed ?? (_ => null), Marked) }] };
    var text = GoPrinter.Print(pass(tree).Declarations[0]);
    return string.Join('\n', text.TrimEnd('\n').Split('\n')[1..^1].Select(line => line[1..]));
  }

  #region a choice between a value and what it equals

  [TestCase("if s.Uri != \"\" {\n\tr = s.Uri\n} else {\n\tr = \"\"\n}", "r = s.Uri", TestName = "Own value: a string that is not empty")]
  [TestCase("if s.Uri == \"\" {\n\tr = \"\"\n} else {\n\tr = s.Uri\n}", "r = s.Uri", TestName = "Own value: a string that is empty")]
  [TestCase("if a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", "r = a", TestName = "Own value: zero")]
  [TestCase("if *a != 5 {\n\tr.x = *a\n} else {\n\tr.x = 5\n}", "r.x = *a", TestName = "Own value: another number, behind a pointer, into a field")]
  [TestCase("if u != nil {\n\tr = u\n} else {\n\tr = nil\n}", "r = u", TestName = "Own value: a pointer")]
  [TestCase("if a > 3 {\n\tr = 1\n} else if a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", "if a > 3 {\n\tr = 1\n} else {\n\tr = a\n}", TestName = "Own value: the last choice of a chain")]
  [TestCase("if a > 3 {\n\tr = 1\n} else if a > 2 {\n\tr = 2\n} else if a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", "if a > 3 {\n\tr = 1\n} else if a > 2 {\n\tr = 2\n} else {\n\tr = a\n}", TestName = "Own value: the last choice of a longer chain")]
  [TestCase("// of the source\nif a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", "// of the source\nr = a", TestName = "Own value: keeps the comment in front")]
  [TestCase("if u != nil {\n\treturn u\n}\nreturn nil", "return u", TestName = "Own value: returned, or nil behind it")]
  [TestCase("if u == nil {\n\treturn nil\n}\nreturn u", "return u", TestName = "Own value: nil returned, or the value behind it")]
  [TestCase("a++\nif u != nil {\n\treturn u\n} else {\n\treturn nil\n}", "a++\nreturn u", TestName = "Own value: returned in both arms")]
  [TestCase("var t *T\na++\nt = g(a)\nif t != nil {\n\treturn t\n}\nreturn nil", "a++\nreturn g(a)", TestName = "Own value: the variable in front goes too, declared apart")]
  [TestCase("t := g(a)\nif t != nil {\n\treturn t\n}\nreturn nil", "return g(a)", TestName = "Own value: the variable in front goes too, declared with it")]
  [TestCase("a++\nt := g(a)\nif t != nil {\n\treturn t\n}\nreturn nil", "a++\nreturn g(a)", TestName = "Own value: the variable in front goes too, behind a statement")]
  [TestCase("t := g(a)\nh(t)\nif t != nil {\n\treturn t\n}\nreturn nil", "t := g(a)\nh(t)\nreturn t", TestName = "Own value: another use in front keeps the variable")]
  [TestCase("t := g(a)\ndefer func() {\n\th(t)\n}()\nt = g(1)\nif t != nil {\n\treturn t\n}\nreturn nil", "t := g(a)\ndefer func() {\n\th(t)\n}()\nt = g(1)\nreturn t", TestName = "Own value: a variable of a closure stays")]
  [TestCase("var t *T\nh(t)\nt = g(a)\nif t != nil {\n\treturn t\n}\nreturn nil", "var t *T\nh(t)\nt = g(a)\nreturn t", TestName = "Own value: a variable read before stays")]
  [TestCase("var t *T\nt = g(t)\nif t != nil {\n\treturn t\n}\nreturn nil", "var t *T\nt = g(t)\nreturn t", TestName = "Own value: a variable read in its value stays")]
  [TestCase("w := g(a)\nif u != nil {\n\treturn u\n}\nreturn nil", "w := g(a)\nreturn u", TestName = "Own value: another variable in front stays")]
  [TestCase("t += 1\nif t != 0 {\n\treturn t\n}\nreturn 0", "t += 1\nreturn t", TestName = "Own value: a step in front stays")]
  [TestCase("t = g(a)\n// of the source\nif t != nil {\n\treturn t\n}\nreturn nil", "t = g(a)\n// of the source\nreturn t", TestName = "Own value: a comment between the two keeps the variable")]
  [TestCase("g := func(x []int32) []int32 {\n\tif x != nil {\n\t\treturn x\n\t}\n\treturn nil\n}\nreturn g(b)", "g := func(x []int32) []int32 {\n\treturn x\n}\nreturn g(b)", TestName = "Own value: a closure, whose result is a slice")]
  public void AChoiceOfOneValue_IsTheValue(string body, string expected) => Assert.That(Passed(GoOwnValues.Run, body), Is.EqualTo(expected));

  [TestCase("if a != 0 {\n\tr = a\n} else {\n\tr = 1\n}", TestName = "Choice stays: another constant")]
  [TestCase("if a != 0 {\n\tr = 0\n} else {\n\tr = a\n}", TestName = "Choice stays: the arms the other way round")]
  [TestCase("if a != 0 {\n\tr = b\n} else {\n\tr = 0\n}", TestName = "Choice stays: another variable")]
  [TestCase("if a != 0 {\n\tr = a\n} else {\n\tq = 0\n}", TestName = "Choice stays: another target")]
  [TestCase("if a != 0 {\n\tr = a\n}", TestName = "Choice stays: no other arm")]
  [TestCase("if a > 0 {\n\tr = a\n} else {\n\tr = 0\n}", TestName = "Choice stays: an order")]
  [TestCase("if a != c {\n\tr = a\n} else {\n\tr = c\n}", TestName = "Choice stays: two variables")]
  [TestCase("if a != 0.0 {\n\tr = a\n} else {\n\tr = 0.0\n}", TestName = "Choice stays: a floating-point constant")]
  [TestCase("if b[0] != 0 {\n\tr = b[0]\n} else {\n\tr = 0\n}", TestName = "Choice stays: an element")]
  [TestCase("if g(a) != 0 {\n\tr = g(a)\n} else {\n\tr = 0\n}", TestName = "Choice stays: a call")]
  [TestCase("if a != 0 {\n\tb[a] = a\n} else {\n\tb[a] = 0\n}", TestName = "Choice stays: into an element")]
  [TestCase("if a != 0 {\n\ta = a\n} else {\n\ta = 0\n}", TestName = "Choice stays: the variable itself")]
  [TestCase("if a != 0 {\n\t// of the source\n\tr = a\n} else {\n\tr = 0\n}", TestName = "Choice stays: a comment in the arm")]
  [TestCase("if a != 0 {\n\tr = a\n} else {\n\t// of the source\n\tr = 0\n}", TestName = "Choice stays: a comment in the other arm")]
  [TestCase("if a := g(1); a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", TestName = "Choice stays: declares the variable")]
  [TestCase("if u != nil {\n\treturn u\n}\na++\nreturn nil", TestName = "Choice stays: a statement in front of the other return")]
  [TestCase("if u != nil {\n\treturn u\n}", TestName = "Choice stays: nothing behind it")]
  [TestCase("if u != nil {\n\treturn u\n} else {\n\ta++\n}\nreturn nil", TestName = "Choice stays: the other arm goes on")]
  [TestCase("if u != nil {\n\treturn u\n}\n// of the source\nreturn nil", TestName = "Choice stays: a comment in front of the other return")]
  [TestCase("if a != 0 {\n\treturn a\n}\nreturn 1", TestName = "Choice stays: another value behind it")]
  public void AnotherChoice_Stays(string body) => Assert.That(Passed(GoOwnValues.Run, body), Is.EqualTo(body));

  [TestCase("any", false)]
  [TestCase("Shape", false)]
  [TestCase("[4]int32", false)]
  [TestCase("(*T, bool)", false)]
  [TestCase("*T", true)]
  [TestCase("[]int32", true)]
  [TestCase("map[string]int32", true)]
  [TestCase("func() int32", true)]
  public void ANilPointer_IsReturnedWhereTheResultHoldsIt(string result, bool isReturned) {
    const string Body = "if u != nil {\n\treturn u\n}\nreturn nil";
    Assert.That(Passed(GoOwnValues.Run, Body, result: result), Is.EqualTo(isReturned ? "return u" : Body));
  }

  [Test]
  public void AVariableOfAnotherType_KeepsTheChoiceOfNil() => Assert.Multiple(() => {
    const string Nil = "if u != nil {\n\tr = u\n} else {\n\tr = nil\n}";
    Assert.That(Passed(GoOwnValues.Run, Nil, givesType: false), Is.EqualTo(Nil));
    Assert.That(Passed(GoOwnValues.Run, "if a != 0 {\n\tr = a\n} else {\n\tr = 0\n}", givesType: false), Is.EqualTo("r = a"));
    Assert.That(Passed(GoOwnValues.Run, "var t *T\nt = g(a)\nif t != nil {\n\treturn t\n}\nreturn nil", givesType: false), Is.EqualTo("var t *T\nt = g(a)\nreturn t"));
  });

  [Test]
  public void ANumberWithNegativeZero_KeepsTheChoice() {
    const string Body = "if a != 0 {\n\tr = a\n} else {\n\tr = 0\n}";
    string Of(IrType type) => Passed(GoOwnValues.Run, Body, typed: expression => expression is GoIdent { Name: "a" } name ? name with { Type = type } : null);
    Assert.Multiple(() => {
      Assert.That(Of(IrType.F64), Is.EqualTo(Body));
      Assert.That(Of(IrType.F32), Is.EqualTo(Body));
      Assert.That(Of(IrType.I32), Is.EqualTo("r = a"));
    });
  }

  #endregion

  #region arms that do the same

  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\ta++\n}", "if a > 3 || a < 1 {\n\ta++\n}", TestName = "Joined arms: two")]
  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\ta++\n} else {\n\ta--\n}", "if a > 3 || a < 1 {\n\ta++\n} else {\n\ta--\n}", TestName = "Joined arms: two and another")]
  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\ta++\n} else if a == 2 {\n\ta++\n}", "if a > 3 || a < 1 || a == 2 {\n\ta++\n}", TestName = "Joined arms: three")]
  [TestCase("if a > 3 {\n\ta--\n} else if a < 1 {\n\ta++\n} else if a == 2 {\n\ta++\n}", "if a > 3 {\n\ta--\n} else if a < 1 || a == 2 {\n\ta++\n}", TestName = "Joined arms: the last two of three")]
  [TestCase("if a > 3 && b[0] > 1 {\n\ta++\n} else if a < 1 && b[0] > 2 {\n\ta++\n}", "if a > 3 && b[0] > 1 || a < 1 && b[0] > 2 {\n\ta++\n}", TestName = "Joined arms: conditions of two parts")]
  [TestCase("if t := b[0]; t > 3 {\n\ta++\n} else if t < 1 {\n\ta++\n}", "if t := b[0]; t > 3 || t < 1 {\n\ta++\n}", TestName = "Joined arms: the first declares")]
  [TestCase("if a > 3 {\n} else if a < 1 {\n} else {\n\ta--\n}", "if a > 3 || a < 1 {\n} else {\n\ta--\n}", TestName = "Joined arms: empty ones")]
  public void ArmsThatDoTheSame_AreOne(string body, string expected) => Assert.That(Passed(GoJoinedArms.Run, body), Is.EqualTo(expected));

  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\ta--\n}", TestName = "Arms stay: they differ")]
  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\ta--\n} else if a == 2 {\n\ta++\n}", TestName = "Arms stay: one between them")]
  [TestCase("if a > 3 {\n\ta++\n} else {\n\ta++\n}", TestName = "Arms stay: no condition of the second")]
  [TestCase("if a > 3 {\n\ta++\n} else if t := b[0]; t > 3 {\n\ta++\n}", TestName = "Arms stay: the second declares")]
  [TestCase("if a > 3 {\n\t// one\n\ta++\n} else if a < 1 {\n\ta++\n}", TestName = "Arms stay: a comment in the first")]
  [TestCase("if a > 3 {\n\ta++\n} else if a < 1 {\n\t// two\n\ta++\n}", TestName = "Arms stay: a comment in the second")]
  public void OtherArms_Stay(string body) => Assert.That(Passed(GoJoinedArms.Run, body), Is.EqualTo(body));

  #endregion

  #region declarations without a type

  [TestCase("var t string = \"a\"", "t := \"a\"", TestName = "Plain declaration: a string")]
  [TestCase("var t bool = true", "t := true", TestName = "Plain declaration: true")]
  [TestCase("var t bool = false", "t := false", TestName = "Plain declaration: false")]
  [TestCase("var t float64 = 1.5", "t := 1.5", TestName = "Plain declaration: a number")]
  [TestCase("var t float64 = -1.5", "t := -1.5", TestName = "Plain declaration: a negative number")]
  [TestCase("var t float64 = math.Float64frombits(0xFFF8000000000000)", "t := math.Float64frombits(0xFFF8000000000000)", TestName = "Plain declaration: the bits of a number")]
  [TestCase("// of the source\nvar t string = \"\"", "// of the source\nt := \"\"", TestName = "Plain declaration: keeps its comment")]
  [TestCase("switch a {\ncase 1:\n\tvar t string = \"a\"\n\th(t)\n}", "switch a {\ncase 1:\n\tt := \"a\"\n\th(t)\n}", TestName = "Plain declaration: in a clause")]
  [TestCase("g := func() string {\n\tvar t string = \"a\"\n\treturn t\n}", "g := func() string {\n\tt := \"a\"\n\treturn t\n}", TestName = "Plain declaration: in a closure")]
  public void AValueOfTheType_DeclaresTheVariable(string body, string expected) => Assert.That(Passed(GoPlainDeclarations.Run, body), Is.EqualTo(expected));

  [TestCase("var t float32 = 1.5")]
  [TestCase("var t int32 = 1")]
  [TestCase("var t any = \"a\"")]
  [TestCase("var t Text = \"a\"")]
  [TestCase("var t *string = nil")]
  [TestCase("var t string = NAME")]
  [TestCase("var t float64 = g(a)")]
  [TestCase("var t float64 = math.Sqrt(a)")]
  [TestCase("var t float64 = other.Float64frombits(a)")]
  [TestCase("var t float64 = -a")]
  [TestCase("var _ string = \"a\"")]
  [TestCase("var t, r string = \"a\", \"b\"")]
  [TestCase("var t = \"a\"")]
  [TestCase("var t string")]
  public void AnotherDeclaration_Stays(string body) => Assert.That(Passed(GoPlainDeclarations.Run, body), Is.EqualTo(body));

  #endregion

  #region an element appended to the list itself

  [TestCase("t := all\n*t = append(*t, a)", "*all = append(*all, a)", TestName = "Held list: a variable")]
  [TestCase("a++\nt := u.list.nodes\n*t = append(*t, -1)\na--", "a++\n*u.list.nodes = append(*u.list.nodes, -1)\na--", TestName = "Held list: a field of a field")]
  [TestCase("t := u.list\n*t = append(*t, uint8(a), u.x, len(b), \"s\"+w)", "*u.list = append(*u.list, uint8(a), u.x, len(b), \"s\"+w)", TestName = "Held list: values that write nothing")]
  [TestCase("t := all\n*t = append(*t, b[a], b[0]/a)", "*all = append(*all, b[a], b[0]/a)", TestName = "Held list: an element, a variable")]
  [TestCase("t := all\n*t = append(*t, b...)", "*all = append(*all, b...)", TestName = "Held list: a list of values")]
  [TestCase("// of the source\nt := all\n*t = append(*t, a)", "// of the source\n*all = append(*all, a)", TestName = "Held list: keeps the comment")]
  [TestCase("t := all\n*t = append(*t, (*t)[0])", "*all = append(*all, (*all)[0])", TestName = "Held list: one of its own")]
  public void AListHeldForAnAppend_IsNamedItself(string body, string expected) => Assert.That(Passed(GoHeldPlaces.Run, body), Is.EqualTo(expected));

  [TestCase("t := all\n*t = append(*t, g(a))", TestName = "Held list stays: a call")]
  [TestCase("t := all\n*t = append(*t, u.next())", TestName = "Held list stays: a method")]
  [TestCase("t := all\n*t = append(*t, func() {\n})", TestName = "Held list stays: a closure")]
  [TestCase("t := u.list\n*t = append(*t, b[a])", TestName = "Held list stays: an element, a field")]
  [TestCase("t := u.list\n*t = append(*t, b[1:]...)", TestName = "Held list stays: a part, a field")]
  [TestCase("t := u.list\n*t = append(*t, a/w)", TestName = "Held list stays: a division, a field")]
  [TestCase("t := u.list\n*t = append(*t, a<<w)", TestName = "Held list stays: a shift, a field")]
  [TestCase("t := all\n*t = append(*t, a)\nh(t)", TestName = "Held list stays: read behind it")]
  [TestCase("t := all\na++\n*t = append(*t, a)", TestName = "Held list stays: a statement between")]
  [TestCase("t := all\n// of the source\n*t = append(*t, a)", TestName = "Held list stays: a comment between")]
  [TestCase("t := g(a)\n*t = append(*t, a)", TestName = "Held list stays: a call gives it")]
  [TestCase("t := all\n*r = append(*t, a)", TestName = "Held list stays: appended to another")]
  [TestCase("t := all\n*t = append(*r, a)", TestName = "Held list stays: another appended to")]
  [TestCase("t := all\n*t = append(b, a)", TestName = "Held list stays: a list without a pointer")]
  [TestCase("t := all\n*t = b", TestName = "Held list stays: another value")]
  [TestCase("t = all\n*t = append(*t, a)", TestName = "Held list stays: the variable is an older one")]
  public void AnotherUseOfTheList_KeepsTheVariable(string body) => Assert.That(Passed(GoHeldPlaces.Run, body), Is.EqualTo(body));

  #endregion

  private static readonly Func<GoFile, GoFile>[] _passes = [GoOwnValues.Run, GoJoinedArms.Run, GoPlainDeclarations.Run, GoHeldPlaces.Run];

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.Multiple(() => {
    const string Body = "var t string = \"a\"\nif a > 3 {\n\ta++\n} else if a < 1 {\n\ta++\n}\nr := all\n*r = append(*r, a)\nif u != nil {\n\treturn u\n}\nreturn nil";
    foreach (var pass in _passes) {
      Assert.That(Passed(pass, Body, isHelper: true), Is.EqualTo(Body));
      Assert.That(Passed(pass, Body), Is.Not.EqualTo(Body));
    }
  });

  [Test]
  public void ATree_IsAskedFor() => Assert.Multiple(() => {
    foreach (var pass in _passes)
      Assert.That(() => pass(null!), Throws.InstanceOf<ArgumentNullException>());
  });

}
