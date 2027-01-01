using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Zeros stored into a slice that has just been made (#4437). The packages are built and run in <c>tests/features/lang/go/be-go-capacities.feature</c>.</summary>
[TestFixture]
public sealed class ZeroFillTests {

  private const string Constants = "const rounds int32 = 8\n\nconst text = \"a\"\n\n";

  /// <summary>The statements of a function after the pass, without the tabs.</summary>
  private static string Body(string body) {
    var tree = GoZeroFills.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations(Constants + $"func F(a []int32, s *S, n int32) []uint8 {{\n{body}\n}}\n")));
    return string.Join("\n", GoPrinter.Print(tree.Declarations[^1]).Split("{\n", 2)[1].Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));
  }

  private static string Loop(string header, string body = "l[i] = 0") => $"for {header} {{\n{body}\n}}";

  /// <summary>Whether the statements between a slice and its use are gone.</summary>
  private static bool IsGone(string made, string statements) => Body($"{made}\n{statements}\nreturn l") == $"{made}\nreturn l";

  [TestCase("8", "i := range l", true)]
  [TestCase("n", "i := range l", true)]
  [TestCase("8", "i := int32(0); i < 8; i++", true)]
  [TestCase("8", "i := int32(0); i < 7; i++", true)]
  [TestCase("8", "i := int32(0); i < 9; i++", false)]
  [TestCase("8", "i := int32(0); i <= 7; i++", false)]
  [TestCase("8", "i := int32(3); i < 8; i++", true)]
  [TestCase("8", "i := int32(0); i < 8; i += 2", true)]
  [TestCase("8", "i := int32(0); i < 8; i += n", false)]
  [TestCase("8", "i := int32(-1); i < 8; i++", false)]
  [TestCase("8", "i := n; i < 8; i++", false)]
  [TestCase("8", "i := int32(7); i >= 0; i--", false)]
  [TestCase("8", "i := int32(0); i < 8; j++", false)]
  [TestCase("8", "i := int32(0); j < 8; i++", false)]
  [TestCase("8", "i = 0; i < 8; i++", false)]
  [TestCase("8", "", false)]
  [TestCase("8", "i := range 8", true)]
  [TestCase("8", "i := range 9", false)]
  [TestCase("8", "i := range a", false)]
  [TestCase("8", "i = range l", false)]
  [TestCase("8", "_, i := range l", false)]
  [TestCase("8", "range l", false)]
  [TestCase("rounds", "i := int32(0); i < rounds; i++", true)]
  [TestCase("rounds", "i := int32(0); i < 8; i++", true)]
  [TestCase("16", "i := int32(0); i < rounds; i++", true)]
  [TestCase("4", "i := int32(0); i < rounds; i++", false)]
  [TestCase("n", "i := int32(0); i < n; i++", true)]
  [TestCase("n", "i := range n", true)]
  [TestCase("n", "i := int32(0); i < m; i++", false)]
  [TestCase("n", "i := int32(0); i < 8; i++", false)]
  [TestCase("8", "i := int32(0); i < n; i++", false)]
  [TestCase("len(a)", "i := int32(0); i < int32(len(a)); i++", true)]
  [TestCase("len(a)", "i := range a", true)]
  [TestCase("g()", "i := int32(0); i < g(); i++", false)]
  public void ALoopWithinTheLength_IsGone(string length, string header, bool isGone) => Assert.That(IsGone($"l := make([]uint8, {length})", Loop(header)), Is.EqualTo(isGone));

  [TestCase("uint8", "0", true)]
  [TestCase("uint8", "uint8(0)", true)]
  [TestCase("uint8", "1", false)]
  [TestCase("uint8", "g(0)", false)]
  [TestCase("float64", "0", true)]
  [TestCase("float64", "0.0", true)]
  [TestCase("float64", "0.5", false)]
  [TestCase("float64", "math.Copysign(0, -1)", false)]
  [TestCase("float64", "-0.0", false)]
  [TestCase("bool", "false", true)]
  [TestCase("bool", "true", false)]
  [TestCase("string", "\"\"", true)]
  [TestCase("string", "\"a\"", false)]
  [TestCase("any", "nil", true)]
  [TestCase("any", "0", false)]
  [TestCase("any", "false", false)]
  [TestCase("any", "\"\"", false)]
  [TestCase("*S", "nil", true)]
  [TestCase("*S", "x", false)]
  [TestCase("[]uint8", "nil", true)]
  [TestCase("big.Int", "0", false)]
  public void OnlyTheZeroValueOfTheType_IsThereAlready(string element, string value, bool isGone)
    => Assert.That(IsGone($"l := make([]{element}, 8)", Loop("i := range l", $"l[i] = {value}")), Is.EqualTo(isGone));

  [TestCase("l[i] = 0\ng()")]
  [TestCase("g()")]
  [TestCase("k[i] = 0")]
  [TestCase("l[0] = 0")]
  [TestCase("l[i+1] = 0")]
  [TestCase("l[i] += 0")]
  [TestCase("l[i], k[i] = 0, 0")]
  [TestCase("l = nil")]
  public void AnotherLoop_Stays(string body) => Assert.That(IsGone("l := make([]uint8, 8)", Loop("i := range l", body)), Is.False);

  [Test]
  public void AConvertedIndex_IsTheCounter() => Assert.That(IsGone("l := make([]uint8, 8)", Loop("i := int64(0); i < int64(8); i++", "l[int32(i)] = 0")), Is.True);

  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl = append(l, 0)\n}", "make([]uint8, 8)")]
  [TestCase("make([]uint8, 0, n)", "for i := int32(0); i < n; i++ {\nl = append(l, 0)\n}", "make([]uint8, n)")]
  [TestCase("make([]*S, 0, 8)", "for range 8 {\nl = append(l, nil)\n}", "make([]*S, 8)")]
  [TestCase("make([]uint8, 0, len(a))", "for i := int32(0); i < int32(len(a)); i++ {\nl = append(l, 0)\n}", "make([]uint8, len(a))")]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 7; i++ {\nl = append(l, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(1); i < 8; i++ {\nl = append(l, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i += 2 {\nl = append(l, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl = append(l, 1)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl = append(l, 0, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl = append(k, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl = grown(l, 0)\n}", null)]
  [TestCase("make([]uint8, 0, 8)", "for i := int32(0); i < 8; i++ {\nl[i] = 0\n}", null)]
  [TestCase("make([]uint8, 0, len(a))", "for range a {\nl = append(l, 0)\n}", null)]
  [TestCase("make([]uint8, 1, 8)", "for i := int32(0); i < 8; i++ {\nl = append(l, 0)\n}", null)]
  [TestCase("make([]uint8, 8)", "for i := int32(0); i < 8; i++ {\nl = append(l, 0)\n}", null)]
  public void ZerosAppendedUpToTheCapacity_AreTheLength(string made, string loop, string? now)
    => Assert.That(Body($"l := {made}\n{loop}\nreturn l"), Is.EqualTo(now is null ? $"l := {made}\n{loop}\nreturn l" : $"l := {now}\nreturn l"));

  [TestCase("k := make([]uint8, 8)", true)]
  [TestCase("m := int32(len(a))", true)]
  [TestCase("var k [8]uint8", true)]
  [TestCase("k := g()", false)]
  [TestCase("k := s.g()", false)]
  [TestCase("k := l", false)]
  [TestCase("k := &n", false)]
  [TestCase("k := func() {\n}", false)]
  [TestCase("k, n := a, 9", false)]
  [TestCase("n = 9", false)]
  [TestCase("l[0] = 1", false)]
  [TestCase("g()", false)]
  public void WhatStandsInBetween_OnlyDeclares(string between, bool isGone)
    => Assert.That(Body($"l := make([]uint8, n)\n{between}\nfor i := int32(0); i < n; i++ {{\nl[i] = 0\n}}\nreturn l").Contains("for ", StringComparison.Ordinal), Is.Not.EqualTo(isGone));

  [Test]
  public void TwoSlicesInARow_LoseBothLoops()
    => Assert.That(Body("l := make([]uint8, n)\nk := make([]bool, 4)\nfor i := range l {\nl[i] = 0\n}\nfor i := range k {\nk[i] = false\n}\nreturn g(l, k)"), Is.EqualTo("l := make([]uint8, n)\nk := make([]bool, 4)\nreturn g(l, k)"));

  [TestCase("")]
  [TestCase("\nl = nil")]
  public void ASliceNothingReadsLater_KeepsItsLoop(string after) => Assert.That(Body($"l := make([]uint8, 8)\nfor i := range l {{\nl[i] = 0\n}}{after}"), Does.Contain("for i := range l"));

  [TestCase("l := []uint8{}")]
  [TestCase("l := make(map[int32]uint8)")]
  [TestCase("l := grown([]uint8, 8)")]
  [TestCase("l := s.make([]uint8, 8)")]
  [TestCase("l = make([]uint8, 8)")]
  [TestCase("l, k := make([]uint8, 8), 1")]
  [TestCase("s.l = make([]uint8, 8)")]
  [TestCase("l := a")]
  public void AnotherValue_KeepsItsLoop(string made) => Assert.That(IsGone(made, Loop("i := range l")), Is.False);

  [Test]
  public void TheHelpersAndOtherDeclarations_Stay() {
    var tree = new GoFile([], "p", [], [.. GoSyntaxReader.ReadDeclarations("var x int32\n\nfunc F() []uint8 {\nl := make([]uint8, 8)\nfor i := range l {\nl[i] = 0\n}\nreturn l\n}\n").Select(declaration => declaration with { IsHelper = true })]);
    var after = GoZeroFills.Run(tree);
    Assert.That(after.Declarations.Select(GoPrinter.Print), Is.EqualTo(tree.Declarations.Select(GoPrinter.Print)));
    Assert.That(() => GoZeroFills.Run(null!), Throws.ArgumentNullException);
  }

}
