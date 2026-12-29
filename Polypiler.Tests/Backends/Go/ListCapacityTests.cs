using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Slices made with the capacity their appends need (#3900, #4437). The packages are built and run in <c>tests/features/lang/go/be-go-capacities.feature</c>.</summary>
[TestFixture]
public sealed class ListCapacityTests {

  private const string Constants = "const rounds int32 = 8\n\nconst many int32 = 70000\n\nconst below int32 = -1\n\nconst text = \"a\"\n\n";

  /// <summary>The statements of a function after the pass, without the tabs.</summary>
  private static string Body(string body) {
    var tree = GoListCapacities.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations(Constants + $"func F(a []int32, p *[]int32, s *S, n int32, f func(func(int32, int32) bool)) []uint8 {{\n{body}\n}}\n")));
    return Lines(GoPrinter.Print(tree.Declarations[^1]).Split("{\n", 2)[1]);
  }

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));

  /// <summary>The capacity of <c>l</c> in front of statements, or <c>-</c> where it is made without one.</summary>
  private static string Capacity(string statements, string before = "") {
    var made = Body($"{before}\nl := []uint8{{}}\n{statements}\nreturn l").Split('\n').Single(line => line.StartsWith("l := ", StringComparison.Ordinal));
    return made == "l := []uint8{}" ? "-" : made["l := make([]uint8, 0, ".Length..^1];
  }

  private static string Loop(string end, string body = "l = append(l, 1)", string start = "int32(0)", string post = "i++", string op = "<") => $"for i := {start}; i {op} {end}; {post} {{\n{body}\n}}";

  [TestCase("l = append(l, 1)\nl = append(l, 2, 3)", "3")]
  [TestCase("l = binary.BigEndian.AppendUint32(l, x)\nl = binary.BigEndian.AppendUint32(l, y)", "8")]
  [TestCase("l = binary.LittleEndian.AppendUint16(l, x)\nl = binary.LittleEndian.AppendUint64(l, y)", "10")]
  [TestCase("l = append(l, 1)\nl[0] = 5\nx = int32(len(l))\nl = append(l, l[0])", "2")]
  [TestCase("l = append(l, 1)\nif n > 0 {\nreturn l\n}\nl = append(l, 2)", "2")]
  [TestCase("l = append(l, 1)\nif n > 0 {\nreturn &l\n}\nl = append(l, 2)", "2")]
  public void AppendsOfABlock_AreCounted(string statements, string capacity) => Assert.That(Capacity(statements), Is.EqualTo(capacity));

  [TestCase("16", "int32(0)", "i++", "<", "16")]
  [TestCase("16", "0", "i += 4", "<", "4")]
  [TestCase("int32(17)", "0", "i += 4", "<", "5")]
  [TestCase("16", "2", "i++", "<", "14")]
  [TestCase("16", "1", "i++", "<=", "16")]
  [TestCase("rounds", "0", "i++", "<", "8")]
  [TestCase("65536", "0", "i++", "<", "65536")]
  [TestCase("65537", "0", "i++", "<", "-")]
  [TestCase("many", "0", "i++", "<", "-")]
  [TestCase("1", "0", "i++", "<", "-")]
  [TestCase("2", "0", "i++", "<", "2")]
  [TestCase("2", "5", "i++", "<", "-")]
  public void ALoopOfConstants_IsCounted(string end, string start, string post, string op, string capacity)
    => Assert.That(Capacity(Loop(end, start: start, post: post, op: op)), Is.EqualTo(capacity));

  [TestCase("int32(len(a))", "len(a)")]
  [TestCase("len(a)", "len(a)")]
  [TestCase("int32(len(*p))", "len(*p)")]
  [TestCase("int32(len(s.key))", "len(s.key)")]
  [TestCase("int32(len(a)) / 2", "len(a)/2")]
  [TestCase("min(int32(len(a)), int32(len(b)))", "min(len(a), len(b))")]
  [TestCase("min(int32(len(a)), 64)", "min(len(a), 64)")]
  [TestCase("n", "-")]
  [TestCase("min(int32(len(a)), n)", "-")]
  [TestCase("int32(len(a)) - 1", "-")]
  [TestCase("int32(len(a)) * 2", "-")]
  [TestCase("int32(len(a)) / n", "-")]
  [TestCase("int32(len(g()))", "-")]
  [TestCase("plyUTF16Len(x)", "-")]
  [TestCase("min(plyUTF16Len(x), 5)", "-")]
  [TestCase("plyUTF16Len(x) / 2", "-")]
  [TestCase("g()", "-")]
  public void TheEndOfALoop_IsTheLengthOfWhatExists(string end, string capacity) => Assert.That(Capacity(Loop(end)), Is.EqualTo(capacity));

  [TestCase("m := int32(len(a))", "m")]
  [TestCase("m := plyUTF16Len(x)", "m")]
  [TestCase("m := min(int32(len(a)), rounds)", "m")]
  [TestCase("m := int32(12)", "m")]
  [TestCase("m := rounds", "m")]
  [TestCase("m := many", "-")]
  [TestCase("m := below", "-")]
  [TestCase("m := int32(-1)", "-")]
  [TestCase("m := n", "-")]
  [TestCase("m := int32(len(a))\nm = n", "-")]
  [TestCase("m := int32(len(a))\nm++", "-")]
  [TestCase("m := int32(len(a))\ng(&m)", "-")]
  [TestCase("m := int32(len(a))\nif n > 0 {\nm := n\ng(m)\n}", "-")]
  [TestCase("m := int32(len(a))\nfor m = range a {\ng()\n}", "-")]
  [TestCase("var m int32", "-")]
  public void AVariableThatHoldsALength_IsOne(string declared, string capacity) => Assert.That(Capacity(Loop("m"), declared), Is.EqualTo(capacity));

  [TestCase("k = append(k, &l)", "2")]
  [TestCase("s.items = &l", "2")]
  [TestCase("k[0] = &l", "2")]
  [TestCase("s = &S{items: &l}", "2")]
  [TestCase("k = &l", "-")]
  [TestCase("k := &l", "-")]
  [TestCase("k[0], j = &l, 1", "-")]
  [TestCase("k = fill(&l)", "-")]
  [TestCase("return fill(&l)", "-")]
  [TestCase("k = append(k, &l)\nl = append(l, 3)", "-")]
  [TestCase("k = append(k, &l)\nx = l[0]", "2")]
  public void AListThatIsKept_GrowsHereNoMore(string statement, string capacity) => Assert.Multiple(() => {
    Assert.That(Capacity("l = append(l, 1)\nl = append(l, 2)\n" + statement), Is.EqualTo(capacity));
    Assert.That(Capacity(Loop("4", "l = append(l, 1)\n" + statement)), Is.EqualTo("-"), "the next pass appends");
  });

  [Test]
  public void TheSliceIsMade_WhereItIsFirstNamed() => Assert.Multiple(() => {
    Assert.That(Body($"l := []uint8{{}}\nm := int32(len(a))\ng()\n{Loop("m")}\nreturn l"), Does.StartWith("m := int32(len(a))\ng()\nl := make([]uint8, 0, m)\nfor i"));
    Assert.That(Body($"l := []uint8{{}}\nl = append(l, 1)\nm := int32(len(a))\n{Loop("m")}\nreturn l"), Does.StartWith("l := []uint8{}\n"), "the length has no name yet");
    Assert.That(Body($"l := []uint8{{}}\nfor _, x := range *p {{\n{Loop("len(x)")}\n}}\nreturn l"), Does.StartWith("l := []uint8{}\n"), "a length of each pass");
    Assert.That(Body("l := []uint8{}\nreturn nil"), Is.EqualTo("l := []uint8{}\nreturn nil"));
    Assert.That(Body("l := []uint8{1}\nl = append(l, 1)\nl = append(l, 1)\nreturn l"), Does.StartWith("l := []uint8{1}\n"));
    Assert.That(Body("if n > 0 {\nl := []uint8{}\nl = append(l, 1)\nl = append(l, 1)\nreturn l\n}\nreturn nil"), Does.Contain("l := make([]uint8, 0, 2)"));
  });

  [TestCase("l = append(l, 1)\nfor i := int32(0); i < int32(len(*p)); i++ {\nl = append(l, 1)\n}", "-")]
  [TestCase("l = append(l, 1)\nfor i := int32(0); i < int32(len(a)); i++ {\nl = append(l, 1)\n}", "1+len(a)")]
  [TestCase("for i := int32(0); i < int32(len(*p)); i++ {\nl = append(l, 1, 2)\n}\nl = append(l, 1)", "1+2*len(*p)")]
  [TestCase("for i := int32(0); i < int32(len(a)); i++ {\nl = append(l, 1)\n}\nfor i := int32(0); i < int32(len(a)); i++ {\nl = append(l, 1)\n}", "2*len(a)")]
  [TestCase("for i := int32(0); i < int32(len(a)); i++ {\nl = append(l, 1)\n}\nfor i := int32(0); i < int32(len(b)); i++ {\nl = append(l, 1)\n}", "len(a)+len(b)")]
  public void ALengthThroughAPointer_IsAskedOnlyWhereTheLoopAsksFirst(string statements, string capacity) => Assert.That(Capacity(statements), Is.EqualTo(capacity));

  [TestCase("i += 4", "l = append(l, 1)", "(len(a)+3)/4")]
  [TestCase("i += 4", "l = append(l, 1, 2, 3, 4)", "len(a)")]
  [TestCase("i += 4", "l = append(l, 1, 2)", "2*((len(a)+3)/4)")]
  [TestCase("i -= 4", "l = append(l, 1)", "-")]
  [TestCase("i += n", "l = append(l, 1)", "-")]
  [TestCase("j++", "l = append(l, 1)", "-")]
  [TestCase("j += 1", "l = append(l, 1)", "-")]
  [TestCase("i--", "l = append(l, 1)", "-")]
  public void AStep_DividesTheLength(string post, string body, string capacity) => Assert.That(Capacity(Loop("int32(len(a))", body, post: post)), Is.EqualTo(capacity));

  [TestCase("int32(3)", ">=", "0", "i--", "4")]
  [TestCase("int32(3)", ">", "0", "i--", "3")]
  [TestCase("3", ">", "-1", "i--", "4")]
  [TestCase("16", ">=", "1", "i--", "16")]
  [TestCase("15", ">=", "0", "i -= 4", "4")]
  [TestCase("16", ">=", "0", "i -= 4", "5")]
  [TestCase("16", ">", "0", "i -= 4", "4")]
  [TestCase("rounds", ">", "0", "i--", "8")]
  [TestCase("65535", ">=", "0", "i--", "65536")]
  [TestCase("65536", ">=", "0", "i--", "-")]
  [TestCase("1", ">=", "0", "i--", "2")]
  [TestCase("0", ">=", "0", "i--", "-")]
  [TestCase("0", ">", "5", "i--", "-")]
  [TestCase("3", ">=", "n", "i--", "-")]
  [TestCase("n", ">=", "0", "i--", "-")]
  [TestCase("3", ">=", "0", "i++", "-")]
  [TestCase("3", ">=", "0", "i += 4", "-")]
  [TestCase("3", ">=", "0", "i -= 0", "-")]
  [TestCase("3", ">=", "0", "i -= n", "-")]
  [TestCase("3", ">=", "0", "j--", "-")]
  [TestCase("3", "!=", "0", "i--", "-")]
  [TestCase("int32(len(a)) - 1", ">=", "0", "i--", "len(a)")]
  [TestCase("int32(len(a) - 1)", ">", "-1", "i--", "len(a)")]
  [TestCase("int32(len(*p)) - 1", ">=", "0", "i--", "len(*p)")]
  [TestCase("int32(len(a)) - 1", ">=", "0", "i -= 4", "(len(a)+3)/4")]
  [TestCase("int32(len(a)) - 1", ">", "0", "i--", "-")]
  [TestCase("int32(len(a)) - 1", ">=", "1", "i--", "-")]
  [TestCase("int32(len(a)) - 2", ">=", "0", "i--", "-")]
  [TestCase("int32(len(a)) + 1", ">=", "0", "i--", "-")]
  [TestCase("int32(len(a))", ">=", "0", "i--", "-")]
  [TestCase("n - 1", ">=", "0", "i--", "-")]
  [TestCase("plyUTF16Len(x) - 1", ">=", "0", "i--", "-")]
  public void ALoopThatCountsDown_IsCounted(string start, string op, string end, string post, string capacity)
    => Assert.That(Capacity(Loop(end, start: start, op: op, post: post)), Is.EqualTo(capacity));

  [TestCase("for i := int32(0); i < 8; i++ {\nfor j := int32(3); j >= 0; j-- {\nl = append(l, 1)\n}\n}", "32")]
  [TestCase("for i := int32(3); i >= 0; i-- {\ni--\nl = append(l, 1)\n}", "-")]
  [TestCase("for i := int32(3); i >= 0; i-- {\nl = append(l, 1)\nif n > 0 {\nbreak\n}\n}", "-")]
  [TestCase("l = append(l, 1)\nfor i := int32(len(*p)) - 1; i >= 0; i-- {\nl = append(l, 1)\n}", "-")]
  public void ALoopThatCountsDown_IsALoopLikeTheOthers(string statements, string capacity) => Assert.That(Capacity(statements), Is.EqualTo(capacity));

  [TestCase("for i := int32(1); i < int32(len(a)); i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := int32(0); i <= int32(len(a)); i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := -1; i < 5; i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := n; i < 5; i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := 0; j < 5; i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := 0; g() < 5; i++ {\nl = append(l, 1)\n}")]
  [TestCase("for i := 0; i < 5; i++ {\ni++\nl = append(l, 1)\n}")]
  [TestCase("for i := 0; i < 5; i++ {\nl = append(l, 1)\nif n > 0 {\nbreak\n}\n}")]
  [TestCase("for i := 0; i < 5; i++ {\nif n > 0 {\ncontinue\n}\nl = append(l, 1)\n}")]
  [TestCase("for i := 0; i < 5; i++ {\nl = append(l, 1)\nif n > 0 {\nreturn l\n}\n}")]
  [TestCase("for i := 0; i < 5; i++ {\nif n > 0 {\nl = append(l, 1)\n}\n}")]
  [TestCase("for n > 0 {\nl = append(l, 1)\n}")]
  [TestCase("if n > 0 {\nl = append(l, 1)\n}\nl = append(l, 1)\nl = append(l, 1)")]
  [TestCase("l = append(l, 1)\nl = append(l, a...)")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nl = l[:1]")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nl = append(b, 1)")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nl = grown(l, 1)")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nl = s.grown(l, 1)")]
  [TestCase("l = append(l, 1)\nl = append(l, fill(&l))")]
  [TestCase("l = append(l, 1)\nl = append(l, call(func() int32 {\nreturn len(l)\n}))")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nfill(&l)")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\nk := &l\ng(k)")]
  [TestCase("l = append(l, 1)\nl = append(l, 1)\ncall(func() {\ng(l)\n})")]
  [TestCase("for i := 0; i < 5; i++ {\nl = append(l, 1)\nfill(&l)\n}")]
  [TestCase("for i := 0; i < len(a); i++ {\nfor j := 0; j < len(b); j++ {\nl = append(l, 1)\n}\n}")]
  [TestCase("for i := 0; i < 1000; i++ {\nfor j := 0; j < 1000; j++ {\nl = append(l, 1)\n}\n}")]
  [TestCase("for i := 0; i < 257; i++ {\nfor j := 0; j < len(a); j++ {\nl = append(l, 1)\n}\n}")]
  public void AnythingElse_Stays(string statements) => Assert.That(Capacity(statements), Is.EqualTo("-"));

  [TestCase("for i := 0; i < 4; i++ {\nfor j := 0; j < 8; j++ {\nl = append(l, 1)\n}\n}", "32")]
  [TestCase("for i := 0; i < 4; i++ {\nfor j := 0; j < len(a); j++ {\nl = append(l, 1)\n}\n}", "4*len(a)")]
  [TestCase("for i := 0; i < len(a); i++ {\nfor j := 0; j < 8; j++ {\nl = append(l, 1)\n}\n}", "8*len(a)")]
  [TestCase("for i := 0; i < 256; i++ {\nfor j := 0; j < len(a); j++ {\nl = append(l, 1)\n}\n}", "256*len(a)")]
  public void NestedLoops_AreMultiplied(string statements, string capacity) => Assert.That(Capacity(statements), Is.EqualTo(capacity));

  [TestCase("for range 16 {\nl = append(l, 1)\n}", "16")]
  [TestCase("for i := range m {\nl = append(l, i)\n}", "m")]
  [TestCase("for i := range n {\nl = append(l, i)\n}", "-")]
  [TestCase("for i := range a {\nl = append(l, i)\n}", "len(a)")]
  [TestCase("for _, x := range a {\nl = append(l, x)\n}", "len(a)")]
  [TestCase("for _, x := range b {\nl = append(l, x)\n}", "len(b)")]
  [TestCase("for _, x := range c {\nl = append(l, x)\n}", "len(c)")]
  [TestCase("for _, x := range *p {\nl = append(l, x)\n}", "len(*p)")]
  [TestCase("for _, x := range u {\nl = append(l, x)\n}", "len(u)")]
  [TestCase("for _, x := range v {\nl = append(l, x)\n}", "-")]
  [TestCase("for i := range *p {\nl = append(l, i)\n}", "-")]
  [TestCase("for _, x := range f {\nl = append(l, x)\n}", "-")]
  [TestCase("for _, x := range g() {\nl = append(l, x)\n}", "-")]
  [TestCase("for _, x := range m {\nl = append(l, x)\n}", "-")]
  public void ARange_IsAsLongAsWhatItWalks(string statements, string capacity)
    => Assert.That(Capacity(statements, "m := int32(len(a))\nb := make([]int32, n)\nc := []int32{1, 2}\nu := utf16.Encode(g())\nv := utf16.Decode(g())"), Is.EqualTo(capacity));

  [Test]
  public void TheHelpersAndOtherDeclarations_Stay() {
    var declarations = GoSyntaxReader.ReadDeclarations("func plyF() []int32 {\n\tl := []int32{}\n\tl = append(l, 1)\n\tl = append(l, 2)\n\treturn l\n}\n\nconst a = 5\n");
    var tree = GoListCapacities.Run(new([], "p", [], [declarations[0] with { IsHelper = true }, declarations[1]]));
    Assert.Multiple(() => {
      Assert.That(tree.Declarations, Is.EqualTo(new[] { declarations[0] with { IsHelper = true }, declarations[1] }));
      Assert.That(() => GoListCapacities.Run(null!), Throws.TypeOf<ArgumentNullException>());
    });
  }

}
