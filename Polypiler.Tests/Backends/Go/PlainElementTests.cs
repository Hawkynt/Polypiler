using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The literals inside a literal without the type it states (#4093), as <c>gofmt -s</c> writes them.
/// <c>be-go-null.feature</c> runs packages with such tables.
/// </summary>
[TestFixture]
public sealed class PlainElementTests {

  private static string Passed(string declaration, bool isHelper = false) {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + declaration + "\n");
    var tree = read with { Declarations = [.. read.Declarations.Select(own => own with { IsHelper = isHelper })] };
    return GoPrinter.Print(GoPlainElements.Run(tree).Declarations[0]).TrimEnd('\n');
  }

  [TestCase("var x = [][]int32{[]int32{1, 2}}", "var x = [][]int32{{1, 2}}", TestName = "Plain element: a row alone")]
  [TestCase("var x = [1][2]int32{[2]int32{1, 2}}", "var x = [1][2]int32{{1, 2}}", TestName = "Plain element: a row of an array")]
  [TestCase("var x = []S{S{A: 1}}", "var x = []S{{A: 1}}", TestName = "Plain element: a struct")]
  [TestCase("var x = &[]*S{&S{A: 1}}", "var x = &[]*S{{A: 1}}", TestName = "Plain element: a pointer to a struct")]
  [TestCase("var x = []*[]int32{&[]int32{1}, &[]int32{}}", "var x = []*[]int32{\n\t{1},\n\t{},\n}", TestName = "Plain element: pointers to slices")]
  [TestCase("var x = map[K]S{K{A: 1}: S{A: 2}}", "var x = map[K]S{{A: 1}: {A: 2}}", TestName = "Plain element: a key and a value")]
  [TestCase("var x = map[string]*S{\"a\": &S{A: 2}}", "var x = map[string]*S{\"a\": {A: 2}}", TestName = "Plain element: a value")]
  [TestCase("var x = []S{2: S{A: 2}, S{A: 3}}", "var x = []S{2: {A: 2}, {A: 3}}", TestName = "Plain element: an element at an index")]
  [TestCase("var x = [][][]int32{[][]int32{[]int32{1}, []int32{2}}}", "var x = [][][]int32{{\n\t{1},\n\t{2},\n}}", TestName = "Plain element: three levels")]
  [TestCase("var x = S{A: [][]int32{[]int32{1}}}", "var x = S{A: [][]int32{{1}}}", TestName = "Plain element: inside a field")]
  [TestCase("var x = []S{S{A: []T{T{B: 1}}}}", "var x = []S{{A: []T{{B: 1}}}}", TestName = "Plain element: inside a field of an element")]
  [TestCase("var x = [][]S{f([]S{S{A: 1}})}", "var x = [][]S{f([]S{{A: 1}})}", TestName = "Plain element: inside a call")]
  [TestCase("func F() {\n\tg(func() [][]int32 {\n\t\treturn [][]int32{[]int32{1}}\n\t})\n}", "func F() {\n\tg(func() [][]int32 {\n\t\treturn [][]int32{{1}}\n\t})\n}", TestName = "Plain element: inside a closure")]
  public void ALiteral_LeavesOutTheTypeAroundIt(string declaration, string expected) => Assert.That(Passed(declaration), Is.EqualTo(expected));

  [TestCase("var x = [][]int32{[]int32{1, 2}, []int32{3, 4}}", "var x = [][]int32{\n\t{1, 2},\n\t{3, 4},\n}", TestName = "Rows: two")]
  [TestCase("var x = [][]int32{\n\t[]int32{1}, []int32{2},\n\t[]int32{3},\n}", "var x = [][]int32{\n\t{1}, {2},\n\t{3},\n}", TestName = "Rows: several to a line stay so")]
  [TestCase("var x = [][]int32{\n\t[]int32{\n\t\t1, 2,\n\t\t3,\n\t}, []int32{2},\n}", "var x = [][]int32{\n\t{\n\t\t1, 2,\n\t\t3,\n\t},\n\t{2},\n}", TestName = "Rows: one with lines of its own")]
  [TestCase("var x = [][]int32{[]int32{1}, nil}", "var x = [][]int32{{1}, nil}", TestName = "Rows: one that is no literal")]
  public void ATable_HasARowToALine(string declaration, string expected) => Assert.That(Passed(declaration), Is.EqualTo(expected));

  [TestCase("var x = []I{&S{A: 1}, S{A: 2}}", TestName = "Type stays: elements of an interface")]
  [TestCase("var x = []*S{&[]S{S{}}[0]}", "var x = []*S{&[]S{{}}[0]}", TestName = "Type stays: the address of an element")]
  [TestCase("var x = []*S{&y, -z}", TestName = "Type stays: the address of a variable")]
  [TestCase("var x = []**S{&S{}}", TestName = "Type stays: another pointer")]
  [TestCase("var x = []S{&S{}}", TestName = "Type stays: a pointer for a struct")]
  [TestCase("var x = [][]int32{[]int64{1}}", TestName = "Type stays: other elements")]
  [TestCase("var x = S{A: T{B: 1}}", TestName = "Type stays: a field")]
  [TestCase("var x = Rows{[]int32{1}}", TestName = "Type stays: a named type")]
  [TestCase("var x = [][]int32{}", TestName = "Type stays: no element")]
  [TestCase("var x = []int32{1, 2}", TestName = "Type stays: numbers")]
  [TestCase("const x = 3", TestName = "Type stays: a constant")]
  public void AnotherElement_IsAsItWas(string declaration, string? expected = null) => Assert.That(Passed(declaration), Is.EqualTo(expected ?? declaration));

  [Test]
  public void AHelper_IsAsItWas() {
    const string Table = "var x = [][]int32{[]int32{1, 2}}", Function = "func plyF() [][]int32 {\n\treturn [][]int32{[]int32{1}}\n}";
    Assert.That(Passed(Table, true), Is.EqualTo(Table));
    Assert.That(Passed(Function, true), Is.EqualTo(Function));
    Assert.That(() => GoPlainElements.Run(null!), Throws.ArgumentNullException);
  }

}
