using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Pointers to values made by <c>new</c> (#3942): the types of what they point to, which a constant has
/// not of itself, and the profiles that have no such <c>new</c>. <c>be-go-null.feature</c> runs the packages.
/// </summary>
[TestFixture]
public sealed class NewValueTests {

  /// <summary>What the pass makes of <c>&amp;[]type{value}[0]</c> in a function beside two constants.</summary>
  private static string Made(string type, string value, string index = "0", bool isHelper = false) {
    var read = GoSyntaxReader.ReadFile($"package p\n\nconst size = 8\n\nconst typed int32 = 8\n\nfunc F(x int32, s string, a []int32, y float64) *{type} {{\n\treturn &[]{type}{{{value}}}[{index}]\n}}\n");
    var tree = read with { Declarations = [.. read.Declarations.Select(declaration => declaration with { IsHelper = isHelper })] };
    var body = ((GoFuncDecl)GoNewValues.Run(tree).Declarations[^1]).Body;
    return GoPrinter.Print(((GoReturn)body.Statements[0]).Results[0]);
  }

  [TestCase("string", "\"a\"", "new(\"a\")")]
  [TestCase("string", "s", "new(s)")]
  [TestCase("string", "s + \"a\"", "new(s + \"a\")")]
  [TestCase("bool", "true", "new(true)")]
  [TestCase("bool", "x > 1", "new(x > 1)")]
  [TestCase("int32", "x", "new(x)")]
  [TestCase("int32", "typed", "new(typed)")]
  [TestCase("int32", "size + typed", "new(size + typed)")]
  [TestCase("int32", "a[1]", "new(a[1])")]
  [TestCase("int32", "-x", "new(-x)")]
  [TestCase("int32", "x + 1", "new(x + 1)")]
  [TestCase("int32", "1 + x", "new(1 + x)")]
  [TestCase("int32", "x << 2", "new(x << 2)")]
  [TestCase("int32", "int32(y)", "new(int32(y))")]
  [TestCase("int32", "min(x, 5)", "new(min(x, 5))")]
  [TestCase("float64", "1.5", "new(1.5)")]
  [TestCase("float64", "math.Floor(y)", "new(math.Floor(y))")]
  public void AValueWithTheType_IsGivenAsItIs(string type, string value, string expected) => Assert.That(Made(type, value), Is.EqualTo(expected));

  [TestCase("int32", "8", "new(int32(8))")]
  [TestCase("int32", "-8", "new(int32(-8))")]
  [TestCase("int32", "size", "new(int32(size))")]
  [TestCase("int32", "1 << 3", "new(int32(1 << 3))")]
  [TestCase("int32", "size * 2", "new(int32(size * 2))")]
  [TestCase("int32", "min(size, 5)", "new(int32(min(size, 5)))")]
  [TestCase("int32", "math.MaxInt32", "new(int32(math.MaxInt32))")]
  [TestCase("float64", "4", "new(float64(4))")]
  [TestCase("float64", "math.Pi", "new(float64(math.Pi))")]
  [TestCase("float32", "1.5", "new(float32(1.5))")]
  [TestCase("uint64", "8", "new(uint64(8))")]
  public void AConstantWithoutOne_IsConverted(string type, string value, string expected) => Assert.That(Made(type, value), Is.EqualTo(expected));

  [Test]
  public void AnotherElement_IsNoPointerToAValue() => Assert.That(Made("int32", "x, 2", "1"), Is.EqualTo("&[]int32{x, 2}[1]"));

  [Test]
  public void TwoElements_StayASlice() => Assert.That(Made("int32", "x, 2"), Is.EqualTo("&[]int32{x, 2}[0]"));

  [Test]
  public void AnElementWithAKey_StaysInItsSlice() => Assert.That(Made("int32", "2: x"), Is.EqualTo("&[]int32{2: x}[0]"));

  [Test]
  public void AHelper_IsWrittenSoAsWell() => Assert.That(Made("string", "\"\"", isHelper: true), Is.EqualTo("new(\"\")"));

  [Test]
  public void APointerInsideAPointedValue_IsMadeSoToo() {
    var tree = GoSyntaxReader.ReadFile("package p\n\nvar all = []*int32{&[]int32{1}[0], nil}\n\nfunc F(g func(*int32) string) *string {\n\treturn &[]string{g(&[]int32{2}[0])}[0]\n}\n");
    var text = GoPrinter.Print(GoNewValues.Run(tree));
    Assert.That(text, Does.Contain("var all = []*int32{new(int32(1)), nil}").And.Contain("return new(g(new(int32(2))))"));
  }

  private const string Source = "class C { constructor() { this.year = null; this.name = null; } }\nexport function f(n) { const c = new C(); c.year = 2001; if (n > 1) c.name = 'x' + n; return (c.year === null ? 0 : c.year) + (c.name === null ? 0 : c.name.length); }";

  [TestCase("go1.18", "&[]string{", "new(")]
  [TestCase("go1.25", "&[]string{", "new(")]
  [TestCase("go1.26", "new(", "&[]string{")]
  [TestCase("go1.27", "new(", "&[]string{")]
  public void AProfile_WritesTheFormItHas(string profile, string form, string other) {
    var translated = GoFixtures.Translate(JavaScriptFrontend.Import("m.js", Source).Module!, GoProfile.Parse(profile));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(string.Join("\n", translated.Files!.Select(file => file.Content)), Does.Contain(form).And.Not.Contain(other));
  }

  [Test]
  public void ATree_IsAskedFor() => Assert.That(() => GoNewValues.Run(null!), Throws.InstanceOf<ArgumentNullException>());

}
