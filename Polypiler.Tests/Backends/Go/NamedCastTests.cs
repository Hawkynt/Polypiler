using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The class of an object asked for once (#4043). <c>be-go-casts.feature</c> runs packages with such casts.
/// </summary>
[TestFixture]
public sealed class NamedCastTests {

  private const string Test = "func plyAAsDog(o *A) *Dog {\n\tif o == nil {\n\t\treturn nil\n\t}\n\tswitch d := o.Object().(type) {\n\tcase *Dog:\n\t\treturn d\n\t}\n\treturn nil\n}\n";

  private const string Cast = "func plyAToDog(o *A) *Dog {\n\td := plyAAsDog(o)\n\tif d == nil && o != nil {\n\t\tpanic(\"invalid cast\")\n\t}\n\treturn d\n}\n";

  private const string Others = "func plyAAsI(o *A) I {\n\tswitch d := o.Object().(type) {\n\tcase *Dog:\n\t\treturn d\n\t}\n\treturn nil\n}\n\nfunc plyIsText(o any) bool {\n\t_, is := o.(string)\n\treturn is\n}\n\nfunc plyAsUpper(o *A) *B {\n\treturn &o.B\n}\n\nfunc plyCounted(o *A) *Cat {\n\tcount(o)\n\treturn o.Object().(*Cat)\n}\n";

  private static string Passed(string body, string own = "", bool isHelper = false, string casts = Test + "\n" + Cast + "\n" + Others) {
    var read = GoSyntaxReader.ReadFile("package p\n\nfunc F(a, b *A, k int32, c []*A) (z int32) {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\nvar all *A\n\nconst limit = 3\n" + own + "\n" + casts);
    var tree = read with { Declarations = [.. read.Declarations.Select((declaration, index) => declaration with { IsHelper = index == 0 ? isHelper : declaration is GoFuncDecl { Name: var name } && name.StartsWith("ply", StringComparison.Ordinal) })] };
    var text = GoPrinter.Print(GoNamedCasts.Run(tree).Declarations[0]);
    return string.Join('\n', text.TrimEnd('\n').Split('\n')[1..^1].Select(line => line.StartsWith('\t') ? line[1..] : line));
  }

  [TestCase("if plyAAsDog(a) != nil {\n\th(plyAToDog(a).N)\n\th(plyAToDog(a).M)\n}", "if dog := plyAAsDog(a); dog != nil {\n\th(dog.N)\n\th(dog.M)\n}", TestName = "Named cast: a test and the casts of its block")]
  [TestCase("if plyAAsDog(a) != nil && plyAToDog(a).N > 3 {\n\th(k)\n}", "if dog := plyAAsDog(a); dog != nil && dog.N > 3 {\n\th(k)\n}", TestName = "Named cast: a test in front of a condition that casts")]
  [TestCase("if plyAAsDog(a) != nil && k > 3 && k < 9 {\n\th(plyAAsDog(a) != nil)\n}", "if dog := plyAAsDog(a); dog != nil && k > 3 && k < 9 {\n\th(dog != nil)\n}", TestName = "Named cast: the same test again")]
  [TestCase("if k > 3 {\n\th(k)\n} else if plyAAsDog(a) != nil {\n\th(plyAToDog(a).N)\n} else {\n\th(plyAToDog(b).N, plyAToDog(b).M)\n}", "if k > 3 {\n\th(k)\n} else if dog := plyAAsDog(a); dog != nil {\n\th(dog.N)\n} else {\n\tdog2 := plyAToDog(b)\n\th(dog2.N, dog2.M)\n}", TestName = "Named cast: a further arm, two variables")]
  [TestCase("plyAToDog(a).N = 1\nplyAToDog(a).M = 2\nh(k)", "dog := plyAToDog(a)\ndog.N = 1\ndog.M = 2\nh(k)", TestName = "Named cast: two fields written")]
  [TestCase("k = 2\n\n// of the source\nplyAToDog(a).N += 1\nfor k > 3 {\n\th(plyAToDog(a).M)\n\tk--\n}", "k = 2\n\n// of the source\ndog := plyAToDog(a)\ndog.N += 1\nfor k > 3 {\n\th(dog.M)\n\tk--\n}", TestName = "Named cast: read in a loop, the comment in front")]
  [TestCase("plyAToDog(a).N++\nh(plyAToDog(a).M)\na = b\nh(plyAToDog(a).N)\nh(plyAToDog(a).M)", "dog := plyAToDog(a)\ndog.N++\nh(dog.M)\na = b\ndog2 := plyAToDog(a)\nh(dog2.N)\nh(dog2.M)", TestName = "Named cast: another object in the variable")]
  [TestCase("x := plyAToDog(a).N\ny := *plyAToDog(a).P\nh(x, y)", "dog := plyAToDog(a)\nx := dog.N\ny := *dog.P\nh(x, y)", TestName = "Named cast: in declarations")]
  [TestCase("if -plyAToDog(a).L[k:][2] > 3 {\n\th(k)\n}\nreturn plyAToDog(a).N", "dog := plyAToDog(a)\nif -dog.L[k:][2] > 3 {\n\th(k)\n}\nreturn dog.N", TestName = "Named cast: first in a condition")]
  [TestCase("return plyAToDog(a).Sum(k) + plyAToDog(a).N", "dog := plyAToDog(a)\nreturn dog.Sum(k) + dog.N", TestName = "Named cast: twice in one result")]
  [TestCase("for _, v := range c {\n\tif plyAAsDog(v) != nil {\n\t\th(plyAToDog(v).N)\n\t}\n}", "for _, v := range c {\n\tif dog := plyAAsDog(v); dog != nil {\n\t\th(dog.N)\n\t}\n}", TestName = "Named cast: the variable of a range")]
  [TestCase("switch k {\ncase 1:\n\tk = plyAToDog(a).N\n\tk = plyAToDog(a).M\n}\n{\n\th(plyAToDog(b).N)\n\th(plyAToDog(b).M)\n}", "switch k {\ncase 1:\n\tdog := plyAToDog(a)\n\tk = dog.N\n\tk = dog.M\n}\n{\n\tdog2 := plyAToDog(b)\n\th(dog2.N)\n\th(dog2.M)\n}", TestName = "Named cast: in a clause and a block")]
  [TestCase("outer:\nfor {\n\tif plyAAsDog(a) != nil {\n\t\th(plyAToDog(a).N)\n\t\tcontinue outer\n\t}\n}", "outer:\nfor {\n\tif dog := plyAAsDog(a); dog != nil {\n\t\th(dog.N)\n\t\tcontinue outer\n\t}\n}", TestName = "Named cast: in a loop with a label")]
  [TestCase("g := func(x *A) int32 {\n\treturn plyAToDog(x).N + plyAToDog(x).M\n}\nh(g(a))", "g := func(x *A) int32 {\n\tdog := plyAToDog(x)\n\treturn dog.N + dog.M\n}\nh(g(a))", TestName = "Named cast: in a closure")]
  [TestCase("if plyAAsI(a) != nil {\n\th(plyAAsI(a))\n}", "if i := plyAAsI(a); i != nil {\n\th(i)\n}", TestName = "Named cast: an interface")]
  [TestCase("x := plyAToDog(a)\nh(x.N)\nif k > 3 {\n\th(plyAToDog(a).M)\n}\ny := plyAToDog(a)\nh(y)", "x := plyAToDog(a)\nh(x.N)\nif k > 3 {\n\th(x.M)\n}\ny := x\nh(y)", TestName = "Named cast: a variable that holds the object")]
  [TestCase("x := &NewDog(a, c[k]).A\nif plyAAsDog(a) != nil {\n\th(plyAToDog(a).N, x)\n}", "x := &NewDog(a, c[k]).A\nif dog := plyAAsDog(a); dog != nil {\n\th(dog.N, x)\n}", TestName = "Named cast: an address of what a call of the variable gives")]
  public void AClass_IsAskedForOnce(string body, string expected) => Assert.That(Passed(body), Is.EqualTo(expected));

  [TestCase("plyAToDog(a).N = 1", TestName = "Cast stays: one alone")]
  [TestCase("if plyAAsDog(a) != nil {\n\th(k)\n}", TestName = "Cast stays: a block that does not cast")]
  [TestCase("if plyAAsDog(a) != nil {\n\ta = b\n\th(plyAToDog(a).N)\n}", TestName = "Cast stays: the variable written in the block")]
  [TestCase("if plyAAsDog(a) == nil {\n\th(plyAToDog(a).N)\n}", TestName = "Cast stays: a test for none")]
  [TestCase("if k > 3 && plyAAsDog(a) != nil {\n\th(plyAToDog(a).N)\n}", TestName = "Cast stays: a test behind another")]
  [TestCase("if x := h(k); plyAAsDog(a) != nil {\n\th(plyAToDog(a).N, x)\n}", TestName = "Cast stays: an if with a statement of its own")]
  [TestCase("plyAToDog(a).N = 1\na = b\nplyAToDog(a).M = 2", TestName = "Cast stays: the variable written in between")]
  [TestCase("h(h(k), plyAToDog(a).N)\nh(k)\nk = h(k) + plyAToDog(a).M", TestName = "Cast stays: a call in front of it")]
  [TestCase("h(plyAToDog(all).N)\nh(plyAToDog(all).M)", TestName = "Cast stays: a variable of the package")]
  [TestCase("h(plyAToDog(c[0]).N)\nh(plyAToDog(c[0]).M)", TestName = "Cast stays: an element")]
  [TestCase("g := func() {\n\ta = b\n}\nh(plyAToDog(a).N)\ng()\nh(plyAToDog(a).M)", TestName = "Cast stays: a variable a closure holds")]
  [TestCase("q := &a\nh(plyAToDog(a).N, q)\nh(plyAToDog(a).M)", TestName = "Cast stays: a variable with an address")]
  [TestCase("q := &a.L[0]\nh(plyAToDog(a).N, q)\nh(plyAToDog(a).M)", TestName = "Cast stays: a variable whose part has an address")]
  [TestCase("q := &(*a).B\nh(plyAToDog(a).N, q)\nh(plyAToDog(a).M)", TestName = "Cast stays: a variable whose object has an address")]
  [TestCase("x := plyAToDog(a)\nx = d\nh(plyAToDog(a).M)", TestName = "Cast stays: the name of its own written")]
  [TestCase("x := plyAToDog(a)\ng := func() {\n\tx = d\n}\ng()\nh(plyAToDog(a).M)", TestName = "Cast stays: the name of its own held by a closure")]
  [TestCase("{\n\ta := plyAToDog(a)\n\th(a.N, plyAToDog(a).M)\n}", TestName = "Cast stays: a name that hides the variable")]
  [TestCase("h(plyAToDog(a).N)\nh(plyAToDog(a).M)\ngoto end\nend:\nh(k)", TestName = "Cast stays: a jump")]
  [TestCase("h(plyCounted(a).N)\nh(plyCounted(a).M)\nh(plyAsUpper(a).N)\nh(plyAsUpper(a).M)", TestName = "Cast stays: helpers that do more, or no test")]
  [TestCase("k, k = plyAToDog(a).N, plyAToDog(a).M\nreturn", TestName = "Cast stays: two places at once")]
  public void ACastThatIsNoneTwice_Stays(string body) => Assert.That(Passed(body), Is.EqualTo(body));

  [TestCase("var dog int32", TestName = "Name taken: a variable of the package")]
  [TestCase("const dog = 3", TestName = "Name taken: a constant")]
  [TestCase("type dog struct {\n}", TestName = "Name taken: a type")]
  [TestCase("func dog() {\n}", TestName = "Name taken: a function")]
  public void ANameOfThePackage_IsNotHidden(string own) => Assert.That(Passed("h(plyAToDog(a).N, plyAToDog(a).M)", "\n" + own + "\n"), Does.StartWith("dog2 := plyAToDog(a)\n"));

  [Test]
  public void ANameOfTheFunction_IsNotTaken() => Assert.That(Passed("dog := h(k)\nh(plyAToDog(a).N, plyAToDog(a).M, dog)"), Is.EqualTo("dog := h(k)\ndog2 := plyAToDog(a)\nh(dog2.N, dog2.M, dog)"));

  [Test]
  public void AHelper_StaysAsItIsWritten() => Assert.That(Passed("h(plyAToDog(a).N, plyAToDog(a).M)", isHelper: true), Is.EqualTo("h(plyAToDog(a).N, plyAToDog(a).M)"));

  [Test]
  public void APackageWithoutCasts_IsTheSameTree() {
    var tree = GoSyntaxReader.ReadFile("package p\n\nfunc F() {\n}\n");
    Assert.That(GoNamedCasts.Run(tree), Is.SameAs(tree));
    Assert.That(() => GoNamedCasts.Run(null!), Throws.ArgumentNullException);
  }

}
