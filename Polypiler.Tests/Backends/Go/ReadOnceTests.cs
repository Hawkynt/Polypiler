using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Values only the statement behind them reads (#4416). The packages are built and run in <c>tests/features/lang/go/be-go-stored-values.feature</c>.</summary>
[TestFixture]
public sealed class ReadOnceTests {

  private const string Before = "package p\n\ntype Name string\n\nconst size = 16\n\nconst wide int32 = 16\n\nvar shared []uint32\n\nvar count uint32\n\nfunc g(y uint32) uint32 {\ncount++\nreturn y\n}\n\nfunc made(n int32) *T {\nreturn &T{A: n}\n}\n\nfunc f(w []uint32, l *[]uint32, h *Hash, k, x int32, y uint32, d float64) uint32 {\n";

  private static string Print(GoFile tree) => GoPrinter.Print(tree).ReplaceLineEndings("\n");

  private static string Run(string body, bool isOrdered = false, bool hasNew = true) => Print(GoReadOnce.Run(GoSyntaxReader.ReadFile(Before + body + "\nend()\n}\n"), isOrdered, hasNew));

  private static string[] Lines(string text) => [.. text.Split('\n').Select(line => line.Trim()).SkipWhile(line => !line.StartsWith("func f(", StringComparison.Ordinal)).Skip(1).TakeWhile(line => line != "end()").Where(line => line.Length > 0)];

  private static void Stays(string body, bool isOrdered = false, bool hasNew = true) => Assert.That(string.Concat(Lines(Run(body, isOrdered, hasNew))).Replace(" ", "", StringComparison.Ordinal), Is.EqualTo(body.Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)));

  [TestCase("t := slices.Clone(w)\ntemp := t", "temp := slices.Clone(w)")]
  [TestCase("t := 5\nn := t", "n := 5", TestName = "a constant a variable is declared with")]
  [TestCase("t := g(y)\nvar n uint32 = t", "var n uint32 = g(y)")]
  [TestCase("t := g(y)\nh.A = t", "h.A = g(y)")]
  [TestCase("t := g(y)\ny = t", "y = g(y)")]
  [TestCase("t := g(y)\ny += t", "y += g(y)")]
  [TestCase("t := []uint32{y, 1}\nw = t", "w = []uint32{y, 1}")]
  [TestCase("t := h.N\nuse(t, k)", "use(h.N, k)")]
  [TestCase("t := h.N\nuse(w[k], t)", "use(w[k], h.N)")]
  [TestCase("t := g(y)\nh.take(k, t)", "h.take(k, g(y))")]
  [TestCase("t := g(y)\nreturn t", "return g(y)")]
  [TestCase("t := g(y)\nif t > 3 {\nk = 1\n}", "if g(y) > 3 {|k = 1|}")]
  [TestCase("t := g(y)\nswitch t {\ncase 1:\nk = 1\n}", "switch g(y) {|case 1:|k = 1|}")]
  [TestCase("t := parts(w)\nfor _, b := range *t {\nk += b\n}", "for _, b := range *parts(w) {|k += b|}")]
  [TestCase("t := parts(w, &T{A: 1})\nfor _, b := range t {\nk += b\n}", "for _, b := range parts(w, &T{A: 1}) {|k += b|}")]
  [TestCase("t := parts(w, &T{A: 1})[k]\nif t > 3 {\nk = 1\n}", "if parts(w, &T{A: 1})[k] > 3 {|k = 1|}")]
  [TestCase("t := h.V\nn := t.(uint32) ^ 1", "n := h.V.(uint32) ^ 1")]
  [TestCase("t := h.W\nn := t[k] ^ y", "n := h.W[k] ^ y")]
  [TestCase("t := h.O\nn := t.A", "n := h.O.A")]
  [TestCase("t := x + 1\nn := w[k:t]", "n := w[k : x+1]")]
  [TestCase("t := y ^ 1\nn := T{A: t, B: y}", "n := T{A: y ^ 1, B: y}")]
  [TestCase("t := y ^ 1\nn := [4]uint32{2: t}", "n := [4]uint32{2: y ^ 1}")]
  [TestCase("t := y ^ 1\nn := []uint32{t, y}", "n := []uint32{y ^ 1, y}")]
  [TestCase("t := g(y)\nm := 3\nn := t", "t := g(y)|m := 3|n := t", TestName = "one that a constant is declared behind")]
  [TestCase("t := y ^ 1\nn := !(t == 2)", "n := !(y^1 == 2)")]
  [TestCase("t := x + 1\nn := uint32(t) ^ y", "n := uint32(x+1) ^ y")]
  [TestCase("t := y ^ 1\nt2 := g(t)\nn := t2", "n := g(y ^ 1)", TestName = "one behind the other")]
  [TestCase("t := d * d\nn := t * d", "n := d * d * d")]
  [TestCase("t := d + d\nn := t - d", "n := d + d - d")]
  public void AValueReadOnce_StandsWhereItIsRead(string body, string expected) => Assert.That(string.Join('|', Lines(Run(body))), Is.EqualTo(expected));

  [TestCase("t := slices.Clone(w)\nh.W = &t", "h.W = new(slices.Clone(w))")]
  [TestCase("t := []uint32{y}\nh.W = &t", "h.W = &[]uint32{y}")]
  [TestCase("t := []uint32{y}\nuse(k, &t)", "use(k, &[]uint32{y})")]
  public void AnAddress_IsThatOfANewValue(string body, string expected) => Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));

  [Test]
  public void WithoutNew_OnlyALiteralHasAnAddress() {
    Stays("t := slices.Clone(w)\nh.W = &t", hasNew: false);
    Assert.That(Lines(Run("t := []uint32{y}\nh.W = &t", hasNew: false)), Is.EqualTo(new[] { "h.W = &[]uint32{y}" }));
  }

  [Test]
  public void WhereThePackageHasAFunctionNew_ItIsNotCalled() {
    var text = Print(GoReadOnce.Run(GoSyntaxReader.ReadFile("package p\n\nfunc new(x []uint32) *[]uint32 {\nreturn &x\n}\n\nfunc f(w []uint32, h *Hash) {\nt := slices.Clone(w)\nh.W = &t\n}\n"), false, true));
    Assert.That(text, Does.Contain("h.W = &t"));
  }

  /// <summary>Go computes calls from left to right, and reads variables beside them when it likes.</summary>
  [TestCase("t := g(y)\nuse(t, g(3))", "use(g(y), g(3))")]
  [TestCase("t := g(y)\nuse(t, g(3).N, &T{A: g(3)}, -g(4), slices.Clone(w))", "use(g(y), g(3).N, &T{A: g(3)}, -g(4), slices.Clone(w))")]
  [TestCase("k := x\nt := g(y)\nuse(t, &k)", "use(g(y), &k)")]
  [TestCase("t := &made(3).T\nuse(t, h.next(3))", "use(&made(3).T, h.next(3))")]
  [TestCase("t := x + 1\nuse(g(3), t)", "use(g(3), x+1)")]
  [TestCase("t := h.N\nuse(g(3), t)", null)]
  [TestCase("t := g(y)\nuse(g(3), t)", null)]
  [TestCase("t := g(y)\nuse(t, count)", null)]
  [TestCase("t := g(y)\nuse(t, h.N)", null)]
  [TestCase("t := g(y)\nuse(t, w[k])", null)]
  [TestCase("t := g(y)\nuse(t, y/3)", null)]
  [TestCase("t := g(y)\nuse(t, g(h.N))", null)]
  [TestCase("t := g(y)\nuse(t, h.O.next(3))", null)]
  [TestCase("t := h.N\nuse(t, g(3))", null)]
  [TestCase("t := &h.O.T\nuse(t, g(3))", null)]
  [TestCase("t := *made(3)\nuse(t, g(3))", null)]
  [TestCase("t := g(y)\n(*l)[k] = t", null)]
  [TestCase("t := g(y)\nshared[k] = t", null)]
  [TestCase("t := g(y)\nh.O.A = t", null)]
  [TestCase("t := g(y)\nw[k] ^= t", null)]
  [TestCase("t := g(y)\nw[k] = t", "w[k] = g(y)")]
  public void BesideACall_AValueKeepsItsTurn(string body, string? expected) {
    if (expected is null)
      Stays(body);
    else
      Assert.That(Lines(Run(body))[^1], Is.EqualTo(expected));
  }

  /// <summary>
  /// A conversion and what Go builds in are no calls: <c>float64(h.U) + h.next()</c> gives the field behind the call
  /// with the go compiler, and the length of a map, the bytes a string is made of and the elements appended may be others then.
  /// </summary>
  [TestCase("t := float64(h.U)\nuse(t, g(3))", null)]
  [TestCase("t := []byte(h.S)\nuse(t, g(3))", null)]
  [TestCase("t := Name(h.S)\nuse(t, g(3))", null)]
  [TestCase("t := string(raw(3))\nuse(t, g(3))", null)]
  [TestCase("t := len(h.M)\nuse(t, g(3))", null)]
  [TestCase("t := append([]uint32{}, w...)\nuse(t, g(3))", null)]
  [TestCase("t := int32(g(y) + count)\nuse(t, g(3))", null)]
  [TestCase("t := int32(uint32(g(y)))\nuse(t, g(3))", "use(int32(uint32(g(y))), g(3))")]
  [TestCase("t := Name(g(y))\nuse(t, g(3))", "use(Name(g(y)), g(3))")]
  [TestCase("t := g(y)\nuse(t, int32(g(3)))", "use(g(y), int32(g(3)))")]
  [TestCase("t := g(y)\nuse(t, len(made(3)))", "use(g(y), len(made(3)))")]
  [TestCase("t := g(y)\nuse(t, uint32(k))", "use(g(y), uint32(k))")]
  [TestCase("t := g(y)\nuse(t, len(w))", "use(g(y), len(w))")]
  [TestCase("m := h.M\nt := g(y)\nuse(t, len(m))", null)]
  [TestCase("m := h.M\nt := g(y)\nuse(t, uint32(len(m)))", null)]
  [TestCase("b := raw(3)\nt := g(y)\nuse(t, string(b))", null)]
  [TestCase("b := raw(3)\nt := g(y)\nuse(t, append(b, 1))", null)]
  [TestCase("c := closure(3)\nt := c(y)\nuse(t, g(3))", "use(c(y), g(3))")]
  [TestCase("c := closure(3)\nc = closure(4)\nd := func() {\nc = nil\n}\nt := c(y)\nuse(t, d(3))", null)]
  public void WhatIsNoCall_KeepsItsTurn(string body, string? expected) => Assert.That(Lines(Run(body))[^1], Is.EqualTo(expected ?? body.Split('\n')[^1]));

  /// <summary>A function that writes nothing may still never end, or panic with what it likes: what may panic beside it stays the first.</summary>
  [TestCase("t := w[k]\nuse(t, spin(y))", null)]
  [TestCase("t := w[k]\nuse(t, plyDivInt32(7, k))", null)]
  [TestCase("t := plyDivInt32(7, k)\nuse(w[k], t)", null)]
  [TestCase("t := x + 1\nuse(t, spin(y))", "use(x+1, spin(y))")]
  [TestCase("t := w[k]\nuse(t, w[x])", "use(w[k], w[x])")]
  [TestCase("t := w[k]\nuse(t, bits.Len32(w[x]))", "use(w[k], bits.Len32(w[x]))")]
  public void BesideAFunctionThatMayNeverEnd_AReadThatMayPanicKeepsItsTurn(string body, string? expected) {
    var text = Print(GoReadOnce.Run(GoSyntaxReader.ReadFile(Before.Replace("func made(", "func spin(y uint32) uint32 {\nfor {\n}\n}\n\nfunc made(", StringComparison.Ordinal) + body + "\nend()\n}\n"), false, true));
    Assert.That(Lines(text)[^1], Is.EqualTo(expected ?? body.Split('\n')[^1]));
  }

  /// <summary>The method of an interface that is <c>nil</c> panics, and Go leaves open whether in front of the call among its arguments.</summary>
  [TestCase("o := Object(h)\nt := g(y)\no.put(t)", "o.put(t)")]
  [TestCase("o := Object(h)\nt := w[k]\no.put(t)", "o.put(t)")]
  [TestCase("o := Object(h)\nt := x + 1\no.put(t)", "o.put(x + 1)")]
  [TestCase("o := &Hash{}\nt := g(y)\no.put(t)", "o.put(g(y))")]
  public void AReceiverThatMayBeNil_IsNotAskedBeforeItsArguments(string body, string expected) => Assert.That(Lines(Run(body))[^1], Is.EqualTo(expected));

  /// <summary>A closure reads the variable as well, but nothing writes it behind its declaration.</summary>
  [Test]
  public void AVariableNothingWrites_IsReadWhenever() => Assert.That(Lines(Run("c := func() uint32 { return y }\nt := g(3)\nuse(t, y, c)")), Does.Contain("use(g(3), y, c)"));

  /// <summary>The address of a field of a pointer is none of the pointer.</summary>
  [Test]
  public void AFieldOfAPointer_IsAPlaceNoCallMoves() => Assert.That(Lines(Run("c := &Hash{}\nstart(&c.Base)\nt := g(y)\nc.A = t")), Does.Contain("c.A = g(y)"));

  /// <summary>What is sliced may be an array, and the method of a value may take its address: the call writes the variable then.</summary>
  [TestCase("a := [4]uint32{1, 2}\nt := fill(a[:])\nuse(t, a)", false)]
  [TestCase("a := [4]uint32{1, 2}\nt := fill(a[1:3])\nuse(t, a)", false)]
  [TestCase("a := digest(w)\nt := fill(a[:])\nuse(t, a)", false)]
  [TestCase("var a [4]uint32\nt := fill(a[:])\nuse(t, a)", false)]
  [TestCase("a := []uint32{1, 2}\nt := fill(a[:1])\nuse(t, a)", true)]
  [TestCase("a := make([]uint32, 4)\nt := fill(a[:1])\nuse(t, a)", true)]
  [TestCase("a := slices.Clone(w)\nt := fill(a[:1])\nuse(t, a)", true)]
  [TestCase("var a []uint32\nt := fill(a[:0])\nuse(t, a)", true)]
  [TestCase("t := fill(w[:1])\nuse(t, w)", true)]
  [TestCase("a := T{A: 1}\nt := a.next()\nuse(t, a)", false)]
  [TestCase("a := h.V\nt := a.next()\nuse(t, a)", false)]
  [TestCase("a := &T{A: 1}\nt := a.next()\nuse(t, a)", true)]
  [TestCase("a := made(3)\nt := a.next()\nuse(t, a)", true)]
  [TestCase("t := h.next()\nuse(t, h)", true)]
  public void AVariableACallMayReach_IsReadInItsTurn(string body, bool isJoined) => Assert.That(Lines(Run(body)), Has.Some.EqualTo(isJoined ? body.Split('\n')[^1].Replace("t,", body.Split('\n')[^2][5..] + ",", StringComparison.Ordinal) : body.Split('\n')[^1]));

  /// <summary>A function that only reads may stand beside what the value reads, where only one of the two may panic.</summary>
  [Test]
  public void AFunctionThatWritesNothing_MayStandBesideAVariable() {
    const string Sum = "func sum(l []uint32) uint32 {\ns := uint32(0)\nfor _, x := range l {\ns += x\n}\nreturn s\n}\n";
    static string Text(string more, string value = "count") => Print(GoReadOnce.Run(GoSyntaxReader.ReadFile("package p\n\nvar count uint32\n\n" + more + "\nfunc f(h *Hash) {\nt := " + value + "\nuse(t, sum(h.W))\n}\n"), false, true));
    Assert.Multiple(() => {
      Assert.That(Text(Sum), Does.Contain("use(count, sum(h.W))"));
      Assert.That(Text(Sum, "h.N"), Does.Contain("use(t, sum(h.W))"), "the function may panic, and so may the read of a field");
      Assert.That(Text(Sum.Replace("s += x", "l[0] = x", StringComparison.Ordinal)), Does.Contain("use(t, sum(h.W))"));
      Assert.That(Text(""), Does.Contain("use(t, sum(h.W))"));
    });
  }

  [TestCase("y = 1", TestName = "assigned")]
  [TestCase("y++", TestName = "stepped")]
  [TestCase("p := &y", TestName = "its address taken")]
  [TestCase("p := &y.A", TestName = "the address of a field of it taken")]
  [TestCase("y, z := g2(3)", TestName = "given one of two results")]
  [TestCase("for y = range w {\n}", TestName = "set by a range")]
  public void AVariableOfAClosureThatIsWritten_IsReadInItsTurn(string write) => Assert.That(Lines(Run("c := func() {\n" + write + "\n}\nt := g(3)\nuse(t, y, c)")), Does.Contain("use(t, y, c)"));

  [TestCase("t := x + 1\nn := t > 3 && k > 2", "n := x+1 > 3 && k > 2")]
  [TestCase("t := g(y)\nn := t > 3 || k > 2", "n := g(y) > 3 || k > 2")]
  [TestCase("t := x + 1\nn := k > 2 && t > 3", "n := k > 2 && x+1 > 3")]
  [TestCase("t := g(y)\nn := k > 2 && t > 3", null)]
  [TestCase("t := w[k]\nn := k > 2 || t > 3", null)]
  public void BehindAnd_StandsOnlyWhatDoesNothing(string body, string? expected) {
    if (expected is null)
      Stays(body);
    else
      Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));
  }

  [TestCase("a := g(y)\nn := a", TestName = "a name of the source")]
  [TestCase("t := g(y)\nn := t\nm := t", TestName = "read again")]
  [TestCase("t := g(y)\nk = 1\nn := t", TestName = "another statement between")]
  [TestCase("t := g(y)\nn := t + t", TestName = "read twice in one statement")]
  [TestCase("t := g(y)\nc := func() uint32 {\nreturn t\n}", TestName = "read in a closure")]
  [TestCase("t := func() {\n}\nc := t", TestName = "a closure")]
  [TestCase("t := g(y)\nfor k < t {\nk++\n}", TestName = "read by every pass")]
  [TestCase("t := g(y)\nfor _, b := range w {\nk += b + t\n}", TestName = "read in the body")]
  [TestCase("t := g(y)\nif k > 1 {\ny = t\n}", TestName = "read in an arm")]
  [TestCase("t := g(y)\nif n := t; n > 1 {\nk = 1\n}", TestName = "read by the first statement of an if")]
  [TestCase("t := h.V\nswitch v := t.(type) {\ncase uint32:\nk = 1\n}", TestName = "a switch of types")]
  [TestCase("t := k\nt++", TestName = "stepped, the name")]
  [TestCase("t := k\nt = 5", TestName = "written, the name")]
  [TestCase("t := x + 1\nw[t] = y", TestName = "a place")]
  [TestCase("t := h.O\nt.A = y", TestName = "a place of what may be a value")]
  [TestCase("t, t2 := g2(y)\nn := t", TestName = "two results, one read")]
  [TestCase("t := 5\nuse(t)", TestName = "a constant")]
  [TestCase("t := -5\nuse(t)", TestName = "a negative constant")]
  [TestCase("t := size\nuse(t)", TestName = "a named constant")]
  [TestCase("t := size*2 + 1\nuse(t)", TestName = "a sum of constants")]
  [TestCase("t := math.MaxInt64\nuse(t)", TestName = "a constant of the library")]
  [TestCase("t := min(3, size)\nuse(t)", TestName = "the smaller of two constants")]
  [TestCase("t := int32(8)\nn := t * k", TestName = "a constant with a type")]
  [TestCase("t := 1 << k\nn := uint32(t)", TestName = "a shift whose type the place would give")]
  [TestCase("t := d * d\nn := t + d", TestName = "a product Go could round with the sum")]
  [TestCase("t := d * d\nn := d - t", TestName = "a product Go could round with the difference")]
  [TestCase("t := -(d * d)\nn := t + d", TestName = "a negative product")]
  [TestCase("t := d * d\nd += t", TestName = "a product added to a variable")]
  [TestCase("t := d * d\nn := -t", TestName = "the negative of a product")]
  [TestCase("t := T{A: 1}\nif t == h.T {\nk = 1\n}", TestName = "a literal whose brace would open the body")]
  [TestCase("t := h2(k)\nt.reset()", TestName = "the receiver of a method")]
  [TestCase("t := digest(w)\nn := t[:]", TestName = "the slice of an array")]
  [TestCase("t := digest(w)\nn := &t[0]", TestName = "the address of an element")]
  [TestCase("t := &T{A: 1}\nn := *t", TestName = "the value of a new pointer")]
  [TestCase("t := closure(y)\nt(3)", TestName = "a function that is called")]
  [TestCase("t := w[k]\nw[k] = t", TestName = "a store of what stands there, which go vet refuses")]
  [TestCase("t := g(y)\nn, m := g2(t), h.N", TestName = "one of two values, beside a field")]
  public void AnyOtherVariable_Stays(string body) => Stays(body);

  [TestCase("t := wide\nuse(t)", "use(wide)", TestName = "a named constant with a type")]
  public void AValueWithAType_Goes(string body, string expected) => Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));

  /// <summary>Where a program can tell two traps apart, the first one stays the first.</summary>
  [TestCase("t := w[x]\nuse(w[k], t)", false)]
  [TestCase("t := w[x]\nuse(k, t)", true)]
  [TestCase("t := x + 1\nuse(w[k], t)", true)]
  public void WhereTrapsAreToldApart_OnlyOneOfTheTwoMayTrap(string body, bool isJoined) => Assert.That(Lines(Run(body, true)), Has.Length.EqualTo(isJoined ? 1 : 2));

  [Test]
  public void APackageWithTwoInits_IsRead() => Assert.That(Print(GoReadOnce.Run(GoSyntaxReader.ReadFile("package p\n\ntype T struct {\nA uint32\n}\n\nfunc init() {\nt := g(3)\nuse(T{t})\n}\n\nfunc init() {\nstart()\n}\n"), false, true)), Does.Contain("use(T{g(3)})"));

  [Test]
  public void ANestedBlockAndAClosure_AreLookedAt() => Assert.That(Lines(Run("for i := range w {\nt := g(y)\nn := t\n}\nc := func() {\nt := g(3)\nn := t\n}")), Is.EqualTo(new[] { "for i := range w {", "n := g(y)", "}", "c := func() {", "n := g(3)", "}" }));

  [Test]
  public void TheCommentsOfBoth_Stay() => Assert.That(Lines(Run("// first\nt := g(y)\n// second\nn := t")), Is.EqualTo(new[] { "// first", "// second", "n := g(y)" }));

  [Test]
  public void AHelper_StaysAsItIs() {
    var tree = GoSyntaxReader.ReadFile(Before + "t := g(y)\nn := t\nreturn n\n}\n");
    var helpers = tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl function ? function with { IsHelper = true } : declaration)] };
    Assert.That(Print(GoReadOnce.Run(helpers, false, true)), Is.EqualTo(Print(helpers)));
  }

  [Test]
  public void NoPackage_IsRefused() => Assert.That(() => GoReadOnce.Run(null!, false, true), Throws.ArgumentNullException);

}
