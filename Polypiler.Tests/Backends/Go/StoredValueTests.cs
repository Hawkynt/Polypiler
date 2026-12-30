using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Variables that hold a value for the one store behind them. The packages are built and run in <c>tests/features/lang/go/be-go-stored-values.feature</c>.</summary>
[TestFixture]
public sealed class StoredValueTests {

  private const string Before = "package p\n\nvar shared []uint32\n\nfunc f(w []uint32, l *[]uint32, h *Hash, k, x int32, y uint32) uint32 {\n";

  private static string Run(string body, bool isOrdered = false) => GoPrinter.Print(GoStoredValues.Run(GoSyntaxReader.ReadFile(Before + body + "\nreturn y\n}\n"), isOrdered)).Replace("\r\n", "\n", StringComparison.Ordinal);

  private static string[] Lines(string text) => [.. text.Split('\n').Select(line => line.Trim()).SkipWhile(line => !line.StartsWith("func f(", StringComparison.Ordinal)).Skip(1).TakeWhile(line => line != "return y").Where(line => line.Length > 0)];

  [TestCase("t := w[k] + y\nw[k] = t", "w[k] = w[k] + y")]
  [TestCase("t12 := y ^ 1\n(*l)[k] = t12", "(*l)[k] = y ^ 1")]
  [TestCase("t := y ^ 1\nh.A = t", "h.A = y ^ 1")]
  [TestCase("t := y ^ 1\nw[k] ^= t", "w[k] ^= y ^ 1")]
  [TestCase("t := 5\nw[k] = t", "w[k] = 5")]
  [TestCase("spill2 := bits.RotateLeft32(y, 7)\nw[0] = spill2", "w[0] = bits.RotateLeft32(y, 7)")]
  [TestCase("t := binary.LittleEndian.Uint32(h.B[4:])\nw[1] = t", "w[1] = binary.LittleEndian.Uint32(h.B[4:])")]
  [TestCase("t := []uint32{y, 1}\nh.W = t", "h.W = []uint32{y, 1}")]
  [TestCase("t := y ^ 1\ny = t", "y = y ^ 1")]
  public void AValueForOneStore_IsWrittenIntoIt(string body, string expected) => Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));

  [TestCase("t := x + 1\nw[t] = y", "w[x+1] = y")]
  [TestCase("t := plyFloatToInt32Checked(z)\nw[t] = y", "w[plyFloatToInt32Checked(z)] = y")]
  [TestCase("t := h.L\n(*t)[2] = y", "(*h.L)[2] = y")]
  [TestCase("t := h.W\nt[2] = y", "h.W[2] = y")]
  [TestCase("t := x + 1\nt2 := y ^ 1\nw[t] = t2", "w[x+1] = y ^ 1")]
  [TestCase("t := h.L\nt2 := x + 1\nt3 := y ^ 1\n(*t)[t2] = t3", "(*h.L)[x+1] = y ^ 1")]
  [TestCase("t := x + 1\nh.Rows[t].A = y", "h.Rows[x+1].A = y")]
  [TestCase("t := x + 1\n*h.Refs[t] = y", "*h.Refs[x+1] = y")]
  [TestCase("t := x + 1\nh.Rows[t][k] = y", "h.Rows[x+1][k] = y")]
  public void APlaceForOneStore_IsWrittenIntoIt(string body, string expected) => Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));

  /// <summary>What a call writes, the place must not read behind it: Go leaves that order open.</summary>
  [TestCase("t := g(y)\nw[k] = t", "w[k] = g(y)")]
  [TestCase("t := g(y)\nh.A = t", "h.A = g(y)")]
  [TestCase("t := g(y)\ny = t", "y = g(y)")]
  [TestCase("t := x + 1\nw[t] = g(y)", "w[x+1] = g(y)")]
  public void ACall_IsWrittenIntoAPlaceItCannotMove(string body, string expected) => Assert.That(Lines(Run(body)), Is.EqualTo(new[] { expected }));

  [TestCase("t := g(y)\n(*l)[k] = t")]
  [TestCase("t := g(y)\nshared[k] = t")]
  [TestCase("t := g(y)\nh.L.A = t")]
  [TestCase("t := g(y)\nw[h.N] = t")]
  [TestCase("t := g(y)\nw[k/x] = t")]
  [TestCase("t := h.N\nw[t] = g(y)")]
  [TestCase("t := h.m(y)\n(*l)[k] = t")]
  [TestCase("t := x + 1\n(*l)[g(t)] = y")]
  [TestCase("t := x + 1\nl.at(k).A = t + g(y)")]
  [TestCase("t := func() uint32 { return y }()\n(*l)[k] = t")]
  [TestCase("t := k\nw[t] = g(y)\nc := &k\n*c = 1")]
  [TestCase("t := k / x\nw[t] = g(y)")]
  [TestCase("t := g(x)\nw[t] = g(y)")]
  [TestCase("k := x\nc := func() { k++ }\nc()\nt := g(y)\nw[k] = t")]
  public void ACallThatMayMoveThePlace_KeepsItsName(string body) => Assert.That(Lines(Run(body)), Does.Contain(body.Split('\n').First(line => line.StartsWith("t := ", StringComparison.Ordinal)).Split('{')[0].Trim()).Or.Some.StartsWith("t := func"));

  [TestCase("a := y ^ 1\nw[k] = a", TestName = "a name of the source")]
  [TestCase("t := y ^ 1\nw[k] = t\nw[0] = t", TestName = "read again")]
  [TestCase("t := y ^ 1\nw[k] = 1\nw[0] = t", TestName = "another statement between")]
  [TestCase("t := y ^ 1\nw[k] = t + t", TestName = "read twice")]
  [TestCase("t := 1 << k\nw[k] = t", TestName = "a shift whose type the place would give")]
  [TestCase("t := 2\nw[t] = y", TestName = "an index that would be a constant")]
  [TestCase("t := y ^ 1\nw[k], w[0] = t, 1", TestName = "two places")]
  [TestCase("t := y ^ 1\nw[k] = 1 + t", TestName = "a part of the value")]
  [TestCase("t := func() {}\nh.F = t", TestName = "a closure")]
  [TestCase("t := y ^ 1\nif t == 0 {\nw[k] = 1\n}", TestName = "a condition")]
  [TestCase("t := y ^ 1\nu := t", TestName = "a declaration")]
  [TestCase("t := h.V\nt.A = y", TestName = "a field of what may be a value")]
  [TestCase("t, t2 := g2(y)\nw[k] = t", TestName = "two results")]
  [TestCase("var t uint32 = 5\nw[k] = t", TestName = "a type of its own")]
  [TestCase("t := x + 1\nw[func() int32 { return t }()] = y", TestName = "read in a closure")]
  [TestCase("t := []uint32{y, 1}\nw = t", TestName = "a new slice for a variable, which may become an array")]
  [TestCase("t := make([]uint32, 4)\nw = t", TestName = "a slice made for a variable")]
  [TestCase("t := w[k]\nw[k] = t", TestName = "a store of what stands there, which go vet refuses")]
  public void AnyOtherVariable_Stays(string body) => Assert.That(string.Concat(Lines(Run(body))).Replace(" ", "", StringComparison.Ordinal), Is.EqualTo(body.Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)));

  /// <summary>Where a program can tell two traps apart, the first one stays the first.</summary>
  [TestCase("t := w[x]\nw[k] = t", false)]
  [TestCase("t := h.L\n(*t)[k] = y / 3", false)]
  [TestCase("t := y ^ 1\nw[k] = t", true)]
  [TestCase("t := w[x]\ny = t", true)]
  [TestCase("t := x + 1\nw[t] = y", true)]
  [TestCase("t := h.N\nw[t] = y", false)]
  [TestCase("t := x << 2\nw[k] = t", false)]
  [TestCase("t := h.V.(uint32)\nw[k] = t", false)]
  [TestCase("t := g(y)\nw[k] = t", false)]
  public void WhereTrapsAreToldApart_OnlyOneOfTheTwoMayTrap(string body, bool isJoined) => Assert.That(Lines(Run(body, true)), Has.Length.EqualTo(isJoined ? 1 : 2));

  [Test]
  public void ANestedBlockAndAClosure_AreLookedAt() => Assert.That(Lines(Run("for i := range w {\nt := y ^ 1\nw[i] = t\n}\nc := func() {\nt := y ^ 2\nw[k] = t\n}\nc()")), Is.EqualTo(new[] { "for i := range w {", "w[i] = y ^ 1", "}", "c := func() {", "w[k] = y ^ 2", "}", "c()" }));

  [Test]
  public void TheCommentsOfBoth_Stay() => Assert.That(Lines(Run("// first\nt := y ^ 1\n// second\nw[k] = t")), Is.EqualTo(new[] { "// first", "// second", "w[k] = y ^ 1" }));

  [Test]
  public void AHelper_StaysAsItIs() {
    var tree = GoSyntaxReader.ReadFile(Before + "t := y ^ 1\nw[k] = t\nreturn y\n}\n");
    var helpers = tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl function ? function with { IsHelper = true } : declaration)] };
    Assert.That(GoPrinter.Print(GoStoredValues.Run(helpers, false)), Is.EqualTo(GoPrinter.Print(helpers)));
  }

  [Test]
  public void NoPackage_IsRefused() => Assert.That(() => GoStoredValues.Run(null!, false), Throws.ArgumentNullException);

}
