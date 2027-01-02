using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The bytes of words that functions of the module join, as appends of <c>encoding/binary</c> to one slice (#4347), on the
/// text of packages. <c>be-go-append-loops.feature</c> builds and runs such packages against the values of node.
/// </summary>
[TestFixture]
public sealed class JoinedWordTests {

  /// <summary>The function a spread of two lists calls, as the emitter writes it.</summary>
  private const string Join = "func join(a, b []uint8) []uint8 {\n\tr := make([]uint8, int32(len(a))+int32(len(b)))\n\tplyCopyUint8(a, r)\n\tplyCopyUint8(b, plySliceFromUint8(r, len(a)))\n\treturn r\n}\n\n";

  private const string Little = "func le(w uint32) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24)}\n}\n\n";
  private const string Big = "func be(w uint32) []uint8 {\n\treturn []uint8{uint8(w >> 24), uint8(w >> 16), uint8(w >> 8), uint8(w)}\n}\n\n";
  private const string Half = "func half(w uint32) []uint8 {\n\tw &= 65535\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n\n";
  private const string Long = "func long(w uint64) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24), uint8(w >> 32), uint8(w >> 40), uint8(w >> 48), uint8(w >> 56)}\n}\n\n";
  private const string Array = "func arr(w uint32) [4]uint8 {\n\treturn [4]uint8{uint8(w >> 24), uint8(w >> 16), uint8(w >> 8), uint8(w)}\n}\n\n";
  private const string OfArray = "func through(w uint32) []uint8 {\n\tout := arr(w)\n\treturn out[:]\n}\n\n";
  private const string All = Join + Little + Big + Half + Long + Array + OfArray;

  private const string Parameters = "a, b uint32, n int32, q uint64, l, m []uint8, p *[]uint8, x []uint32, s *S";

  private readonly List<string> _applied = [];

  private GoFile Run(string source, string profile = "go1.27", bool words = true) {
    var read = GoSyntaxReader.ReadFile("package p\n\n" + source);
    return GoJoinedWords.Run(read with { Declarations = [.. read.Declarations.Select(own => own with { IsHelper = own is GoFuncDecl { Name: var name } && name.StartsWith("ply", StringComparison.Ordinal) })] }, GoProfile.Parse(profile), words, this._applied.Add);
  }

  private static string Lines(GoFuncDecl function) => string.Join("\n", GoPrinter.Print(function).Trim('\n').Split('\n')[1..^1].Select(line => line[1..]));

  private static string Text(GoFile tree, string name = "f") => Lines(tree.Declarations.OfType<GoFuncDecl>().Single(own => own.Name == name));

  private static string Around(string body, string parameters = Parameters) => $"func f({parameters}) []uint8 {{\n{string.Concat(body.Split('\n').Select(line => "\t" + line + "\n"))}}}\n";

  private string Body(string body, string functions = All, string profile = "go1.27") => Text(this.Run(functions + Around(body), profile));

  private void Stays(string body, string functions = All) => Assert.That(this.Body(body, functions), Is.EqualTo(body));

  private static string Word(string order, string value, string name = "out", int bits = 32) => $"{name} = binary.{order}Endian.AppendUint{bits}({name}, {value})";

  [Test]
  public void TwoWordsReturned_AreAppendedToOneSlice() {
    this._applied.Clear();
    Assert.That(this.Body("return join(le(a), le(b))"), Is.EqualTo($"out := make([]uint8, 0, 8)\n{Word("Little", "a")}\n{Word("Little", "b")}\nreturn out"));
    Assert.That(this._applied, Is.EqualTo(new[] { "2 words into 'f'" }));
  }

  [TestCase("join(join(join(be(a), be(b)), be(a^b)), be(x[0]))", "a|b|a^b|x[0]", TestName = "Words: joined from the left")]
  [TestCase("join(be(a), join(be(b), join(be(a^b), be(x[0]))))", "a|b|a^b|x[0]", TestName = "Words: joined from the right")]
  [TestCase("join(join(be(a), be(b)), join(be(a), be(b)))", "a|b|a|b", TestName = "Words: joined in pairs")]
  [TestCase("join(be(next(s)), be(next(s)))", "next(s)|next(s)", TestName = "Words: computed by functions that write, in their order")]
  public void EveryNesting_KeepsTheOrder(string joined, string values) {
    var words = values.Split('|');
    Assert.That(this.Body("return " + joined), Is.EqualTo($"out := make([]uint8, 0, {4 * words.Length})\n{string.Join("\n", words.Select(word => Word("Big", word)))}\nreturn out"));
  }

  [TestCase("half(a)", "uint16(a)", 16, TestName = "Width: 16 bits of a word of 32")]
  [TestCase("half(uint32(n))", "uint16(uint32(n))", 16, TestName = "Width: 16 bits of a conversion")]
  [TestCase("long(q)", "q", 64, TestName = "Width: 64 bits")]
  public void EveryWidth_IsAppended(string part, string value, int bits)
    => Assert.That(this.Body($"return join({part}, le(a))"), Is.EqualTo($"out := make([]uint8, 0, {bits / 8 + 4})\n{Word("Little", value, bits: bits)}\n{Word("Little", "a")}\nreturn out"));

  [TestCase("half(70000)", TestName = "Constant: does not fit")]
  [TestCase("half(limit)", TestName = "Constant: by its name")]
  [TestCase("half(65536>>n)", TestName = "Constant: shifted")]
  public void AConstantOfAnotherType_StaysACall(string part) => this.Stays($"return join({part}, le(a))", All + "const limit uint32 = 70000\n\n");

  [Test]
  public void ANewVariable_IsTheSlice() {
    Assert.That(this.Body("t := join(le(a), le(b))\nt[0] = 1\nreturn t"), Is.EqualTo($"t := make([]uint8, 0, 8)\n{Word("Little", "a", "t")}\n{Word("Little", "b", "t")}\nt[0] = 1\nreturn t"));
    // The word is of a variable of the same name further out.
    this.Stays("if n > 0 {\n\ta := join(le(a), le(b))\n\treturn a\n}\nreturn l");
  }

  [TestCase("*p = join(le(a), le(b))\nreturn l", TestName = "Kept: a place that existed")]
  [TestCase("l = join(le(a), le(b))\nreturn l", TestName = "Kept: a variable that existed")]
  [TestCase("return g(join(le(a), le(b)))", TestName = "Kept: an argument")]
  [TestCase("return join(l, m)", TestName = "Kept: no word")]
  [TestCase("return join(other(a), le(b))", TestName = "Kept: a function that is not known")]
  [TestCase("return join(le(a), nil)", TestName = "Kept: nothing")]
  [TestCase("return join(le(a), l[1:])", TestName = "Kept: a part of a slice")]
  [TestCase("return join([]uint8{3: 1}, le(b))", TestName = "Kept: a literal with positions")]
  [TestCase("return other(le(a), le(b))", TestName = "Kept: another function of two lists")]
  [TestCase("return l", TestName = "Kept: no call")]
  public void AnythingElse_IsLeftAlone(string body) => this.Stays(body);

  [TestCase("join(l, le(a))", "len(l)+4", "out = append(out, l...)\n{0}", TestName = "Part: a list in front")]
  [TestCase("join(join(l, le(a)), *p)", "len(l)+len(*p)+4", "out = append(out, l...)\n{0}\nout = append(out, *p...)", TestName = "Part: a list on each side")]
  [TestCase("join(s.salt, le(a))", "len(s.salt)+4", "out = append(out, s.salt...)\n{0}", TestName = "Part: a field")]
  [TestCase("join([]uint8{1, uint8(n)}, le(a))", "6", "out = append(out, 1, uint8(n))\n{0}", TestName = "Part: a literal")]
  [TestCase("join([]uint8{}, le(a))", "4", "{0}", TestName = "Part: an empty literal")]
  [TestCase("join(l[:], le(a))", "len(l)+4", "out = append(out, l[:]...)\n{0}", TestName = "Part: a whole array")]
  public void AListBesideAWord_IsAppendedInItsTurn(string joined, string length, string appends)
    => Assert.That(this.Body("return " + joined), Is.EqualTo($"out := make([]uint8, 0, {length})\n{string.Format(null, appends, Word("Little", "a"))}\nreturn out"));

  [Test]
  public void AListAWordMayWriteTo_IsJoinedByTheFunction() {
    this.Stays("return join(l, le(next(s)))");
    Assert.That(this.Body("return join(l, le(sum(x)))", All + "func sum(x []uint32) uint32 {\n\tt := uint32(0)\n\tfor _, w := range x {\n\t\tt += w\n\t}\n\treturn t\n}\n\n"), Does.Contain(Word("Little", "sum(x)")));
  }

  [Test]
  public void TheArrayOfAWord_IsTheWord() {
    Assert.That(this.Body("t := arr(a)\nu := arr(b ^ 1)\nreturn join(t[:], u[:])"), Is.EqualTo($"out := make([]uint8, 0, 8)\n{Word("Big", "a")}\n{Word("Big", "b^1")}\nreturn out"));
    Assert.That(this.Body("t := arr(a)\nu := arr(b)\nreturn join(u[:], t[:])"), Is.EqualTo($"out := make([]uint8, 0, 8)\n{Word("Big", "b")}\n{Word("Big", "a")}\nreturn out"));
    Assert.That(this.Body("return join(through(a), le(b))"), Is.EqualTo($"out := make([]uint8, 0, 8)\n{Word("Big", "a")}\n{Word("Little", "b")}\nreturn out"));
  }

  [TestCase("t := arr(a)\nu := arr(b)\nt[0] = 1\nreturn join(t[:], u[:])", TestName = "Array: written in between")]
  [TestCase("t := arr(a)\na = 1\nreturn join(t[:], l)", TestName = "Array: declared further up")]
  [TestCase("t := arr(next(s))\nreturn join(t[:], l)", TestName = "Array: of a value that writes")]
  [TestCase("t := other(a)\nreturn join(t[:], l)", TestName = "Array: of a function that is not known")]
  public void AnArrayThatIsMore_StaysOne(string body) => Assert.That(this.Body(body), Does.StartWith(body.Split('\n')[0] + "\n"));

  [Test]
  public void AnArrayReadTwice_StaysOne()
    => Assert.That(this.Body("t := arr(a)\nreturn join(join(t[:], t[:]), le(b))"), Is.EqualTo($"t := arr(a)\nout := make([]uint8, 0, len(t)+len(t)+4)\nout = append(out, t[:]...)\nout = append(out, t[:]...)\n{Word("Little", "b")}\nreturn out"));

  [Test]
  public void WordsThatMayPanic_KeepTheirOrder() {
    Assert.That(this.Body("t := arr(x[0])\nu := arr(x[1])\nreturn join(t[:], u[:])"), Does.Not.Contain("arr("));
    this.Stays("t := arr(x[0])\nu := arr(x[1])\nreturn join(u[:], t[:])");
  }

  [Test]
  public void AnArrayBesideAValueThatWrites_StaysOne() => this.Stays("t := arr(a)\nreturn join(t[:], le(next(s)))");

  [Test]
  public void TheNewSlice_HasANameOfItsOwn() {
    Assert.That(this.Body("out := a\nout2 := b\nreturn join(le(out), le(out2))"), Does.Contain("out3 := make(").And.EndWith("return out3"));
    Assert.That(Text(this.Run(All + Around("return join(le(a), le(a))", "a uint32, out bool"))), Does.StartWith("out2 := make("));
  }

  [TestCase("go1.18", false)]
  [TestCase("go1.20", false)]
  [TestCase("go1.21", true)]
  [TestCase("go1.27", true)]
  public void AnOldProfile_HasNoAppendOfAWord(string profile, bool hasAppend)
    => Assert.That(this.Body("return join(le(a), le(b))", profile: profile), hasAppend ? Does.Contain("AppendUint32") : Is.EqualTo("return join(le(a), le(b))"));

  [Test]
  public void ThePassSwitchedOff_LeavesTheWords()
    => Assert.That(Text(this.Run(All + Around("return join(le(a), le(b))"), words: false)), Is.EqualTo("return join(le(a), le(b))"));

  /// <summary>The function that joins, with the copies of Go.</summary>
  private const string Copies = "r := make([]uint8, len(a)+len(b))\ncopy(r, a)\ncopy(r[len(a):], b)\nreturn r";

  [Test]
  public void TheFunctionThatJoins_CopiesByItself() {
    Assert.That(Text(this.Run(Join + Around("return join(l, m)")), "join"), Is.EqualTo(Copies));
    Assert.That(Text(this.Run(Join + Around("return join(l, m)"), "go1.18", false), "join"), Is.EqualTo(Copies));
    Assert.That(Text(this.Run(Join.Replace("uint8", "uint32", StringComparison.Ordinal).Replace("Uint8", "Uint32", StringComparison.Ordinal) + Around("return l")), "join"), Is.EqualTo(Copies.Replace("uint8", "uint32", StringComparison.Ordinal)));
  }

  [TestCase("int32(len(a))", "int32(len(plyNotNilUint8s(a)))", "len(plyNotNilUint8s(a))+len(b)", TestName = "Missing: the first list")]
  [TestCase("int32(len(b))", "int32(len(plyNotNilUint8s(b)))", "len(a)+len(plyNotNilUint8s(b))", TestName = "Missing: the second list")]
  public void AListThatMayBeMissing_IsStillAsked(string plain, string asked, string length) {
    var functions = All.Replace(Join, Join.Replace(plain, asked, StringComparison.Ordinal), StringComparison.Ordinal);
    var tree = this.Run(functions + Around("return join(le(a), le(b))"));
    Assert.That(Text(tree, "join"), Is.EqualTo(Copies.Replace("len(a)+len(b)", length, StringComparison.Ordinal)));
    Assert.That(Text(tree), Is.EqualTo("return join(le(a), le(b))"));
  }

  /// <summary>Functions that look like one that joins and do something else.</summary>
  [TestCase("plyCopyUint8(a, r)", "plyCopyUint8(b, r)", TestName = "Other join: the second list twice")]
  [TestCase("plyCopyUint8(a, r)", "plyCopyUint8(a, b)", TestName = "Other join: into the second list")]
  [TestCase("plyCopyUint8(a, r)", "store(a, r)", TestName = "Other join: another function")]
  [TestCase("plyCopyUint8(a, r)", "plyCopyUint8(a, r[1:])", TestName = "Other join: behind the start")]
  [TestCase("plySliceFromUint8(r, len(a))", "plySliceFromUint8(r, len(b))", TestName = "Other join: at the length of the second list")]
  [TestCase("plySliceFromUint8(r, len(a))", "plySliceFromUint8(a, len(a))", TestName = "Other join: into the first list")]
  [TestCase("plySliceFromUint8(r, len(a))", "r", TestName = "Other join: over the first list")]
  [TestCase("plyCopyUint8(b, ply", "plyCopyUint8(a, ply", TestName = "Other join: the first list twice")]
  [TestCase("int32(len(b))", "int32(len(a))", TestName = "Other join: another length")]
  [TestCase("int32(len(b))", "int32(len(other(b)))", TestName = "Other join: the length of a result")]
  [TestCase("int32(len(b))", "1", TestName = "Other join: one more element")]
  [TestCase("+int32", "-int32", TestName = "Other join: a difference")]
  [TestCase("make([]uint8, int32(len(a))+int32(len(b)))", "make([]uint8, 9, int32(len(a))+int32(len(b)))", TestName = "Other join: a capacity")]
  [TestCase("make([]uint8", "make([]uint16", TestName = "Other join: other elements")]
  [TestCase("make(", "grown(", TestName = "Other join: a slice of a function")]
  [TestCase("return r", "return a", TestName = "Other join: gives the first list")]
  [TestCase("a, b []uint8", "a, b, c []uint8", TestName = "Other join: three parameters")]
  [TestCase("a, b []uint8", "a []uint8, b *[]uint8", TestName = "Other join: a pointer")]
  [TestCase("a, b []uint8", "a [4]uint8, b []uint8", TestName = "Other join: an array")]
  [TestCase("(a, b []uint8) []uint8", "(a, b []uint8) *[]uint8", TestName = "Other join: a pointer as the result")]
  [TestCase("\treturn r", "\tstore(a, r)\n\treturn r", TestName = "Other join: one more statement")]
  public void AFunctionThatJoinsOtherwise_IsCalled(string part, string other) {
    var tree = this.Run(Join.Replace(part, other, StringComparison.Ordinal) + Little + Around("return join(le(a), le(b))"));
    Assert.That(Text(tree), Is.EqualTo("return join(le(a), le(b))"));
    Assert.That(Text(tree, "join"), Does.Contain("ply"));
  }

  /// <summary>Functions that look like one that gives the bytes of a word.</summary>
  [TestCase("func le(w uint32) []uint8 {\n\treturn []uint8{uint8(w >> 8), uint8(w)  , uint8(w >> 16), uint8(w >> 24)}\n}\n", TestName = "Other word: bytes in no order")]
  [TestCase("func le(w uint32) []uint8 {\n\tw |= 65535\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n", TestName = "Other word: bits that are set")]
  [TestCase("func le(w uint32) []uint8 {\n\tw &= 255\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n", TestName = "Other word: too few bits")]
  [TestCase("func le(w uint32) []uint8 {\n\tout := le2(w)\n\treturn out[:]\n}\n\nfunc le2(w uint32) [4]uint8 {\n\treturn [4]uint8{1, 2, 3, 4}\n}\n", TestName = "Other word: an array of something else")]
  [TestCase(Array + "func le(w uint32) []uint8 {\n\tout := arr(w)\n\treturn out[1:]\n}\n", TestName = "Other word: a part of the array")]
  [TestCase(Array + "func le(w uint32) []uint8 {\n\tout := arr(7)\n\treturn out[:]\n}\n", TestName = "Other word: the array of another word")]
  [TestCase(Array + "var w2 [4]uint8\n\nfunc le(w uint32) []uint8 {\n\tout := arr(w)\n\treturn w2[:]\n}\n", TestName = "Other word: another array")]
  [TestCase("func le(w uint32) []uint8 {\n\tout := []uint8{1}\n\treturn out[:]\n}\n", TestName = "Other word: a slice")]
  [TestCase("func le(w uint32) *[]uint8 {\n\treturn &[]uint8{uint8(w), uint8(w >> 8)}\n}\n", TestName = "Other word: a pointer")]
  public void AFunctionOfOtherBytes_IsCalled(string function) => this.Stays("return join(le(a), le(b))", Join + function + "\n");

  [Test]
  public void AFunctionNobodyCallsAnyMore_IsGone() {
    string Names(string source) => string.Join(" ", this.Run(source).Declarations.OfType<GoFuncDecl>().Select(own => own.Name));
    var words = Around("return join(through(a), le(b))");
    Assert.That(Names(Join + Little + Array + OfArray + words), Is.EqualTo("f"));
    Assert.That(Names(Join + Little + Big + words), Is.EqualTo("join le be f"), "through is not known");
    Assert.That(Names(Join + Little + Around("return join(le(a), le(b))") + "\nvar use = le\n"), Is.EqualTo("le f"));
    Assert.That(Names((Join + Little + Around("return join(le(a), le(b))")).Replace("le(", "Le(", StringComparison.Ordinal)), Is.EqualTo("Le f"));
    // One nobody called before is not this pass's.
    Assert.That(Names(Join + Little + Big + Around("return join(le(a), le(b))")), Is.EqualTo("be f"));
  }

  [Test]
  public void ACommentStaysInFront()
    => Assert.That(this.Body("// The block.\nreturn join(le(a), le(b))"), Does.StartWith("// The block.\nout := make("));

  [Test]
  public void APackageWithoutSuchAFunction_IsTheSame() {
    var tree = GoSyntaxReader.ReadFile("package p\n\n" + Little + Around("return le(a)"));
    Assert.That(GoJoinedWords.Run(tree, GoProfile.Parse("go1.27"), true, this._applied.Add), Is.SameAs(tree));
  }

  [Test]
  public void NoArgument_Throws() => Assert.Multiple(() => {
    var tree = GoSyntaxReader.ReadFile("package p\n");
    var profile = GoProfile.Parse("go1.27");
    Assert.That(() => GoJoinedWords.Run(null!, profile, true, this._applied.Add), Throws.ArgumentNullException);
    Assert.That(() => GoJoinedWords.Run(tree, null!, true, this._applied.Add), Throws.ArgumentNullException);
    Assert.That(() => GoJoinedWords.Run(tree, profile, true, null!), Throws.ArgumentNullException);
  });

}
