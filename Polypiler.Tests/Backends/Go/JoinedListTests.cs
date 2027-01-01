using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Lists that are joined by one call for each spread (#4335), on the text of packages.
/// <c>be-go-append-loops.feature</c> builds and runs such packages against the values of node.
/// </summary>
[TestFixture]
public sealed class JoinedListTests {

  /// <summary>The function a spread of a list calls, which takes it by a pointer.</summary>
  private const string Joined = "func joined(r, p *[]uint8) *[]uint8 {\n\tif len(*p) > 0 {\n\t\t*r = append(*r, *p...)\n\t}\n\treturn r\n}\n";

  /// <summary>The same for a slice.</summary>
  private const string Sliced = "func sliced(r *[]uint8, p []uint8) *[]uint8 {\n\t*r = append(*r, p...)\n\treturn r\n}\n";

  /// <summary>The same for a slice that may be missing.</summary>
  private const string Checked = "func checked(r *[]uint8, p []uint8) *[]uint8 {\n\tif len(plyNotNil(p)) > 0 {\n\t\t*r = append(*r, p...)\n\t}\n\treturn r\n}\n";

  private const string NotNil = "func plyNotNil(p []uint8) []uint8 {\n\tif p == nil {\n\t\tpanic(\"null\")\n\t}\n\treturn p\n}\n";

  private static GoFile Read(string source) {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + source);
    return read with { Declarations = [.. read.Declarations.Select(own => own with { IsHelper = own is GoFuncDecl { Name: var name } && name.StartsWith("ply", StringComparison.Ordinal) })] };
  }

  /// <summary>The body of the function <c>f</c> after the pass, without its first level of tabs.</summary>
  private static string Body(string source, bool hasConcat = true, bool hasNew = true) {
    var function = GoJoinedLists.Run(Read(source), hasConcat, hasNew).Declarations.OfType<GoFuncDecl>().Single(own => own.Name == "f");
    return string.Join("\n", GoPrinter.Print(function).Trim('\n').Split('\n')[1..^1].Select(line => line[1..]));
  }

  private static string Around(string body, string parameters = "a, b, c []uint8") => $"func f({parameters}) []uint8 {{\n{string.Concat(body.Split('\n').Select(line => "\t" + line + "\n"))}}}\n";

  [TestCase("return *joined(joined(&[]uint8{}, &a), &b)", "return slices.Concat(a, b)", "return append(append(make([]uint8, 0, len(a)+len(b)), a...), b...)", TestName = "Joined: two lists")]
  [TestCase("return *sliced(sliced(&[]uint8{}, a), b)", "return slices.Concat(a, b)", "return append(append(make([]uint8, 0, len(a)+len(b)), a...), b...)", TestName = "Joined: two slices")]
  [TestCase("return *joined(joined(joined(&[]uint8{}, &a), &b), &c)", "return slices.Concat(a, b, c)", "return append(append(append(make([]uint8, 0, len(a)+len(b)+len(c)), a...), b...), c...)", TestName = "Joined: three lists")]
  [TestCase("return *joined(&[]uint8{}, &a)", "return append([]uint8{}, a...)", "return append([]uint8{}, a...)", TestName = "Joined: one list is a copy")]
  [TestCase("return *joined(&[]uint8{1, 2}, &a)", "return slices.Concat([]uint8{1, 2}, a)", "return append([]uint8{1, 2}, a...)", TestName = "Joined: elements in front")]
  [TestCase("return *sliced(sliced(&[]uint8{}, a), a[1:3])", "return slices.Concat(a, a[1:3])", "return append(append([]uint8{}, a...), a[1:3]...)", TestName = "Joined: a part that is computed")]
  [TestCase("return *joined(joined(&[]uint8{}, &a), new([]uint8{7}))", "return slices.Concat(a, []uint8{7})", "return append(append([]uint8{}, a...), []uint8{7}...)", TestName = "Joined: a list made in place")]
  [TestCase("return *joined(joined(&[]uint8{}, joined(joined(&[]uint8{}, &a), &b)), &c)", "return slices.Concat(a, b, c)", "return append(append(append(make([]uint8, 0, len(a)+len(b)+len(c)), a...), b...), c...)", TestName = "Joined: a list that is joined itself")]
  [TestCase("return *sliced(sliced(&[]uint8{}, *sliced(sliced(&[]uint8{4}, a), b)), c)", "return slices.Concat([]uint8{4}, a, b, c)", "return append(append(append(append([]uint8{}, []uint8{4}...), a...), b...), c...)", TestName = "Joined: a joined slice with an element")]
  public void AChainOnANewList_IsOneExpression(string body, string concat, string append) {
    var source = Around(body) + "\n" + Joined + "\n" + Sliced;
    Assert.That(Body(source), Is.EqualTo(concat));
    Assert.That(Body(source, hasConcat: false, hasNew: false), Is.EqualTo(append));
  }

  [Test]
  public void AListByAPointer_IsReadThroughIt()
    => Assert.That(Body(Around("return *joined(joined(&[]uint8{}, a), b)", "a, b *[]uint8") + "\n" + Joined), Is.EqualTo("return slices.Concat(*a, *b)"));

  [Test]
  public void AListThatStaysAPointer_NeedsNew() {
    var source = Around("l := joined(joined(&[]uint8{}, &a), &b)\nreturn *l") + "\n" + Joined;
    Assert.That(Body(source), Is.EqualTo("l := new(slices.Concat(a, b))\nreturn *l"));
    Assert.That(Body(source, hasNew: false), Is.EqualTo("l := joined(joined(&[]uint8{}, &a), &b)\nreturn *l"));
  }

  [TestCase("return *joined(&a, &b)", TestName = "Kept: a list that existed")]
  [TestCase("l := &[]uint8{}\nreturn *joined(joined(l, &a), &b)", TestName = "Kept: a new list with a name")]
  [TestCase("return *other(&[]uint8{}, &b)", TestName = "Kept: a function that is not known")]
  [TestCase("return *joined(&[4]uint8{}, &b)", TestName = "Kept: an array")]
  [TestCase("return *(&a)", TestName = "Kept: no call")]
  public void AnyOtherList_IsLeftAlone(string body) => Assert.That(Body(Around(body) + "\n" + Joined), Is.EqualTo(Body(Around(body))));

  /// <summary>The second part of a list, and whether <c>slices.Concat</c> may read it behind the first.</summary>
  [TestCase("func g(p []uint8) []uint8 {\n\tr := make([]uint8, 0, 3)\n\tfor i := 0; i < 3; i++ {\n\t\tr = append(r, p[i])\n\t}\n\treturn r\n}\n", true, TestName = "Part: a copy")]
  [TestCase("func g(p []uint8) []uint8 {\n\tr := []uint8{}\n\tr = append(r, h(p))\n\treturn r\n}\n\nfunc h(p []uint8) uint8 {\n\ts := uint8(0)\n\tfor _, x := range p {\n\t\ts += x\n\t}\n\treturn s\n}\n", true, TestName = "Part: a function that calls one that only computes")]
  [TestCase("func g(p []uint8) []uint8 {\n\tp[0] = 1\n\treturn p\n}\n", false, TestName = "Part: a function that writes to its argument")]
  [TestCase("func g(p []uint8) []uint8 {\n\tp[0]++\n\treturn p\n}\n", false, TestName = "Part: a function that counts in its argument")]
  [TestCase("func g(p []uint8) []uint8 {\n\tr := p\n\tr[0] = 2\n\treturn r\n}\n", false, TestName = "Part: a function that writes through a second name")]
  [TestCase("func g(p []uint8) []uint8 {\n\treturn append(p[:1], 3)\n}\n", false, TestName = "Part: a function that appends behind a part of its argument")]
  [TestCase("func g(p []uint8) []uint8 {\n\tr := []uint8{}\n\tr = p[:1]\n\tr = append(r, 9)\n\treturn r\n}\n", false, TestName = "Part: a function whose own slice becomes its argument")]
  [TestCase("func g(p []uint8) []uint8 {\n\th(p)\n\treturn p\n}\n\nfunc h(p []uint8) {\n\tp[0] = 1\n}\n", false, TestName = "Part: a function that calls one that writes")]
  [TestCase("var n int\n\nfunc g(p []uint8) []uint8 {\n\tn = 1\n\treturn p\n}\n", false, TestName = "Part: a function that writes to the package")]
  [TestCase("func g(p []uint8) []uint8 {\n\tdefer h()\n\treturn p\n}\n\nfunc h() {\n}\n", false, TestName = "Part: a function with a deferred call")]
  [TestCase("func g(p []uint8) []uint8 {\n\tfunc() {\n\t\tp[0] = 1\n\t}()\n\treturn p\n}\n", false, TestName = "Part: a function with a closure")]
  public void APartThatMayWrite_IsAppendedInItsTurn(string function, bool isQuiet)
    => Assert.That(Body(Around("return *sliced(sliced(&[]uint8{}, a), g(a))") + "\n" + Sliced + "\n" + function), Is.EqualTo(isQuiet ? "return slices.Concat(a, g(a))" : "return append(append([]uint8{}, a...), g(a)...)"));

  /// <summary>What a package compares with <c>nil</c>, and whether that may be a slice of bytes.</summary>
  [TestCase("func g(p []uint8) bool {\n\treturn p == nil\n}\n", true, TestName = "Nil: a parameter")]
  [TestCase("func g(p []uint32) bool {\n\treturn p == nil\n}\n", false, TestName = "Nil: a slice of other elements")]
  [TestCase("func g(p *[]uint8) bool {\n\treturn p != nil\n}\n", false, TestName = "Nil: a pointer")]
  [TestCase("func g(p *[]uint8) bool {\n\treturn *p != nil\n}\n", true, TestName = "Nil: what a pointer leads to")]
  [TestCase("type s struct {\n\tkey []uint8\n}\n\nfunc (o *s) g() bool {\n\treturn o.key == nil\n}\n", true, TestName = "Nil: a field")]
  [TestCase("type s struct {\n\tkey []uint32\n}\n\nfunc (o *s) g() bool {\n\treturn o.key == nil\n}\n", false, TestName = "Nil: a field of other elements")]
  [TestCase("func g(p [][]uint8) bool {\n\treturn p[0] == nil\n}\n", true, TestName = "Nil: an element")]
  [TestCase("func h() []uint8 {\n\treturn nil\n}\n\nfunc g() bool {\n\treturn h() == nil\n}\n", true, TestName = "Nil: a result")]
  [TestCase("type s struct {\n}\n\nfunc (o *s) key() []uint8 {\n\treturn nil\n}\n\nfunc g(o *s) bool {\n\treturn o.key() == nil\n}\n", true, TestName = "Nil: the result of a method")]
  [TestCase("func h() []uint32 {\n\treturn nil\n}\n\nfunc g() bool {\n\tx := h()\n\treturn x == nil\n}\n", false, TestName = "Nil: a variable given another result")]
  [TestCase("func g(p []uint8) bool {\n\tx := p\n\treturn x == nil\n}\n", true, TestName = "Nil: a second name")]
  [TestCase("func g() bool {\n\tx := []uint32{1}\n\treturn x == nil\n}\n", false, TestName = "Nil: a slice made in place")]
  [TestCase("func g() bool {\n\tx := &[]uint8{1}\n\ty := new([]uint8{1})\n\treturn x == nil || y == nil\n}\n", false, TestName = "Nil: pointers made in place")]
  [TestCase("func g(p [][]uint32) bool {\n\tfor _, x := range p {\n\t\tif x == nil {\n\t\t\treturn true\n\t\t}\n\t}\n\treturn false\n}\n", true, TestName = "Nil: the element of a loop, whose type is not followed")]
  [TestCase("func g(p []uint8) bool {\n\treturn p[1:] == nil\n}\n", true, TestName = "Nil: an expression that is not followed")]
  [TestCase("func g() bool {\n\treturn x == nil\n}\n", true, TestName = "Nil: a name of nothing")]
  [TestCase("func g(p []uint8) bool {\n\tx1 := p\n\tx2 := x1\n\tx3 := x2\n\tx4 := x3\n\tx5 := x4\n\tx6 := x5\n\treturn x6 == nil\n}\n", true, TestName = "Nil: more names than are followed")]
  [TestCase("var key []uint8\n\nfunc g() bool {\n\treturn key == nil\n}\n", true, TestName = "Nil: a variable of the package")]
  [TestCase("var key = []uint32{1}\n\nfunc g() bool {\n\treturn key == nil\n}\n", false, TestName = "Nil: a variable of the package with a value")]
  [TestCase("func g(p []uint8) bool {\n\treturn plyNotNil(p)[0] == 1\n}\n\n" + NotNil, true, TestName = "Nil: a slice that must not be missing")]
  [TestCase("func g(p []uint32) bool {\n\treturn plyNotNil(p)[0] == 1\n}\n\nfunc plyNotNil(p []uint32) []uint32 {\n\tif p == nil {\n\t\tpanic(\"null\")\n\t}\n\treturn p\n}\n", false, TestName = "Nil: another slice that must not be missing")]
  public void APackageThatAsksForNil_GetsNone(string function, bool asks)
    => Assert.That(Body(Around("return *joined(joined(&[]uint8{}, &a), &b)") + "\n" + Joined + "\n" + function), Is.EqualTo(asks ? "return append(append(make([]uint8, 0, len(a)+len(b)), a...), b...)" : "return slices.Concat(a, b)"));

  [Test]
  public void AListWithAnElement_IsNeverNil()
    => Assert.That(Body(Around("if a == nil {\n\treturn b\n}\nreturn *joined(joined(&[]uint8{}, &a), &[]uint8{1})") + "\n" + Joined), Does.EndWith("return slices.Concat(a, []uint8{1})"));

  [Test]
  public void AListThatMayBeMissing_IsStillAsked()
    => Assert.That(Body(Around("return *checked(checked(&[]uint8{}, a), *checked(&[]uint8{}, b))") + "\n" + Checked + "\n" + NotNil), Is.EqualTo("return append(append([]uint8{}, plyNotNil(a)...), plyNotNil(append([]uint8{}, plyNotNil(b)...))...)"));

  /// <summary>Functions that look like one that joins and do something else.</summary>
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\t*r = append(*r, *r...)\n\treturn r\n}\n", TestName = "Other: appends the list itself")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\t*r = append(*r, *p...)\n\treturn p\n}\n", TestName = "Other: gives the other list")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\t*p = append(*p, 1)\n\t*r = append(*r, *p...)\n\treturn r\n}\n", TestName = "Other: one more statement")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\tif len(*p) > 1 {\n\t\t*r = append(*r, *p...)\n\t}\n\treturn r\n}\n", TestName = "Other: another length")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\tif len(*r) > 0 {\n\t\t*r = append(*r, *p...)\n\t}\n\treturn r\n}\n", TestName = "Other: the length of the first list")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\tif len(other(*p)) > 0 {\n\t\t*r = append(*r, *p...)\n\t}\n\treturn r\n}\n", TestName = "Other: the length of a result")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\tif len(plyNotNil(*r)) > 0 {\n\t\t*r = append(*r, *p...)\n\t}\n\treturn r\n}\n", TestName = "Other: the first list must not be missing")]
  [TestCase("func joined(r, p *[]uint8) *[]uint8 {\n\tif len(*p) > 0 {\n\t\t*r = append(*r, *p...)\n\t} else {\n\t\t*r = append(*r, 1)\n\t}\n\treturn r\n}\n", TestName = "Other: something for none")]
  [TestCase("func joined(r, p *[]uint8, n int) *[]uint8 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n", TestName = "Other: three parameters")]
  [TestCase("func joined(r *[]uint8, p [4]uint8) *[]uint8 {\n\t*r = append(*r, p[:]...)\n\treturn r\n}\n", TestName = "Other: an array")]
  [TestCase("func joined(r []uint8, p *[]uint8) *[]uint8 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n", TestName = "Other: a slice for the first list")]
  [TestCase("func joined(r, p *[]uint8) {\n\t*r = append(*r, *p...)\n}\n", TestName = "Other: no result")]
  public void AFunctionThatDoesSomethingElse_IsCalled(string function) {
    var tree = Read(Around("return *joined(joined(&[]uint8{}, &a), &b)") + "\n" + function);
    Assert.That(GoJoinedLists.Run(tree, true, true), Is.SameAs(tree));
  }

  /// <summary>The functions of a package after the pass, by name.</summary>
  private static string Functions(string source) => string.Join(" ", GoJoinedLists.Run(Read(source), true, false).Declarations.OfType<GoFuncDecl>().Select(own => own.Name));

  [Test]
  public void AFunctionNobodyCallsAnyMore_IsGone() {
    var both = Around("return *joined(joined(&[]uint8{}, &a), &b)") + "\n" + Joined;
    Assert.That(Functions(both), Is.EqualTo("f"));
    Assert.That(Functions(both + "\n" + Around("return *joined(&a, &b)").Replace("f(", "g(", StringComparison.Ordinal)), Is.EqualTo("f joined g"));
    Assert.That(Functions(both + "\nvar join = joined\n"), Is.EqualTo("f joined"));
    Assert.That(Functions(both.Replace("joined", "Joined", StringComparison.Ordinal)), Is.EqualTo("f Joined"));
  }

  [Test]
  public void AHelper_IsNoFunctionOfTheModule() {
    var tree = Read(Around("return *plyJoined(&[]uint8{}, &b)") + "\n" + Joined.Replace("joined", "plyJoined", StringComparison.Ordinal));
    Assert.That(GoJoinedLists.Run(tree, true, true), Is.SameAs(tree));
  }

  [Test]
  public void NoTree_Throws() => Assert.That(() => GoJoinedLists.Run(null!, true, true), Throws.ArgumentNullException);

}
