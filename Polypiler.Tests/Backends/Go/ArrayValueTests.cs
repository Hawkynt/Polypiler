using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The small arrays the functions of a package hand each other as values (#4100).
/// <c>be-go-null.feature</c> runs packages with them.
/// </summary>
[TestFixture]
public sealed class ArrayValueTests {

  /// <summary>The private function most cases call: it gives two words nothing else holds.</summary>
  private const string Pair = "func pair(x uint32) []uint32 {\n\treturn []uint32{x, x + 1}\n}\n";

  private const string PairOfValues = "func pair(x uint32) [2]uint32 {\n\treturn [2]uint32{x, x + 1}\n}\n";

  private static string Passed(string source, string? helper = null) {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + source + (helper is null ? "" : "\n" + helper) + "\n");
    var tree = read with { Declarations = [.. read.Declarations.Select(own => own with { IsHelper = own is GoFuncDecl { Name: var name } && name.StartsWith("ply", StringComparison.Ordinal) })] };
    return string.Join("\n", GoArrayValues.Run(tree).Declarations.Select(GoPrinter.Print)).Replace("\n\n", "\n", StringComparison.Ordinal).Trim('\n');
  }

  /// <summary>Lines one level further in; a label stands at the level of the function.</summary>
  private static string Lines(string body) => string.Concat(body.Split('\n').Select(line => (line == "outer:" ? "" : "\t") + line + "\n"));

  /// <summary>A function around statements, behind <see cref="Pair"/>.</summary>
  private static string Around(string body) => $"func f(n uint32) uint32 {{\n{Lines(body)}}}\n";

  private static void Becomes(string source, string expected) => Assert.That(Passed(source), Is.EqualTo(expected.Replace("\n\n", "\n", StringComparison.Ordinal).Trim('\n')));

  [TestCase("a := pair(n)\nreturn a[0] ^ a[1]", TestName = "Value: a variable")]
  [TestCase("a := pair(n)\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", TestName = "Value: a variable given another one in a loop")]
  [TestCase("a := pair(n)\na[0] ^= 5\na[1]++\nreturn a[0]", TestName = "Value: elements that are written")]
  [TestCase("a := pair(n)\nreturn a[n&1]", TestName = "Value: an element at a variable index")]
  [TestCase("a := pair(n)\nreturn uint32(int32(len(a)))", TestName = "Value: its length")]
  [TestCase("a := pair(n)\nfor i := range a {\n\ta[i] = 0\n}\nreturn a[0]", TestName = "Value: a walk over its indexes")]
  [TestCase("a := pair(n)\nvar s uint32\nfor _, b := range a {\n\ts += b\n}\nreturn s", TestName = "Value: a walk over its elements")]
  [TestCase("a := pair(n)\nb := a\nreturn b[0] + a[1]", TestName = "Value: a second name, none written")]
  [TestCase("a := pair(n)\nb := a\nb[0] = 1\nreturn b[0]", TestName = "Value: a second name written, the first one is not used again")]
  [TestCase("return pair(n)[1]", TestName = "Value: an element of the result")]
  [TestCase("a := pair(n)\nif n > 3 {\n\ta = pair(n + 1)\n} else {\n\ta[0] = 2\n}\nreturn a[0]", TestName = "Value: given another one in an arm")]
  [TestCase("a := pair(n)\nswitch n {\ncase 1:\n\ta[0] = 3\ndefault:\n\ta = pair(a[1])\n}\nreturn a[0]", TestName = "Value: written in the clauses of a switch")]
  [TestCase("a := pair(n)\nswitch {\ncase a[0] > 2:\n\treturn 1\n}\nreturn a[0]", TestName = "Value: read by the condition of a clause")]
  [TestCase("a := pair(n)\nouter:\nfor {\n\tfor {\n\t\ta = pair(a[1])\n\t\tbreak outer\n\t}\n}\nreturn a[0]", TestName = "Value: given another one in a loop with a label")]
  [TestCase("a := pair(n)\nvar i int\nfor i = range a {\n\ta[1]++\n}\nreturn a[i]", TestName = "Value: a walk whose index is an older variable")]
  [TestCase("a := pair(n)\nvar s uint32\na[0], s = a[1], a[0]\nreturn s + a[0]", TestName = "Value: an element that is one of two targets")]
  [TestCase("a := pair(n)\nfor i := int32(0); i < 2; i++ {\n\tb := pair(a[0])\n\ta = b\n\ta[1]++\n}\nreturn a[0]", TestName = "Value: a second name in the same loop")]
  [TestCase("a := pair(n)\n{\n\ta[int32(n)-1] = 4\n}\nreturn a[0]", TestName = "Value: an index that is computed")]
  [TestCase("a := pair(n)\nx := int32(len(a)) - 1\nreturn uint32(x) + a[0]", TestName = "Value: a signed difference of its length")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[n:]...)\nreturn r[0]", TestName = "Value: a part from a variable bound")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[1:2]...)\nreturn r[0]", TestName = "Value: a part to its end")]
  public void AnArrayAFunctionGives_IsAValue(string body) => Becomes(Pair + "\n" + Around(body), PairOfValues + Around(body));

  /// <summary>The elements of an array that is no variable cannot be assigned, nor have an address (#4690): the function gives a slice.</summary>
  [TestCase("pair(n)[0] = 9\nreturn pair(n)[1]", TestName = "Slice: an element of the result is assigned")]
  [TestCase("pair(n)[n] += 2\nreturn pair(n)[1]", TestName = "Slice: an element of the result is assigned at a variable index")]
  [TestCase("pair(n)[1]++\nreturn pair(n)[1]", TestName = "Slice: an element of the result is stepped")]
  [TestCase("var s uint32\ns, pair(n)[1] = 1, 2\nreturn s + pair(n)[1]", TestName = "Slice: an element of the result is one of two targets")]
  [TestCase("p := &pair(n)[1]\n*p = 3\nreturn pair(n)[1]", TestName = "Slice: the address of an element of the result")]
  public void AnArrayWhoseElementsAreAssignedWhereItIsGiven_IsASlice(string body) => Becomes(Pair + "\n" + Around(body), Pair + Around(body));

  [TestCase("a := []uint32{n, 1}\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", "a := [2]uint32{n, 1}", TestName = "Made: a literal")]
  [TestCase("a := make([]uint32, 2)\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", "var a [2]uint32", TestName = "Made: zeros")]
  [TestCase("var a []uint32 = make([]uint32, 2)\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", "var a [2]uint32", TestName = "Made: zeros of a stated type")]
  [TestCase("var a []uint32 = []uint32{n, 1}\nfor i := int32(0); i < 4; i++ {\n\ta = pair(a[1])\n}\nreturn a[0]", "var a [2]uint32 = [2]uint32{n, 1}", TestName = "Made: a literal of a stated type")]
  public void AnArrayMadeInItsDeclaration_IsAValue(string body, string first)
    => Becomes(Pair + "\n" + Around(body), PairOfValues + Around(first + body[body.IndexOf('\n', StringComparison.Ordinal)..]));

  [Test]
  public void AnArrayMadeInAnAssignment_IsAValue()
    => Becomes(Pair + "\n" + Around("a := pair(n)\na[0]++\na = make([]uint32, 2)\nreturn a[0]"), PairOfValues + Around("a := pair(n)\na[0]++\na = [2]uint32{}\nreturn a[0]"));

  [Test]
  public void AnArrayThatOnlyTurnsInItsLoop_IsAValue() {
    // The next one outlives its pass as a slice, so each would be on the heap.
    const string Body = "a := []uint32{n, 1}\nfor i := int32(0); i < 4; i++ {\n\tnext := []uint32{a[1], a[0]}\n\ta = next\n}\nreturn a[0]";
    Becomes(Around(Body), Around(Body.Replace("[]uint32{", "[2]uint32{", StringComparison.Ordinal)));
  }

  [Test]
  public void AnExportedFunction_KeepsItsSignatureAndCallsTheOneOfValues() => Becomes(
    "// Pair gives two words.\nfunc Pair(x uint32) []uint32 {\n\tout := []uint32{x, x + 1}\n\treturn out\n}\n\n" + Around("a := Pair(n)\nreturn a[0]"),
    "// Pair gives two words.\nfunc Pair(x uint32) []uint32 {\n\tout := pair(x)\n\treturn out[:]\n}\nfunc pair(x uint32) [2]uint32 {\n\tout := [2]uint32{x, x + 1}\n\treturn out\n}\n" + Around("a := pair(n)\nreturn a[0]"));

  [Test]
  public void AMethod_IsCalledByItsReceiver() => Becomes(
    "func (c *C) Mix(a, b uint32) []uint32 {\n\treturn []uint32{b, a}\n}\n\nfunc (c *C) Run(n uint32) uint32 {\n\ts := c.Mix(n, 1)\n\ts = c.Mix(s[0], s[1])\n\treturn s[0]\n}",
    "func (c *C) Mix(a, b uint32) []uint32 {\n\tout := c.mix(a, b)\n\treturn out[:]\n}\nfunc (c *C) mix(a, b uint32) [2]uint32 {\n\treturn [2]uint32{b, a}\n}\nfunc (c *C) Run(n uint32) uint32 {\n\ts := c.mix(n, 1)\n\ts = c.mix(s[0], s[1])\n\treturn s[0]\n}");

  [Test]
  public void NamesThatAreTaken_AreLeftAlone() => Becomes(
    "func Pair(out uint32) []uint32 {\n\treturn []uint32{out, pair}\n}\n\nvar pair uint32 = 3\n\n" + Around("a := Pair(n)\nreturn a[0]"),
    "func Pair(out uint32) []uint32 {\n\tout2 := pair2(out)\n\treturn out2[:]\n}\nfunc pair2(out uint32) [2]uint32 {\n\treturn [2]uint32{out, pair}\n}\nvar pair uint32 = 3\n" + Around("a := pair2(n)\nreturn a[0]"));

  [Test]
  public void APrivateFunctionSomeoneNeedsAsASlice_HasBoth() => Becomes(
    Pair + "\n" + Around("a := pair(n)\nreturn a[0]") + "\nfunc g(n uint32) []uint32 {\n\treturn append([]uint32{}, pair(n)...)\n}",
    "func pair(x uint32) []uint32 {\n\tout := pairArray(x)\n\treturn out[:]\n}\nfunc pairArray(x uint32) [2]uint32 {\n\treturn [2]uint32{x, x + 1}\n}\n" + Around("a := pairArray(n)\nreturn a[0]") + "func g(n uint32) []uint32 {\n\treturn append([]uint32{}, pair(n)...)\n}");

  [Test]
  public void AFunctionATableNames_HasBoth() => Becomes(
    "var table = []func(uint32) []uint32{pair}\n\n" + Pair + "\n" + Around("a := pair(n)\nreturn a[0]"),
    "var table = []func(uint32) []uint32{pair}\nfunc pair(x uint32) []uint32 {\n\tout := pairArray(x)\n\treturn out[:]\n}\nfunc pairArray(x uint32) [2]uint32 {\n\treturn [2]uint32{x, x + 1}\n}\n" + Around("a := pairArray(n)\nreturn a[0]"));

  [Test]
  public void AFunctionThatReturnsAValueForAnything_KeepsTheSlice() {
    var source = Pair + "\nfunc g(n uint32) any {\n\ta := pair(n)\n\treturn a\n}";
    Becomes(source, source);
  }

  [Test]
  public void AWalkOverTheResultItself_NeedsTheSlice() => Becomes(
    Pair + "\n" + Around("a := pair(n)\nfor _, b := range pair(a[0]) {\n\ta[1] += b\n}\nreturn a[0]"),
    "func pair(x uint32) []uint32 {\n\tout := pairArray(x)\n\treturn out[:]\n}\nfunc pairArray(x uint32) [2]uint32 {\n\treturn [2]uint32{x, x + 1}\n}\n" + Around("a := pairArray(n)\nfor _, b := range pair(a[0]) {\n\ta[1] += b\n}\nreturn a[0]"));

  [Test]
  public void AResultPassedOn_IsAValueInEveryFunction() => Becomes(
    Pair + "\nfunc next(x uint32) []uint32 {\n\treturn pair(x + 1)\n}\n\n" + Around("a := next(n)\nreturn a[0]"),
    PairOfValues + "func next(x uint32) [2]uint32 {\n\treturn pair(x + 1)\n}\n" + Around("a := next(n)\nreturn a[0]"));

  private const string Sum = "func sum(s []uint32) uint32 {\n\treturn s[0] + s[1]\n}\n";

  [TestCase(Sum, "a := pair(n)\na = pair(sum(a))\nreturn a[0]", "sum(a[:])", TestName = "Passed: read")]
  [TestCase("func sum(s []uint32) uint32 {\n\ts[0] = 1\n\treturn s[0]\n}\n", "a := pair(n)\na = pair(sum(a))\nreturn a[0]", "sum(a[:])", TestName = "Passed: written")]
  [TestCase("func sum(s []uint32) uint32 {\n\treturn all(s)\n}\nfunc all(s []uint32) uint32 {\n\tvar t uint32\n\tfor _, x := range s {\n\t\tt += x\n\t}\n\treturn t + uint32(len(s))\n}\n", "a := pair(n)\na = pair(sum(a))\nreturn a[0]", "sum(a[:])", TestName = "Passed: on to another function")]
  [TestCase("func sum(k uint32, r, s []uint32) uint32 {\n\treturn k + r[0] + s[0]\n}\n", "a := pair(n)\na = pair(sum(n, a, a))\nreturn a[0]", "sum(n, a[:], a[:])", TestName = "Passed: twice, behind another parameter")]
  public void AnArrayPassedToAFunctionThatDoesNotKeepIt_IsSliced(string other, string body, string call) {
    var before = call.Replace("[:]", "", StringComparison.Ordinal);
    Becomes(Pair + "\n" + other + "\n" + Around(body), PairOfValues + other + Around(body.Replace(before, call, StringComparison.Ordinal)));
  }

  [Test]
  public void AnArrayPassedToAHelperThatDoesNotKeepIt_IsSliced() {
    const string Helper = "func plyFirst[T any](s []T) T {\n\treturn s[0]\n}";
    Assert.That(Passed(Pair + "\n" + Around("a := pair(n)\nreturn plyFirst(a)"), Helper), Is.EqualTo(PairOfValues + Around("a := pair(n)\nreturn plyFirst(a[:])") + Helper));
  }

  [TestCase("a := pair(n)\nr := append([]uint32{}, a...)\nreturn r[a[0]]", "a...", "a[:]...", TestName = "Read: appended")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[1:]...)\nreturn r[a[0]]", "a[1:]", "a[1:]", TestName = "Read: a part appended")]
  [TestCase("a := pair(n)\nr := make([]uint32, 9)\ncopy(r, a)\nreturn r[a[0]]", "copy(r, a)", "copy(r, a[:])", TestName = "Read: copied")]
  [TestCase("a := pair(n)\nr := make([]uint32, 9)\ncopy(a, r)\nreturn a[0]", "copy(a, r)", "copy(a[:], r)", TestName = "Read: copied into")]
  public void AnArrayWhoseElementsAreTaken_IsSliced(string body, string before, string after)
    => Becomes(Pair + "\n" + Around(body), PairOfValues + Around(body.Replace(before, after, StringComparison.Ordinal)));

  [TestCase("a := bytes4(n)\nreturn binary.BigEndian.Uint32(a)", "a := bytes4(n)\nreturn binary.BigEndian.Uint32(a[:])", TestName = "Word: loaded")]
  [TestCase("a := bytes4(n)\nreturn uint32(binary.BigEndian.Uint16(a[2:]))", "a := bytes4(n)\nreturn uint32(binary.BigEndian.Uint16(a[2:]))", TestName = "Word: loaded from a part")]
  [TestCase("a := bytes4(n)\nbinary.BigEndian.PutUint32(a, n)\nreturn uint32(a[0])", "a := bytes4(n)\nbinary.BigEndian.PutUint32(a[:], n)\nreturn uint32(a[0])", TestName = "Word: stored")]
  public void AWordInAnArray_IsOneOfItsSlice(string body, string expected) {
    const string Make = "func bytes4(x uint32) []uint8 {\n\treturn []uint8{uint8(x), 2, 3, 4}\n}\n";
    Becomes(Make + "\n" + Around(body), Make.Replace("[]", "[4]", StringComparison.Ordinal) + Around(expected));
  }

  [Test]
  public void AnArrayReturnedByAFunctionOfSlices_IsSliced() => Becomes(
    Pair + "\nfunc G(n uint32) []uint32 {\n\ta := pair(n)\n\tif n > 1 {\n\t\treturn []uint32{}\n\t}\n\treturn a\n}",
    PairOfValues + "func G(n uint32) []uint32 {\n\ta := pair(n)\n\tif n > 1 {\n\t\treturn []uint32{}\n\t}\n\treturn a[:]\n}");

  [TestCase("a := pair(n)\nb := a\nb[0] = 1\nreturn a[0]", TestName = "Stays: a second name written, the first one read later")]
  [TestCase("a := pair(n)\nb := a\na[0] = 1\nreturn b[0]", TestName = "Stays: the first name written, the second one read later")]
  [TestCase("a := pair(n)\nfor i := int32(0); i < 4; i++ {\n\tb := a\n\tb[0]++\n}\nreturn n", TestName = "Stays: the first name comes round again")]
  [TestCase("a := pair(n)\nreturn a[2]", TestName = "Stays: a constant index behind the end")]
  [TestCase("a := pair(n)\nreturn a[1+1]", TestName = "Stays: an index of constants")]
  [TestCase("a := pair(n)\nreturn a[last]", TestName = "Stays: an index that is a constant of the package")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[3:]...)\nreturn r[0]", TestName = "Stays: a part behind the end")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[0:1:1]...)\nreturn r[0]", TestName = "Stays: a part with a capacity")]
  [TestCase("a := pair(n)\np := &a[0]\nreturn *p", TestName = "Stays: the address of an element")]
  [TestCase("a := pair(n)\np := &a\nreturn (*p)[0]", TestName = "Stays: the address of the variable")]
  [TestCase("a := pair(n)\np := a[1:]\nreturn p[0]", TestName = "Stays: a slice of it with a name")]
  [TestCase("a := pair(n)\nkept = a\nreturn a[0]", TestName = "Stays: kept in a global")]
  [TestCase("a := pair(n)\nr := [][]uint32{a}\nreturn r[0][0]", TestName = "Stays: an element of another array")]
  [TestCase("a := pair(n)\na = append(a, 1)\nreturn a[0]", TestName = "Stays: grown")]
  [TestCase("a := pair(n)\nif a == nil {\n\treturn 1\n}\nreturn a[0]", TestName = "Stays: compared to nil")]
  [TestCase("a := pair(n)\nh := func() uint32 {\n\treturn a[0]\n}\nreturn h()", TestName = "Stays: read by a closure")]
  [TestCase("h := func() uint32 {\n\ta := pair(n)\n\treturn a[0]\n}\nreturn h()", TestName = "Stays: a variable of a closure")]
  [TestCase("a := pair(n)\ndefer done(a)\nreturn a[0]", TestName = "Stays: passed to a deferred call")]
  [TestCase("a := pair(n)\nother(a)\nreturn a[0]", TestName = "Stays: passed to a function of another package")]
  [TestCase("a := pair(n)\nvar s uint32\nfor _, b := range a {\n\ta[1] = 7\n\ts += b\n}\nreturn s", TestName = "Stays: written while it is walked over")]
  [TestCase("var a []uint32\nif n > 1 {\n\ta = pair(n)\n}\nreturn a[0]", TestName = "Stays: may be nil")]
  [TestCase("a := pair(n)\na, b := a, n\nreturn a[0] + b", TestName = "Stays: one of two that are set at once")]
  [TestCase("if a := pair(n); a[0] > 1 {\n\treturn 1\n}\nreturn n", TestName = "Stays: declared by an if")]
  [TestCase("if n > 1 {\n\ta := pair(n)\n\treturn a[0]\n}\na := other(n)\nreturn a[0]", TestName = "Stays: a name with two declarations")]
  [TestCase("a := pair(n)\na = []uint32{1, 2, 3}\nreturn a[0]", TestName = "Stays: another length")]
  [TestCase("a := pair(n)\na = other(n)\nreturn a[0]", TestName = "Stays: given one of another package")]
  [TestCase("pair := other(n)\na := pair(n)\nreturn a[0]", TestName = "Stays: the name is a variable's")]
  [TestCase("a := pair(n)\nreturn uint32(int32(len(a)) - 5)", TestName = "Stays: an unsigned constant that would be negative")]
  [TestCase("a := pair(n)\nreturn n << (len(a) - 3)", TestName = "Stays: a shift that would be negative")]
  [TestCase("a := pair(n)\nreturn joined(a...)", TestName = "Stays: spread over the parameters of a function")]
  [TestCase("a := pair(n)\nreturn a[-1+1]", TestName = "Stays: a constant index with a sign")]
  [TestCase("a := pair(n)\nreturn a[int32(1)]", TestName = "Stays: a converted constant index")]
  [TestCase("a := pair(n)\nreturn a[len(a)-1]", TestName = "Stays: an index from its length")]
  [TestCase("a := pair(n)\nreturn a[4096]", TestName = "Stays: a constant index far behind the end")]
  [TestCase("a := pair(n)\nr := append([]uint32{}, a[last:]...)\nreturn r[0]", TestName = "Stays: a part from a constant of the package")]
  [TestCase("return pair(n)[2]", TestName = "Stays: an element of the result behind the end")]
  [TestCase("return pair(n)[last]", TestName = "Stays: an element of the result at a constant of the package")]
  [TestCase("return pair(n)[4096]", TestName = "Stays: an element of the result far behind the end")]
  [TestCase("a := pair(n)\nreturn uint32(-len(a))", TestName = "Stays: an unsigned constant with a sign")]
  [TestCase("a, b := pair(n), n\nreturn a[0] + b", TestName = "Stays: declared with another one")]
  [TestCase("var a, b []uint32 = pair(n), pair(n)\nreturn a[0] + b[0]", TestName = "Stays: two of one declaration")]
  [TestCase("var a any = pair(n)\nreturn first(a)", TestName = "Stays: of any type")]
  [TestCase("a := pair(n)\nfor a = range other(n) {\n}\nreturn a[0]", TestName = "Stays: set by a walk")]
  [TestCase("a := pair(n)\na, n = other(n)\nreturn a[0]", TestName = "Stays: one of two targets")]
  [TestCase("a := pair(n)\n*p = a[0]\nother(append(a, 1))\nreturn 1", TestName = "Stays: appended to")]
  [TestCase("a := pair(n)\nother(copy, len)\nreturn first(a, n)[0]", TestName = "Stays: a function named like one of Go")]
  [TestCase("binary := other(n)\na := pair(n)\nreturn binary.BigEndian.Uint32(a)", TestName = "Stays: a variable named like a package")]
  [TestCase("a := pair(n)\nreturn binary.BigEndian.AppendUint32(a, n)[0]", TestName = "Stays: a word appended")]
  [TestCase("h := pair\na := h(n)\nreturn a[0]", TestName = "Stays: the function has another name")]
  [TestCase("return n", TestName = "Stays: called by nobody")]
  public void AnArraySomethingElseMayHold_StaysASlice(string body) {
    var source = "const last = 5\n\n" + Pair + "\n" + Around(body);
    Becomes(source, source);
  }

  [TestCase("func f(x uint32) []uint32 {\n\tkept = []uint32{x}\n\treturn kept\n}", TestName = "Function stays: a global")]
  [TestCase("func f(x []uint32) []uint32 {\n\treturn x\n}", TestName = "Function stays: its parameter")]
  [TestCase("func f(x uint32) []uint32 {\n\tif x > 1 {\n\t\treturn []uint32{1}\n\t}\n\treturn []uint32{1, 2}\n}", TestName = "Function stays: two lengths")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn []uint32{}\n}", TestName = "Function stays: no element")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn make([]uint32, x)\n}", TestName = "Function stays: a length that is no constant")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn make([]uint32, 0, 2)\n}", TestName = "Function stays: only room")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn []uint32{1: x}\n}", TestName = "Function stays: an element at an index")]
  [TestCase("func f(x uint32) []string {\n\treturn []string{\"a\"}\n}", TestName = "Function stays: texts")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn nil\n}", TestName = "Function stays: nil")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn make([]uint32, 257)\n}", TestName = "Function stays: over a kilobyte")]
  [TestCase("func f(x uint32) []uint32 {\n\tpanic(\"no\")\n}", TestName = "Function stays: it never returns")]
  [TestCase("func f(x uint32) ([]uint32, bool) {\n\treturn []uint32{x}, true\n}", TestName = "Function stays: two results")]
  [TestCase("func f(x uint32) (r []uint32) {\n\treturn []uint32{x}\n}", TestName = "Function stays: a result with a name")]
  [TestCase("func f[T any](x T) []uint32 {\n\treturn []uint32{1}\n}", TestName = "Function stays: type parameters")]
  [TestCase("func f(x uint32) []uint32 {\n\treturn f(x)\n}", TestName = "Function stays: nothing but itself")]
  [TestCase("func (a *A) f(x uint32) []uint32 {\n\treturn []uint32{x}\n}\n\nfunc (b *B) f(x uint32) []uint32 {\n\treturn []uint32{x}\n}", TestName = "Function stays: two methods of one name")]
  [TestCase("type I interface {\n\tf(x uint32) []uint32\n}\n\nfunc f(x uint32) []uint32 {\n\treturn []uint32{x}\n}", TestName = "Function stays: a name of an interface")]
  [TestCase("type S struct {\n\tf uint32\n}\n\nfunc f(x uint32) []uint32 {\n\treturn []uint32{x}\n}", TestName = "Function stays: a name of a field")]
  [TestCase("func f(x uint32) any {\n\ta := []uint32{x}\n\treturn a\n}", TestName = "Function stays: a result of any type")]
  public void AFunctionThatGivesAnythingElse_StaysAsItIs(string function) {
    var source = function + "\n\nfunc g(n uint32) uint32 {\n\ta := f(n)\n\treturn a[0]\n}";
    Becomes(source, source);
  }

  [TestCase("func (c *C) Run(o *C) uint32 {\n\ts := o.mix(1)\n\treturn s[0]\n}", TestName = "Call: by another variable")]
  [TestCase("func (c *C) Run() uint32 {\n\th := c.mix\n\ts := h(1)\n\treturn s[0]\n}", TestName = "Call: by a value of the method")]
  public void AMethodCalledAnotherWay_StaysAsItIs(string caller) {
    var source = "func (c *C) mix(a uint32) []uint32 {\n\treturn []uint32{a, 1}\n}\n\n" + caller;
    Becomes(source, source);
  }

  [TestCase(1024, true, TestName = "Room: a kilobyte")]
  [TestCase(1025, false, TestName = "Room: a byte more")]
  [TestCase(1, true, TestName = "Room: one element")]
  public void AnArray_HasAtMostAKilobyte(int length, bool isValue) {
    var source = $"func f() []uint8 {{\n\treturn make([]uint8, {length})\n}}\n\nfunc g() uint8 {{\n\ta := f()\n\treturn a[0]\n}}";
    Becomes(source, isValue ? $"func f() [{length}]uint8 {{\n\treturn [{length}]uint8{{}}\n}}\n\nfunc g() uint8 {{\n\ta := f()\n\treturn a[0]\n}}" : source);
  }

  [TestCase("kept = s\nreturn 0", TestName = "Parameter keeps: a global")]
  [TestCase("s = append(s, 1)\nreturn s[0]", TestName = "Parameter keeps: grown")]
  [TestCase("t := s\nreturn t[0]", TestName = "Parameter keeps: a second name")]
  [TestCase("h := func() uint32 {\n\treturn s[0]\n}\nreturn h()", TestName = "Parameter keeps: a closure")]
  [TestCase("return other(s)", TestName = "Parameter keeps: another package")]
  public void AFunctionThatMayKeepItsArgument_GetsASliceOfItsOwn(string body) {
    var source = Pair + "\nfunc sum(s []uint32) uint32 {\n" + Lines(body) + "}\n\n" + Around("a := pair(n)\na = pair(sum(a))\nreturn a[0]");
    Becomes(source, source);
  }

  [Test]
  public void AWalkOverAWrittenParameter_CountsAsWriting() {
    const string Clear = "func wipe(s []uint32) uint32 {\n\ts[1] = 0\n\treturn 0\n}\n";
    var source = Pair + "\n" + Clear + "\n" + Around("a := pair(n)\nvar t uint32\nfor _, b := range a {\n\tt += b + wipe(a)\n}\nreturn t");
    Becomes(source, source);
  }

  [Test]
  public void AClosureThatCallsTheFunction_ReadsAnElementOfTheValue() => Becomes(
    Pair + "\n" + Around("a := pair(n)\nh := func() uint32 {\n\treturn pair(n)[0]\n}\nreturn h() + a[0]"),
    PairOfValues + Around("a := pair(n)\nh := func() uint32 {\n\treturn pair(n)[0]\n}\nreturn h() + a[0]"));

  [Test]
  public void AHelper_StaysAsItIs() {
    const string Helper = "func plyF() []uint32 {\n\treturn []uint32{1}\n}";
    Assert.That(Passed(Around("a := plyF()\nreturn a[0]"), Helper), Is.EqualTo(Around("a := plyF()\nreturn a[0]") + Helper));
  }

}
