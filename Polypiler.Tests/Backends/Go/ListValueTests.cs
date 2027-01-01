using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lists the functions of a package hand each other as slices (#4142).
/// <c>be-go-slice-lists.feature</c> runs packages with them.
/// </summary>
[TestFixture]
public sealed class ListValueTests {

  /// <summary>The private function most cases call: it gives a list nobody else has.</summary>
  private const string Pair = "func pair(x uint32) *[]uint32 {\n\tr := []uint32{x, x + 1}\n\treturn &r\n}\n";

  private const string PairOfSlice = "func pair(x uint32) []uint32 {\n\tr := []uint32{x, x + 1}\n\treturn r\n}\n";

  /// <summary>A private function that only reads through its list, first of all.</summary>
  private const string Sum = "func sum(l *[]uint32) uint32 {\n\treturn (*l)[0] + uint32(len(*l))\n}\n";

  private const string SumOfSlice = "func sum(l []uint32) uint32 {\n\treturn l[0] + uint32(len(l))\n}\n";

  private static string Passed(string source, bool isOrdered = false, bool hasNew = false) {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + source + "\n");
    var tree = read with { Declarations = [.. read.Declarations.Select(own => own with { IsHelper = own is GoFuncDecl { Name: var name } && name.StartsWith("ply", StringComparison.Ordinal) })] };
    return Printed(GoListValues.Run(tree, isOrdered, hasNew));
  }

  private static string Printed(GoFile tree) => string.Join("\n", tree.Declarations.Select(GoPrinter.Print)).Replace("\n\n", "\n", StringComparison.Ordinal).Trim('\n');

  private static void Becomes(string source, string expected, bool hasNew = false)
    => Assert.That(Passed(source, false, hasNew), Is.EqualTo(Printed(GoSyntaxReader.ReadFile("package p\n\n" + expected + "\n"))));

  private static void Stays(string source, bool hasNew = false) => Becomes(source, source, hasNew);

  /// <summary>A function around statements.</summary>
  private static string Around(string body) => "func f(n uint32) uint32 {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n";

  [TestCase("a := pair(n)\nreturn (*a)[0] ^ (*a)[1]", "a := pair(n)\nreturn a[0] ^ a[1]", TestName = "Result: a variable")]
  [TestCase("a := pair(n)\nfor i := int32(0); i < 4; i++ {\n\ta = pair((*a)[1])\n}\nreturn (*a)[0]", "a := pair(n)\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", TestName = "Result: a variable given another one in a loop")]
  [TestCase("return (*pair(n))[1]", "return pair(n)[1]", TestName = "Result: read where it is called")]
  [TestCase("a := pair(n)\n(*a)[0] ^= 5\n(*a)[1]++\nreturn (*a)[0]", "a := pair(n)\na[0] ^= 5\na[1]++\nreturn a[0]", TestName = "Result: elements that are written")]
  [TestCase("a := pair(n)\n*a = append(*a, 7)\nreturn (*a)[2]", "a := pair(n)\na = append(a, 7)\nreturn a[2]", TestName = "Result: a list only the variable has grows")]
  [TestCase("a := pair(n)\nb := a\n(*b)[0] = 1\nreturn (*a)[0]", "a := pair(n)\nb := a\nb[0] = 1\nreturn a[0]", TestName = "Result: a second name, an element is written")]
  [TestCase("a := pair(n)\npair(n + 1)\nreturn (*a)[0]", "a := pair(n)\npair(n + 1)\nreturn a[0]", TestName = "Result: nobody takes it")]
  [TestCase("a := pair(n)\ndefer pair(n + 1)\nreturn (*a)[0]", "a := pair(n)\ndefer pair(n + 1)\nreturn a[0]", TestName = "Result: nobody takes it, at the end")]
  [TestCase("a := pair(n)\na = &[]uint32{4}\nreturn (*a)[0]", "a := pair(n)\na = []uint32{4}\nreturn a[0]", TestName = "Result: given a literal")]
  [TestCase("var a *[]uint32 = pair(n)\nreturn (*a)[0]", "var a []uint32 = pair(n)\nreturn a[0]", TestName = "Result: a variable of a stated type")]
  [TestCase("a := pair(n)\nfor _, x := range *a {\n\tn += x\n}\nreturn n", "a := pair(n)\nfor _, x := range a {\n\tn += x\n}\nreturn n", TestName = "Result: a walk")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, (*a)[1:]...)\nreturn r[0]", "a := pair(n)\nr := append([]uint32{}, a[1:]...)\nreturn r[0]", TestName = "Result: a part")]
  [TestCase("t := make([]uint32, 2)\nt[0] = n\na := &t\nif n > 3 {\n\ta = pair(n)\n}\nreturn (*a)[0]", "t := make([]uint32, 2)\nt[0] = n\na := t\nif n > 3 {\n\ta = pair(n)\n}\nreturn a[0]", TestName = "Result: a variable given a slice nothing names again")]
  [TestCase("switch n {\ncase 1:\n\treturn (*pair(n))[0]\ndefault:\n\ta := pair(n)\n\treturn (*a)[1]\n}\nreturn 0", "switch n {\ncase 1:\n\treturn pair(n)[0]\ndefault:\n\ta := pair(n)\n\treturn a[1]\n}\nreturn 0", TestName = "Result: in the clauses of a switch")]
  [TestCase("a := pair(n)\nouter:\nfor i := int32(0); i < 4; i++ {\n\tfor {\n\t\ta = pair((*a)[0])\n\t\tcontinue outer\n\t}\n}\nreturn (*a)[1]", "a := pair(n)\nouter:\nfor i := int32(0); i < 4; i++ {\n\tfor {\n\t\ta = pair(a[0])\n\t\tcontinue outer\n\t}\n}\nreturn a[1]", TestName = "Result: in a loop with a label")]
  [TestCase("var a = pair(n)\nreturn (*a)[0]", "var a = pair(n)\nreturn a[0]", TestName = "Result: a declaration without a type")]
  [TestCase("h := func() uint32 {\n\treturn (*pair(n))[0]\n}\nreturn h()", "h := func() uint32 {\n\treturn pair(n)[0]\n}\nreturn h()", TestName = "Result: read in a closure")]
  [TestCase("t := []uint32{n, 2, 3}\na := pair(t[0])\nreturn (*a)[0] + uint32(len(t[1:n]))", "t := []uint32{n, 2, 3}\na := pair(t[0])\nreturn a[0] + uint32(len(t[1:n]))", TestName = "Result: beside a slice")]
  public void AListAFunctionMakes_IsASlice(string body, string expected) => Becomes(Pair + "\n" + Around(body), PairOfSlice + "\n" + Around(expected));

  [TestCase("a := pair(n)\nb := a\n*b = append(*b, 7)\nreturn uint32(len(*a))", TestName = "Pointer: a second name sees it grow")]
  [TestCase("a := pair(n)\nif a == nil {\n\treturn 1\n}\nreturn (*a)[0]", TestName = "Pointer: a test for the absent list")]
  [TestCase("a := pair(n)\nfunc() {\n\t*a = append(*a, 1)\n}()\nreturn (*a)[0]", TestName = "Pointer: a closure")]
  [TestCase("a := pair(n)\ndefer print(a)\nreturn (*a)[0]", TestName = "Pointer: a deferred call")]
  [TestCase("a := pair(n)\nkept = a\na = pair(1)\nreturn (*a)[0]", TestName = "Pointer: a global has it, and the variable is given another one")]
  [TestCase("a := pair(n)\na = kept\nreturn (*a)[0]", TestName = "Pointer: given a list somebody else has")]
  [TestCase("for a := pair(n); n < 9; n++ {\n\tn += (*a)[0]\n}\nreturn n", TestName = "Pointer: declared in front of a loop")]
  [TestCase("a, b := pair(n), n\nreturn (*a)[0] + b", TestName = "Pointer: one of two targets")]
  [TestCase("t := make([]uint32, 2)\na := &t\nt = append(t, 5)\nn += uint32(len(*a))\na = pair(n)\nreturn (*a)[0]", TestName = "Pointer: the slice grows behind it")]
  [TestCase("a := pair(n)\nother(&a, n)\nreturn (*a)[0]", TestName = "Pointer: a function may give the variable another list")]
  [TestCase("a := pair(n)\nb := &a\nreturn (**b)[0]", TestName = "Pointer: a variable has the address of the variable")]
  public void AListThatNeedsItsPointer_Stays(string body) => Stays("var kept *[]uint32\n\n" + Pair + "\n" + Around(body));

  [Test]
  public void AListSomebodyElseHasTheFirstTime_IsTheAddressOfTheSlice()
    => Becomes(
      "var kept *[]uint32\n\n" + Pair + "\n" + Around("a := pair(n)\nkept = a\n*a = append(*a, 1)\nreturn (*a)[0]"),
      "var kept *[]uint32\n\n" + PairOfSlice + "\n" + Around("a := pair(n)\nkept = &a\na = append(a, 1)\nreturn a[0]"));

  [TestCase("return &[]uint32{x}", "return []uint32{x}", TestName = "Returned: a literal")]
  [TestCase("r := make([]uint32, 0, 4)\nr = append(r, x)\nif x > 3 {\n\treturn &r\n}\nr = append(r, 1)\nreturn &r", "r := make([]uint32, 0, 4)\nr = append(r, x)\nif x > 3 {\n\treturn r\n}\nr = append(r, 1)\nreturn r", TestName = "Returned: a slice that grew, twice")]
  [TestCase("l := &[]uint32{x}\n*l = append(*l, 2)\nreturn l", "l := []uint32{x}\nl = append(l, 2)\nreturn l", TestName = "Returned: a list a variable holds")]
  public void AResultThatIsNew_IsASlice(string body, string expected) {
    static string Own(string type, string statements) => $"func own(x uint32) {type} {{\n" + string.Concat(statements.Split('\n').Select(line => "\t" + line + "\n")) + "}\n";
    Becomes(Own("*[]uint32", body) + "\n" + Around("return (*own(n))[0]"), Own("[]uint32", expected) + "\n" + Around("return own(n)[0]"));
  }

  [TestCase("return nil", TestName = "Result stays: none")]
  [TestCase("return kept", TestName = "Result stays: a list of the package")]
  [TestCase("r := []uint32{x}\nkept = &r\nreturn &r", TestName = "Result stays: a list the package has as well")]
  [TestCase("r := []uint32{x}\nfunc() {\n\tr[0] = 1\n}()\nreturn &r", TestName = "Result stays: a slice a closure names")]
  [TestCase("l := &[]uint32{x}\nkept = l\nreturn l", TestName = "Result stays: a variable whose list the package has")]
  [TestCase("if x > 3 {\n\tr := []uint32{x}\n\treturn &r\n}\nr := []uint32{x}\nreturn &r", TestName = "Result stays: a name declared twice")]
  public void AResultSomebodyElseMayHave_Stays(string body)
    => Assert.That(Passed("var kept *[]uint32\n\nfunc own(x uint32) *[]uint32 {\n" + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\n" + Around("return (*own(n))[0]")), Does.Contain("func own(x uint32) *[]uint32 {"));

  [TestCase("return sum(&[]uint32{n})", "return sum([]uint32{n})", TestName = "Argument: a literal")]
  [TestCase("l := []uint32{n}\nreturn sum(&l)", "l := []uint32{n}\nreturn sum(l)", TestName = "Argument: a slice")]
  [TestCase("return sum(kept)", "return sum(*kept)", TestName = "Argument: a list of the package")]
  [TestCase("return sum(kept) + sum(pair(n))", "return sum(*kept) + sum(pair(n))", TestName = "Argument: the result of a call")]
  [TestCase("a := pair(n)\nreturn sum(a)", "a := pair(n)\nreturn sum(a)", TestName = "Argument: a variable")]
  public void AParameterThatIsOnlyRead_IsASlice(string body, string expected) {
    var calls = body.Contains("pair", StringComparison.Ordinal);
    Becomes("var kept *[]uint32\n\n" + (calls ? Pair + "\n" : "") + Sum + "\n" + Around(body), "var kept *[]uint32\n\n" + (calls ? PairOfSlice + "\n" : "") + SumOfSlice + "\n" + Around(expected));
  }

  [TestCase("(*l)[0] = 1\nreturn 0", "l[0] = 1\nreturn 0", TestName = "Parameter: an element is written")]
  [TestCase("return last(l)", "return last(l)", TestName = "Parameter: passed on")]
  [TestCase("r := []uint32{}\nfor _, x := range *l {\n\tr = append(r, x)\n}\nreturn r[0]", "r := []uint32{}\nfor _, x := range l {\n\tr = append(r, x)\n}\nreturn r[0]", TestName = "Parameter: another slice grows")]
  [TestCase("t := slices.Clone(*l)\nreturn t[0]", "t := slices.Clone(l)\nreturn t[0]", TestName = "Parameter: cloned")]
  [TestCase("return binary.BigEndian.Uint32((*l)[2:])", "return binary.BigEndian.Uint32(l[2:])", TestName = "Parameter: a word")]
  public void AParameterThatIsReadThrough_IsASlice(string body, string expected) {
    static string Reader(string type, string statements) => $"func g(l {type}) uint32 {{\n" + string.Concat(statements.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\n";
    static string Last(string type, string read) => $"func last(m {type}) uint32 {{\n\treturn {read}[0]\n}}\n\n";
    Becomes(Reader("*[]uint32", body) + Last("*[]uint32", "(*m)") + Around("l := []uint32{n}\nreturn g(&l) + last(&l)"), Reader("[]uint32", expected) + Last("[]uint32", "m") + Around("l := []uint32{n}\nreturn g(l) + last(l)"));
  }

  [TestCase("*l = append(*l, 1)\nreturn 0", TestName = "Parameter stays: it grows")]
  [TestCase("if l == nil {\n\treturn 0\n}\nreturn (*l)[0]", TestName = "Parameter stays: it may be absent")]
  [TestCase("kept = l\nreturn 0", TestName = "Parameter stays: it is kept")]
  [TestCase("*kept = append(*kept, 1)\nreturn (*l)[0]", TestName = "Parameter stays: a list of the package grows")]
  [TestCase("grow()\nreturn (*l)[0]", TestName = "Parameter stays: a function it calls lets one grow")]
  [TestCase("call()\nreturn (*l)[0]", TestName = "Parameter stays: a function value is called")]
  [TestCase("shape.Draw()\nreturn (*l)[0]", TestName = "Parameter stays: a method of an interface is called")]
  [TestCase("m := l\nreturn (*m)[0]", TestName = "Parameter stays: a second name")]
  [TestCase("extend(l)\nreturn (*l)[0]", TestName = "Parameter stays: a function it is passed to lets it grow")]
  [TestCase("h := func() uint32 {\n\treturn (*l)[0]\n}\nreturn h()", TestName = "Parameter stays: a closure")]
  [TestCase("l = kept\nreturn (*l)[0]", TestName = "Parameter stays: it is given another list")]
  [TestCase("table = append(table, 1)\nreturn (*l)[0]", TestName = "Parameter stays: a slice of the package grows whose address is a list")]
  [TestCase("holder.items = append(holder.items, 1)\nreturn (*l)[0]", TestName = "Parameter stays: a field grows whose address is a list")]
  [TestCase("extend(keep())\nreturn (*l)[0]", TestName = "Parameter stays: the list a call gives grows, which the package has")]
  [TestCase("extend(holder.list)\nreturn (*l)[0]", TestName = "Parameter stays: the list of a field grows")]
  public void AParameterThatNeedsItsPointer_Stays(string body) => Stays(
    "type Shape interface {\n\tDraw()\n}\n\nvar shape Shape\n\nvar kept *[]uint32\n\nvar call func()\n\nvar table []uint32\n\ntype Holder struct {\n\titems []uint32\n\tlist *[]uint32\n}\n\nvar holder Holder\n\nfunc addresses() {\n\tkept = &table\n\tkept = &holder.items\n}\n\nfunc keep() *[]uint32 {\n\treturn kept\n}\n\nfunc grow() {\n\t*kept = append(*kept, 1)\n}\n\nfunc extend(m *[]uint32) {\n\t*m = append(*m, 1)\n}\n\nfunc g(l *[]uint32) uint32 {\n"
    + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\n" + Around("return g(kept)"));

  [TestCase("kept = &[]uint32{1}\nreturn (*l)[0]", TestName = "Order: it writes a variable of the package first")]
  [TestCase("if n > 3 {\n\treturn (*l)[0]\n}\nreturn n", TestName = "Order: it does not always read it")]
  [TestCase("if n > 3 && (*l)[0] > 1 {\n\treturn 1\n}\nreturn n", TestName = "Order: behind a condition")]
  [TestCase("write(n)\nreturn (*l)[0]", TestName = "Order: it calls what can be seen first")]
  [TestCase("switch n {\ncase 1:\n\treturn (*l)[0]\n}\nreturn n", TestName = "Order: in a clause")]
  [TestCase("x := n\nx = x + 1\ncount = x\nreturn (*l)[0]", TestName = "Order: a variable of the package is written behind its own")]
  [TestCase("q := table\nq[0] = n\nreturn (*l)[0]", TestName = "Order: it writes an element somebody else sees")]
  [TestCase("var q []uint32 = table\nq[0] = n\nreturn (*l)[0]", TestName = "Order: it writes an element of a declared slice somebody else sees")]
  [TestCase("for _, q := range rows {\n\tq[0] = n\n}\nreturn (*l)[0]", TestName = "Order: it writes an element of a row")]
  [TestCase("if n > 5 {\n\tpanic(\"large\")\n}\nreturn (*l)[0]", TestName = "Order: another panic comes first")]
  [TestCase("print(shape(l, n))\nreturn (*l)[0]", TestName = "Order: a function that is given it does something first")]
  public void AListThatMayBeAbsent_TrapsWhereItDid(string body) {
    static string Reader(string statements) => "var kept *[]uint32\n\nvar count uint32\n\nvar table []uint32\n\nvar rows [][]uint32\n\n" + (statements.Contains("shape", StringComparison.Ordinal) ? "func shape(m *[]uint32, n uint32) uint32 {\n\tcount = n\n\treturn (*m)[0]\n}\n\n" : "") + "func write(n uint32) {\n\tcount = n\n}\n\nfunc g(l *[]uint32, n uint32) uint32 {\n" + string.Concat(statements.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\n";
    Stays(Reader(body) + Around("return g(kept, n)"));
    Assert.That(Passed(Reader(body) + Around("return g(&[]uint32{n}, n)")), Does.Contain("func g(l []uint32, n uint32) uint32 {"));
  }

  [TestCase("r := make([]uint32, 2)\nr[0] = n\nreturn r[0] + (*l)[0]", TestName = "First: behind elements of its own slice")]
  [TestCase("var x uint32 = n + 1\nreturn x + (*l)[0]", TestName = "First: behind a variable")]
  [TestCase("return quiet(n) + (*l)[0]", TestName = "First: behind a call nobody sees")]
  [TestCase("for i := int32(0); i < int32(len(*l)); i++ {\n\tn++\n}\nreturn n", TestName = "First: in the condition of a loop")]
  [TestCase("for range *l {\n\tn++\n}\nreturn n", TestName = "First: walked over")]
  [TestCase("if (*l)[0] > 2 {\n\treturn 1\n}\nreturn n", TestName = "First: in a condition")]
  [TestCase("return inner(l)", TestName = "First: by the function it is passed to")]
  [TestCase("h := func() uint32 {\n\treturn n\n}\nreturn (*l)[0] + n", TestName = "First: behind a closure that is only made")]
  [TestCase("return uint32(len([]uint8(string(rune(n))))) + (*l)[0]", TestName = "First: behind a conversion")]
  public void AListReadBeforeAnythingCanBeSeen_IsASlice(string body)
    => Assert.That(Passed("var kept *[]uint32\n\nfunc quiet(n uint32) uint32 {\n\treturn n + 1\n}\n\nfunc inner(m *[]uint32) uint32 {\n\treturn (*m)[0]\n}\n\nfunc g(l *[]uint32, n uint32) uint32 {\n"
      + string.Concat(body.Split('\n').Select(line => "\t" + line + "\n")) + "}\n\n" + Around("return g(kept, n)")), Does.Contain("func g(l []uint32, n uint32) uint32 {").And.Contain("return g(*kept, n)"));

  [Test]
  public void AListBesideACallThatLetsOneGrow_StaysAPointer()
    => Stays("var kept *[]uint32\n\nfunc grow() uint32 {\n\t*kept = append(*kept, 1)\n\treturn 1\n}\n\nfunc g(l *[]uint32, n uint32) uint32 {\n\treturn (*l)[0] + n\n}\n\n" + Around("return g(kept, grow())"));

  [Test]
  public void AListThatIsNil_StaysAPointer() => Stays(Sum + "\n" + Around("return sum(nil)"));

  [Test]
  public void AFunctionThatOnlyDeclares_KeepsItsPointer()
    => Stays("var kept *[]uint32\n\nfunc g(l *[]uint32, n uint32) {\n\tx := n\n\tx = x + uint32(1)\n}\n\nfunc f(n uint32) {\n\tg(kept, n)\n}\n");

  /// <summary>A list that may be absent is followed through five functions, and no further.</summary>
  [TestCase(5, true)]
  [TestCase(6, false)]
  public void AListPassedOnManyTimes_IsFollowedFiveTimes(int functions, bool isSlice) {
    string Chain(int from) => string.Concat(Enumerable.Range(1, functions).Select(at => $"func g{at}(l *[]uint32) uint32 {{\n\treturn {(at == functions ? "(*l)[0]" : $"g{at + 1}(l)")}\n}}\n\n"));
    Assert.That(Passed("var kept *[]uint32\n\n" + Chain(1) + Around("return g1(kept)")), Does.Contain(isSlice ? "func g1(l []uint32)" : "func g1(l *[]uint32)"));
  }

  [Test]
  public void AFunctionOfTwoResults_KeepsThem()
    => Becomes(
      "const size = 2\n\nfunc g(l *[]uint32) (*[]uint32, uint32) {\n\tr := []uint32{(*l)[0], size}\n\treturn &r, 1\n}\n\n" + Around("l := []uint32{n}\na, b := g(&l)\nreturn (*a)[0] + b"),
      "const size = 2\n\nfunc g(l []uint32) (*[]uint32, uint32) {\n\tr := []uint32{l[0], size}\n\treturn &r, 1\n}\n\n" + Around("l := []uint32{n}\na, b := g(l)\nreturn (*a)[0] + b"));

  [Test]
  public void ACallOfAHelper_LeavesListsAsLongAsTheyAre()
    => Becomes(
      "func plyAt[T uint32](s []T, i int32) T {\n\treturn s[i]\n}\n\n" + Sum + "\n" + Around("l := []uint32{n}\nreturn sum(&l) + plyAt[uint32](l, 0)"),
      "func plyAt[T uint32](s []T, i int32) T {\n\treturn s[i]\n}\n\n" + SumOfSlice + "\n" + Around("l := []uint32{n}\nreturn sum(l) + plyAt[uint32](l, 0)"));

  [Test]
  public void AListThatGrowsInAFunctionThatMadeIt_LeavesTheOthersAsLongAsTheyWere()
    => Becomes(
      "func add(r, p *[]uint32) *[]uint32 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n\nfunc g(l *[]uint32) *[]uint32 {\n\tt := slices.Clone(*add(add(&[]uint32{}, l), l))\n\treturn &t\n}\n\n" + Around("l := []uint32{n}\nreturn (*g(&l))[0]"),
      "func add(r, p *[]uint32) *[]uint32 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n\nfunc g(l *[]uint32) []uint32 {\n\tt := slices.Clone(*add(add(&[]uint32{}, l), l))\n\treturn t\n}\n\n" + Around("l := []uint32{n}\nreturn g(&l)[0]"));

  [Test]
  public void AFunctionThatGrowsAListItMade_StillTakesASlice()
    => Becomes(
      "func add(r, p *[]uint32) *[]uint32 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n\nfunc g(l *[]uint32) uint32 {\n\tn := (*l)[0]\n\treturn (*add(add(&[]uint32{}, &[]uint32{n}), &[]uint32{n}))[0]\n}\n\n" + Around("l := []uint32{n}\nreturn g(&l)"),
      "func add(r, p *[]uint32) *[]uint32 {\n\t*r = append(*r, *p...)\n\treturn r\n}\n\nfunc g(l []uint32) uint32 {\n\tn := l[0]\n\treturn (*add(add(&[]uint32{}, &[]uint32{n}), &[]uint32{n}))[0]\n}\n\n" + Around("l := []uint32{n}\nreturn g(l)"));

  [Test]
  public void AResultSomebodyKeeps_IsMadeByNew() {
    const string Body = "a := pair(n)\nkept = pair(2)\nreturn (*a)[0]";
    Becomes("var kept *[]uint32\n\n" + Pair + "\n" + Around(Body), "var kept *[]uint32\n\n" + PairOfSlice + "\n" + Around("a := pair(n)\nkept = new(pair(2))\nreturn a[0]"), true);
    Assert.That(Passed("var kept *[]uint32\n\n" + Pair + "\n" + Around(Body)), Does.Contain("func pair(x uint32) *[]uint32 {"));
  }

  [Test]
  public void AResultEverybodyKeeps_Stays() => Stays("var kept *[]uint32\n\n" + Pair + "\n" + Around("kept = pair(2)\nreturn (*kept)[0]"), true);

  [Test]
  public void APackageWithItsOwnNew_MakesNone()
    => Stays("var kept *[]uint32\n\nfunc new(n uint32) uint32 {\n\treturn n\n}\n\n" + Pair + "\n" + Around("a := pair(n)\nkept = pair(2)\nreturn (*a)[0]"), true);

  [Test]
  public void NeighboursOfOneType_StandInOneField()
    => Becomes(
      "func g(n uint32, a []uint32, l, m *[]uint32, o *[]uint32) uint32 {\n\t*o = append(*o, 1)\n\treturn n\n}\n\nfunc h(a []uint32, l, m *[]uint32) uint32 {\n\treturn a[0] + (*l)[0] + (*m)[0]\n}\n\n" + Around("l := []uint32{n}\nreturn h(l, &l, &l)"),
      "func g(n uint32, a []uint32, l, m *[]uint32, o *[]uint32) uint32 {\n\t*o = append(*o, 1)\n\treturn n\n}\n\nfunc h(a, l, m []uint32) uint32 {\n\treturn a[0] + l[0] + m[0]\n}\n\n" + Around("l := []uint32{n}\nreturn h(l, l, l)"));

  [TestCase("func Sum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nfunc F(l *[]uint32) uint32 {\n\treturn Sum(l)\n}\n", TestName = "Signature: exported")]
  [TestCase("func sum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nvar table = []func(l *[]uint32) uint32{sum}\n", TestName = "Signature: named by a table")]
  [TestCase("func sum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nfunc F(l *[]uint32) uint32 {\n\ts := sum\n\treturn s(l)\n}\n", TestName = "Signature: named by a variable")]
  [TestCase("type A struct {\n}\n\nfunc (a *A) sum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nfunc F(a *A, l *[]uint32) uint32 {\n\ts := a.sum\n\treturn s(l)\n}\n", TestName = "Signature: a method value")]
  [TestCase("type Summer interface {\n\tsum(l *[]uint32) uint32\n}\n\ntype A struct {\n}\n\nfunc (a *A) sum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nfunc F(a *A, l *[]uint32) uint32 {\n\treturn a.sum(l)\n}\n", TestName = "Signature: a method of an interface")]
  [TestCase("func sum[T uint32](l *[]T) T {\n\treturn (*l)[0]\n}\n\nfunc F(l *[]uint32) uint32 {\n\treturn sum(l)\n}\n", TestName = "Signature: with a type parameter")]
  [TestCase("func plySum(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n\nfunc F(l *[]uint32) uint32 {\n\treturn plySum(l)\n}\n", TestName = "Signature: a helper")]
  public void ASignatureOthersRelyOn_Stays(string source) => Stays(source);

  [Test]
  public void AMethod_TakesAndGivesSlices()
    => Becomes(
      "type A struct {\n\tKey *[]uint32\n}\n\nfunc (a *A) mix(l *[]uint32) *[]uint32 {\n\tr := []uint32{(*l)[0] ^ (*a.Key)[0]}\n\treturn &r\n}\n\nfunc (a *A) Run() uint32 {\n\ts := a.mix(a.Key)\n\ts = a.mix(s)\n\treturn (*s)[0]\n}\n",
      "type A struct {\n\tKey *[]uint32\n}\n\nfunc (a *A) mix(l []uint32) []uint32 {\n\tr := []uint32{l[0] ^ (*a.Key)[0]}\n\treturn r\n}\n\nfunc (a *A) Run() uint32 {\n\ts := a.mix(*a.Key)\n\ts = a.mix(s)\n\treturn s[0]\n}\n");

  [Test]
  public void AFieldOfALiteral_IsNoVariableOfItsName()
    => Becomes(
      "type A struct {\n\ta *[]uint32\n}\n\n" + Pair + "\nfunc f(n uint32) *A {\n\ta := pair(n)\n\t(*a)[0]++\n\treturn &A{a: a}\n}\n",
      "type A struct {\n\ta *[]uint32\n}\n\n" + PairOfSlice + "\nfunc f(n uint32) *A {\n\ta := pair(n)\n\ta[0]++\n\treturn &A{a: &a}\n}\n");

  [Test]
  public void AProgramThatTellsTrapsApart_Stays() => Assert.That(Passed(Sum + "\n" + Around("return sum(&[]uint32{n})"), true), Does.Contain("func sum(l *[]uint32) uint32 {"));

  [Test]
  public void APackageWithoutLists_IsTheOne() {
    var tree = GoSyntaxReader.ReadFile("package p\n\nfunc F(n uint32) uint32 {\n\treturn n\n}\n");
    Assert.That(GoListValues.Run(tree, false, true), Is.SameAs(tree));
    var absent = GoSyntaxReader.ReadFile("package p\n\nfunc F(l *[]uint32) uint32 {\n\treturn (*l)[0]\n}\n");
    Assert.That(GoListValues.Run(absent, false, true), Is.SameAs(absent));
    Assert.That(() => GoListValues.Run(null!, false, true), Throws.ArgumentNullException);
  }

}
