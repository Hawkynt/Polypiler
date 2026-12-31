using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Variables that hold what another one holds (#3994), negations inside a condition (#3995), literals behind a comparison (#4200) and an <c>if</c> around
/// nothing (#3996). <c>be-go-null.feature</c> runs packages with all three.
/// </summary>
[TestFixture]
public sealed class CopiedNameTests {

  private const string Declarations = "\n\nvar all []int32\n\nfunc plyAAsB(o *A) *B {\n\tif o == nil {\n\t\treturn nil\n\t}\n\tswitch d := o.Object().(type) {\n\tcase *B:\n\t\treturn d\n\t}\n\treturn nil\n}\n\nfunc plyCount(o *A) int32 {\n\tif o == nil {\n\t\treturn 0\n\t}\n\tcount++\n\treturn 1\n}\n\nfunc plyNotNil(o *A) *A {\n\tpanic(o)\n}\n";

  private static readonly IrType _object = IrType.Object(new IrClassType("A"));

  /// <summary>The body of a function behind a pass, its variables all of one type.</summary>
  private static string Passed(Func<GoFile, GoFile> pass, string body, IrType? type, bool isHelper = false, string head = "func F(u *A, a, k int32, b []int32) (z int32)") {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + head + " {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}" + Declarations);
    var function = (GoFuncDecl)read.Declarations[0];
    var typed = function with { IsHelper = isHelper, Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, expression => expression is GoIdent name ? name with { Type = type } : null) };
    var tree = read with { Declarations = [typed, .. read.Declarations.Skip(1).Select(declaration => declaration with { IsHelper = true })] };
    var text = GoPrinter.Print(pass(tree).Declarations[0]);
    return string.Join('\n', text.TrimEnd('\n').Split('\n')[1..^1].Select(line => line[1..]));
  }

  private static string Named(string body, IrType? type = null) => Passed(GoCopiedNames.Run, body, type ?? IrType.I32);

  private static string Plain(string body, IrType? type = null) => Passed(GoPlainConditions.Run, body, type ?? IrType.I32);

  #region variables that hold what another one holds

  [TestCase("t := k\nk++\na = b[t]\nh(k)", "a = b[k]\nk++\nh(k)", TestName = "Copied name: read in front of a step up")]
  [TestCase("t3 := k\nk--\nh(b[t3], t3)", "h(b[k], k)\nk--", TestName = "Copied name: read twice by one call, a step down")]
  [TestCase("t3 := k\nk++\nvar x int32 = b[t3]\nh(x)", "var x int32 = b[k]\nk++\nh(x)", TestName = "Copied name: read by a declaration")]
  [TestCase("t1 := k\nk++\nt2 := a\na++\nh(t1, t2)", "h(k, a)\nk++\na++", TestName = "Copied name: two steps in front of one call")]
  [TestCase("t := b[a]\nh(t)\nkey := t\nkey += 2\nh(key)", "key := b[a]\nh(key)\nkey += 2\nh(key)", TestName = "Copied name: a temporary named later")]
  [TestCase("var t int32\nif a > 3 {\n\tt = b[0]\n}\nh(a)\nkey := t\nh(key)", "var key int32\nif a > 3 {\n\tkey = b[0]\n}\nh(a)\nh(key)", TestName = "Copied name: a temporary declared apart")]
  [TestCase("v := b[a]\nt := v\nh(t)\nt++\nh(t)", "v := b[a]\nh(v)\nv++\nh(v)", TestName = "Copied name: a temporary for a variable nothing reads any more")]
  [TestCase("t1 := b[a]\nt2 := t1\nh(t2)\nt3 := t2\nh(t3)", "t1 := b[a]\nh(t1)\nh(t1)", TestName = "Copied name: a copy of a copy")]
  [TestCase("a2 := a\nfor i := range b {\n\th(a2, i)\n}\nh(a)", "for i := range b {\n\th(a, i)\n}\nh(a)", TestName = "Copied name: a parameter, read in a loop")]
  [TestCase("p--\nt := k\nif t == 3 {\n\th(t)\n}\nk--\nh(k)", "p--\nif k == 3 {\n\th(k)\n}\nk--\nh(k)", TestName = "Copied name: written behind the last read")]
  [TestCase("g := func(x int32) int32 {\n\tt := x\n\tx++\n\ty := b[t]\n\treturn y + x\n}\nh(g(a))", "g := func(x int32) int32 {\n\ty := b[x]\n\tx++\n\treturn y + x\n}\nh(g(a))", TestName = "Copied name: in a closure")]
  [TestCase("switch a {\ncase 1:\n\tt := k\n\tk++\n\th(t)\n}", "switch a {\ncase 1:\n\th(k)\n\tk++\n}", TestName = "Copied name: in a clause")]
  public void ACopyOfAVariable_IsTheVariable(string body, string expected) => Assert.That(Named(body), Is.EqualTo(expected));

  [TestCase("t := k\nk++\nh(t, k)", TestName = "Copy stays: the reader names the variable")]
  [TestCase("t := k\nk++\nh(t)\nh(t)", TestName = "Copy stays: read twice behind the step")]
  [TestCase("t := k\nk++\nif t > 3 {\n\th(a)\n}", TestName = "Copy stays: read by a choice behind the step")]
  [TestCase("t := k\nk++\nt += b[0]\nh(k)", TestName = "Copy stays: written behind the step")]
  [TestCase("t := k\nk++\n// of the source\nh(t)", TestName = "Copy stays: a comment on the reader")]
  [TestCase("t := k\n// of the source\nk++\nh(t)", TestName = "Copy stays: a comment on the step")]
  [TestCase("t := k\nk++\npanic(t)", TestName = "Copy stays: read by a panic")]
  [TestCase("t := k\nk += 2\nh(t)", TestName = "Copy stays: another step")]
  [TestCase("t := k\na++\nk++\nh(t)", TestName = "Copy stays: a statement between, the variable written")]
  [TestCase("t := k\nk++\nh(a)\nh(t)", TestName = "Copy stays: another reader")]
  [TestCase("old := k\nk++\nh(old)", TestName = "Copy stays: a name of the source, in front of a step")]
  [TestCase("old := k\nh(old)", TestName = "Copy stays: a name of the source")]
  [TestCase("k2 := a\nh(k2)", TestName = "Copy stays: a number behind another name")]
  [TestCase("// of the source\nt := k\nh(t)", TestName = "Copy stays: a comment")]
  [TestCase("t := k\nfor i := range b {\n\th(t, i)\n\tk = i\n}", TestName = "Copy stays: the variable written in the loop that reads it")]
  [TestCase("t := k\nfor k = range b {\n\th(t)\n}", TestName = "Copy stays: the variable of a range")]
  [TestCase("t := k\nfor _, k = range b {\n\th(t)\n}", TestName = "Copy stays: the second variable of a range")]
  [TestCase("t := k\nif a > 3 {\n\tk := b[0]\n\th(t, k)\n}", TestName = "Copy stays: another variable of the name")]
  [TestCase("t := k\nt--\nh(t, k)", TestName = "Copy stays: the copy is written")]
  [TestCase("t := k\nh(&k, t)", TestName = "Copy stays: the address of the variable")]
  [TestCase("t := k\nh(&t)", TestName = "Copy stays: the address of the copy")]
  [TestCase("t := k\ng := func() {\n\tk++\n}\ng()\nh(t)", TestName = "Copy stays: a closure writes the variable")]
  [TestCase("g := func() {\n\tt := k\n\tk++\n\th(t)\n}\ng()", TestName = "Copy stays: a variable from outside of the closure")]
  [TestCase("t := all\nh(t)", TestName = "Copy stays: a variable of the package")]
  [TestCase("t := z\nz++\nh(t)", TestName = "Copy stays: a named result")]
  [TestCase("t := k\nh(&P{k: 1}, t)", TestName = "Copy stays: a field of the name")]
  [TestCase("key := b[0]\nt := key\nh(key)\nt++\nh(t)", TestName = "Copy stays: both read, one written")]
  [TestCase("var t int32\nh(key)\nkey := t\nkey++\nh(key)", TestName = "Copy stays: another variable of the name in front")]
  [TestCase("t := b[0]\nif a > 3 {\n\tt := b[1]\n\th(t)\n}\nkey := t\nh(key)", TestName = "Copy stays: another temporary of the name")]
  [TestCase("t := b[0]\nt2 := t\nt2++\nif a > 3 {\n\tt2 := b[1]\n\th(t2)\n}\nh(t2)", TestName = "Copy stays: another copy of the name")]
  public void AnotherCopy_Stays(string body) => Assert.That(Named(body), Is.EqualTo(body));

  [Test]
  public void OnlyAVariableThatHoldsOneValue_IsNamedItself() => Assert.Multiple(() => {
    const string Body = "t := k\nh(t)";
    foreach (var type in new[] { IrType.Bool, IrType.U8, IrType.F64, IrType.String, IrType.BigInt, IrType.Array(IrType.U8), IrType.List(IrType.I32), _object })
      Assert.That(Named(Body, type), Is.EqualTo("h(k)"), type.ToString());

    Assert.That(Passed(GoCopiedNames.Run, Body, null), Is.EqualTo(Body), "no type");
    Assert.That(Named(Body, IrType.Struct(new IrStructType("S", []))), Is.EqualTo(Body), "a struct");
    Assert.That(Named(Body, IrType.Optional(IrType.I32)), Is.EqualTo(Body), "an optional");
  });

  [Test]
  public void AReceiver_IsAParameter() => Assert.That(Passed(GoCopiedNames.Run, "t := s\nh(t)", _object, head: "func (s *A) F()"), Is.EqualTo("h(s)"));

  #endregion

  #region literals behind a comparison

  [TestCase("if 0 == len(b) {\n\th(a)\n}", "if len(b) == 0 {\n\th(a)\n}", TestName = "Literal behind: a length")]
  [TestCase("if 1 != a+k {\n\th(a)\n}", "if a+k != 1 {\n\th(a)\n}", TestName = "Literal behind: a sum")]
  [TestCase("if -1 == a || 0.5 == g(a) {\n\th(a)\n}", "if a == -1 || g(a) == 0.5 {\n\th(a)\n}", TestName = "Literal behind: a negative number and a float")]
  [TestCase("if !(\"x\" == s(a)) {\n\th(a)\n}", "if s(a) != \"x\" {\n\th(a)\n}", TestName = "Literal behind: a text in a negation")]
  [TestCase("h(0 == a&(k&7))", "h(a&(k&7) == 0)", TestName = "Literal behind: a value")]
  [TestCase("if 0 == b[t(0 == k)] {\n\th(a)\n}", "if b[t(k == 0)] == 0 {\n\th(a)\n}", TestName = "Literal behind: a comparison in the other side")]
  public void ALiteralInFront_GoesBehind(string body, string expected) => Assert.That(Plain(body), Is.EqualTo(expected));

  [TestCase("if 0 <= a && 3 > k {\n\th(a)\n}", TestName = "Literal in front stays: an order")]
  [TestCase("if 0 < a && 3 >= k {\n\th(a)\n}", TestName = "Literal in front stays: another order")]
  [TestCase("if 0 == 1 {\n\th(a)\n}", TestName = "Literal in front stays: one on each side")]
  [TestCase("if a == 0 || a == k {\n\th(a)\n}", TestName = "No literal in front")]
  public void AnyOtherComparison_Stays(string body) => Assert.That(Plain(body), Is.EqualTo(body));

  [Test]
  public void ALiteralInFrontInAHelper_Stays() => Assert.That(Passed(GoPlainConditions.Run, "if 0 == a {\n\th(a)\n}", IrType.I32, true), Is.EqualTo("if 0 == a {\n\th(a)\n}"));

  #endregion

  #region negations

  [TestCase("r = !(t != nil && *t != \"\")", "r = t == nil || *t == \"\"", TestName = "Negation: of two comparisons")]
  [TestCase("r = !(a < 1 || a >= k)", "r = a >= 1 && a < k", TestName = "Negation: of an order of integers")]
  [TestCase("r = !(a <= 1 || a > k)", "r = a > 1 && a <= k", TestName = "Negation: of the other two orders")]
  [TestCase("r = !(a == 1 && ok)", "r = a != 1 || !ok", TestName = "Negation: one ! as before")]
  [TestCase("r = !(!ok && !g(a))", "r = ok || g(a)", TestName = "Negation: of negations")]
  [TestCase("r = !!ok", "r = ok", TestName = "Negation: twice")]
  [TestCase("r = !(a == 1)", "r = a != 1", TestName = "Negation: of one comparison")]
  [TestCase("r = !(a == 1 || a == 2 && k == 3)", "r = a != 1 && (a != 2 || k != 3)", TestName = "Negation: of both operators")]
  [TestCase("r = ok || !(a == 1 && k == 3)", "r = ok || a != 1 || k != 3", TestName = "Negation: without parentheses that change nothing")]
  [TestCase("r = g(!(a == 1 && k == 3))", "r = g(a != 1 || k != 3)", TestName = "Negation: in an argument")]
  [TestCase("if !(a == 1 && k == 3) {\n\th(a)\n}", "if a != 1 || k != 3 {\n\th(a)\n}", TestName = "Negation: in a condition")]
  public void ANegation_GoesInside(string body, string expected) => Assert.That(Plain(body), Is.EqualTo(expected));

  [TestCase("r = !(ok && g(a))")]
  [TestCase("r = !ok")]
  [TestCase("r = ok == true")]
  [TestCase("r = a == 1 && ok")]
  public void AnotherCondition_Stays(string body) => Assert.That(Plain(body), Is.EqualTo(body));

  [Test]
  public void AnOrderOfFloats_KeepsItsNegation() => Assert.Multiple(() => {
    Assert.That(Plain("r = !(a < k)", IrType.F64), Is.EqualTo("r = !(a < k)"));
    Assert.That(Passed(GoPlainConditions.Run, "r = !(a < k)", null), Is.EqualTo("r = !(a < k)"), "of an unknown type");
    Assert.That(Plain("r = !(a == k)", IrType.F64), Is.EqualTo("r = a != k"));
  });

  [TestCase("r = ok == true", "r = ok")]
  [TestCase("r = ok != false", "r = ok")]
  [TestCase("r = ok == false", "r = !ok")]
  [TestCase("r = ok != true", "r = !ok")]
  [TestCase("r = ok == other", "r = ok == other")]
  public void ATruthValue_IsNotComparedWithAConstant(string body, string expected) => Assert.That(Plain(body, IrType.Bool), Is.EqualTo(expected));

  #endregion

  #region choices around nothing

  [TestCase("h(a)\nif plyAAsB(u) != nil {\n}\nh(k)", "h(a)\nh(k)", TestName = "Empty choice: the class of an object")]
  [TestCase("h(a)\nif a > 3 && !(k == 1) {\n} else {\n}", "h(a)", TestName = "Empty choice: two empty arms")]
  [TestCase("if a > 3 {\n\tif k != 0 || k < 1 {\n\t}\n}\nh(a)", "h(a)", TestName = "Empty choice: around another")]
  [TestCase("if !ok || r == \"x\" || u == nil || w == 1.5 && w <= 2.5 {\n}\nh(a)", "h(a)", TestName = "Empty choice: compared with constants of every kind")]
  [TestCase("if a == 3 {\n} else {\n\th(a)\n}", "if a != 3 {\n\th(a)\n}", TestName = "Empty choice: only the other arm")]
  [TestCase("if g(a) {\n} else {\n\th(a)\n}", "if !g(a) {\n\th(a)\n}", TestName = "Empty choice: only the other arm, a call asks")]
  public void AChoiceAroundNothing_Goes(string body, string expected) => Assert.That(Plain(body), Is.EqualTo(expected));

  [TestCase("if g(a) {\n}", TestName = "Empty choice stays: a call")]
  [TestCase("if u.next() {\n}", TestName = "Empty choice stays: a method")]
  [TestCase("if plyCount(u) != 0 {\n}", TestName = "Empty choice stays: a helper that writes")]
  [TestCase("if plyNotNil(u) != nil {\n}", TestName = "Empty choice stays: a helper that panics")]
  [TestCase("if plyAAsB(g(a)) != nil {\n}", TestName = "Empty choice stays: a call in the argument")]
  [TestCase("if u.x == 0 {\n}", TestName = "Empty choice stays: a field, whose object may be nil")]
  [TestCase("if a > 1 && g(a) {\n}", TestName = "Empty choice stays: a call beside a comparison")]
  [TestCase("if g(a) == nil || a > 1 {\n}", TestName = "Empty choice stays: a call compared, in front of another test")]
  [TestCase("if b[a] == 0 {\n}", TestName = "Empty choice stays: an element")]
  [TestCase("if a == k {\n}", TestName = "Empty choice stays: two values that may be interfaces")]
  [TestCase("if a/k > 1 {\n}", TestName = "Empty choice stays: a division")]
  [TestCase("x := g(a)\nif x > 1 {\n}", TestName = "Empty choice stays: the only reader of a variable")]
  [TestCase("if x := g(a); a > 1 {\n}", TestName = "Empty choice stays: a statement in front")]
  [TestCase("// of the source\nif a > 1 {\n}", TestName = "Empty choice stays: a comment")]
  [TestCase("if a > 1 {\n} else if k > 1 {\n\th(a)\n}", TestName = "Empty choice stays: another choice behind it")]
  public void AnotherChoice_Stays(string body) => Assert.That(Plain(body), Is.EqualTo(body));

  #endregion

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.Multiple(() => {
    const string Body = "t := k\nh(t)\nif !(a == 1 && k == 2) {\n}";
    foreach (var pass in new Func<GoFile, GoFile>[] { GoCopiedNames.Run, GoPlainConditions.Run }) {
      Assert.That(Passed(pass, Body, IrType.I32, isHelper: true), Is.EqualTo(Body));
      Assert.That(Passed(pass, Body, IrType.I32), Is.Not.EqualTo(Body));
      Assert.That(() => pass(null!), Throws.InstanceOf<ArgumentNullException>());
    }
  });

}
