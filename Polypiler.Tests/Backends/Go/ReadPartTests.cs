using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Copies of a part of a slice that are only read (#4364). The packages are built and run in <c>tests/features/lang/go/be-go-append-loops.feature</c>.</summary>
[TestFixture]
public sealed class ReadPartTests {

  /// <summary>A function that copies the elements between two bounds.</summary>
  private static readonly string _copying = """
    func slice0(l []uint8, s, e int32) []uint8 {
      n := int32(len(l))
      r := []uint8{}
      i := min(s, n)
      j := min(e, n)
      if i < j {
        r = append(r, l[i:j:len(l)]...)
      }
      return r
    }

    """.ReplaceLineEndings("\n");

  /// <summary>What the functions under test call.</summary>
  private static readonly string _library = _copying + """
    var table []uint8 = []uint8{1, 2}

    func sum(a []uint8) int32 {
      s := int32(0)
      for _, x := range a {
        s += int32(x)
      }
      return s
    }

    func fill(a []uint8, v uint8) []uint8 {
      for i := range a {
        a[i] = v
      }
      return a
    }

    func copied(a []uint8) []uint8 {
      return slice0(a, 0, 1)
    }

    func set() {
      table[0] = 9
    }

    func fresh(n int32) []uint8 {
      r := make([]uint8, n)
      r[0] = 7
      table = r
      return r
    }

    func made(n int32) []uint8 {
      return make([]uint8, n)
    }

    func isMissing(a []uint8) bool {
      return a == nil
    }

    func (s *S) sum(a []uint8) int32 {
      return sum(a)
    }

    func (s *S) step() int32 {
      s.count++
      return s.count
    }

    func (s *S) put(i int32) {
      s.data[i] = 1
    }

    func (s *S) Total(a []uint8) int32 {
      return sum(a)
    }

    func (s *S) hold(a []uint8) {
      s.data = a
    }

    func (s *S) run(a []uint8) int32 {
      return sum(a)
    }

    func (t *T) mix(a []uint8) int32 {
      return sum(a)
    }

    func (u *U) mix(a []uint8) int32 {
      a[0] = 1
      return 1
    }

    """.ReplaceLineEndings("\n");

  private static GoFile Tree(string declarations) => GoReadParts.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations(declarations)));

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));

  /// <summary>The statements of a function after the pass, without the tabs.</summary>
  private static string Body(string body, string more = "") {
    var text = Lines(GoPrinter.Print(Tree(_library + more + $"func (s *S) F(a, b []uint8, p *[]uint8, n int32, f func([]uint8) int32, w []uint32) []uint8 {{\n{body}\n}}\n").Declarations[^1]));
    return text[(text.IndexOf("{\n", StringComparison.Ordinal) + 2)..^2];
  }

  /// <summary>Whether the first copy of a body is the part itself.</summary>
  private static bool IsPart(string body, string more = "") {
    var text = Body(body, more);
    Assert.That(text, Is.EqualTo(body.Replace("slice0", "part0", StringComparison.Ordinal)).Or.EqualTo(body));
    return text != body;
  }

  #region Parts

  [TestCase("x := slice0(a, 0, n)\nreturn b[:x[0]]")]
  [TestCase("x := slice0(*p, 0, n)\nreturn b[:x[0]]")]
  [TestCase("x := slice0(s.data, 0, n)\nreturn b[:sum(x)]")]
  [TestCase("x := slice0(s.rows[n], 0, n)\nreturn b[:sum(x)]")]
  [TestCase("x := slice0(a[1:], 0, n)\nreturn b[:len(x)]")]
  [TestCase("x := slice0(table, 0, n)\nreturn b[:sum(x[1:])]")]
  [TestCase("x := slice0(made(4), 0, n)\nset()\nreturn b[:sum(x)]")]
  [TestCase("d := []uint8{1, 2}\nx := slice0(d, 0, n)\nreturn b[:sum(x)]")]
  [TestCase("for i := int32(0); i < n; i += 4 {\nx := slice0(a, i, i+4)\ns.count += sum(x)\n}\nreturn b")]
  [TestCase("switch n {\ncase 1:\nx := slice0(a, 0, n)\ns.count = sum(x)\n}\nreturn b")]
  [TestCase("s.count = sum(slice0(a, 0, n))\nreturn b")]
  [TestCase("if sum(slice0(a, 0, n)) > 3 {\nset()\n}\nreturn b")]
  [TestCase("var y int32 = sum(slice0(a, 0, n))\nreturn b[:y]")]
  [TestCase("sum(slice0(a, 0, n))\nset()\nreturn b")]
  public void APartThatIsOnlyRead_IsNoCopy(string body) => Assert.That(IsPart(body), Is.True);

  [TestCase("s.step()")]
  [TestCase("s.count = s.sum(x)")]
  [TestCase("s.count = s.Total(x)")]
  [TestCase("s.count = t.mix2(x)")]
  [TestCase("d := make([]uint8, 4)\nd[0] = 1\ncopy(d, x)\nfill(d, 2)")]
  [TestCase("d := make([]uint8, 4)\ns.data = d\nd[0] = 1")]
  [TestCase("d := made(4)\nd[0] = 1")]
  [TestCase("d := []uint8{}\nd = append(d, x...)\nd = append(d, 1)")]
  [TestCase("s.word = binary.LittleEndian.Uint32(x)")]
  [TestCase("s.count = int32(s.big.Sign()) + int32(big.NewInt(3).Bit(1))")]
  [TestCase("d := w[1:]\nd = d[2:]\nuse := len(d)\ns.count = int32(use)")]
  [TestCase("panic(\"none\")")]
  [TestCase("for i := range s.rows {\ns.count += int32(i)\n}")]
  [TestCase("for i := range s.rows[n] {\ns.count += int32(i)\n}")]
  public void WhatWritesNoSliceSomebodyHolds_ChangesNoPart(string between)
    => Assert.That(IsPart($"x := slice0(s.data, 0, n)\n{between}\nreturn b[:x[0]]", "func (t *T) mix2(a []uint8) int32 {\nreturn sum(a)\n}\n\n"), Is.True);

  [Test]
  public void AWriteInFrontOfTheCopy_ChangesNoPart() {
    Assert.That(IsPart("a[0] = 1\nx := slice0(a, 0, n)\nreturn b[:x[0]]"), Is.True);
    Assert.That(IsPart("d := []uint8{1, 2}\nd[0] = 1\nx := slice0(d, 0, n)\ne := []uint8{1}\ne[0] = 2\nreturn b[:x[0]]"), Is.True);
  }

  [Test]
  public void APartOfAPart_IsNone() {
    Assert.That(Body("x := slice0(a, 0, n)\nfor i := int32(0); i < n; i++ {\ny := slice0(x, i, i+2)\ns.count += sum(y)\n}\nreturn b"), Is.EqualTo("x := part0(a, 0, n)\nfor i := int32(0); i < n; i++ {\ny := part0(x, i, i+2)\ns.count += sum(y)\n}\nreturn b"));
    Assert.That(Body("s.count = sum(slice0(slice0(a, 0, n), 1, 2))\nreturn b"), Is.EqualTo("s.count = sum(part0(part0(a, 0, n), 1, 2))\nreturn b"));
    Assert.That(Body("x := slice0(slice0(a, 0, n), 1, 2)\na[0] = 1\nreturn b[:x[0]]"), Is.EqualTo("x := part0(slice0(a, 0, n), 1, 2)\na[0] = 1\nreturn b[:x[0]]"), "The outer one is of a slice nobody else has, the inner one lives as long.");
  }

  #endregion

  #region Copies

  [TestCase("a[0] = 1")]
  [TestCase("a[0]++")]
  [TestCase("a[0] ^= 1")]
  [TestCase("b[0] = 1")]
  [TestCase("(*p)[0] = 1")]
  [TestCase("table[0] = 1")]
  [TestCase("s.data[0] = 1")]
  [TestCase("s.rows[0][0] = 1")]
  [TestCase("fill(b, 1)")]
  [TestCase("copy(b, x)")]
  [TestCase("clear(a[1:])")]
  [TestCase("binary.LittleEndian.PutUint32(b, 1)")]
  [TestCase("*p = append(*p, 1)")]
  [TestCase("set()")]
  [TestCase("s.put(1)")]
  [TestCase("t.put(1)")]
  [TestCase("f(b)")]
  [TestCase("s.f()")]
  [TestCase("t.Outer()")]
  [TestCase("unknown()")]
  [TestCase("rand.Read(b)")]
  [TestCase("slices.SortFunc(w, compare)")]
  [TestCase("func() {\na[0] = 1\n}()")]
  [TestCase("defer set()")]
  [TestCase("for i := range f {\n_ = i\n}")]
  [TestCase("for i := range s.walk {\n_ = i\n}")]
  [TestCase("for i := range walks[n] {\n_ = i\n}")]
  [TestCase("d := fresh(4)\nd[0] = 1")]
  [TestCase("d := s.data\nd[0] = 1")]
  [TestCase("d := a\nd[0] = 1")]
  public void AWriteWhileThePartCanBeRead_NeedsTheCopy(string between)
    => Assert.That(IsPart($"x := slice0(a, 0, n)\n{between}\nreturn b[:x[0]]", "var walks []func(func(int32) bool) = nil\n\ntype S struct {\nf func()\nwalk func(func(int32) bool)\n}\n\ntype I interface {\nOuter()\n}\n\nfunc (t *T) Outer() {\n}\n\n"), Is.False);

  [Test]
  public void AWriteBehindTheLastRead_NeedsTheCopyToo() => Assert.That(IsPart("x := slice0(a, 0, n)\ny := x[0]\na[0] = 1\nreturn b[:y]"), Is.False);

  [TestCase("x[0] = 1\nreturn b")]
  [TestCase("x = append(x, 1)\nreturn b[:x[0]]")]
  [TestCase("fill(x, 1)\nreturn b")]
  [TestCase("return x")]
  [TestCase("return x[1:]")]
  [TestCase("return fill(x, 1)")]
  [TestCase("s.data = x\nreturn b")]
  [TestCase("s.hold(x)\nreturn b")]
  [TestCase("y := x\nreturn b[:y[0]]")]
  [TestCase("y := &x\nreturn b[:(*y)[0]]")]
  [TestCase("s.count = t.mix(x)\nreturn b")]
  [TestCase("s.count = f(x)\nreturn b")]
  [TestCase("s.count = s.run(x)\nreturn b")]
  [TestCase("s.count = t.Total(x)\nreturn b")]
  [TestCase("g := func() uint8 {\nreturn x[0]\n}\nreturn b[:g()]")]
  public void APartThatIsWrittenOrKept_IsACopy(string rest) => Assert.That(IsPart($"x := slice0(a, 0, n)\n{rest}", "type S struct {\nrun func([]uint8) int32\n}\n\n"), Is.False);

  [TestCase("s.data = slice0(a, 0, n)\nreturn b")]
  [TestCase("return slice0(a, 0, n)")]
  [TestCase("return fill(slice0(a, 0, n), 1)")]
  [TestCase("a[0] = uint8(sum(slice0(a, 0, n)))\nreturn b")]
  [TestCase("for sum(slice0(a, 0, n)) > 1 {\nset()\n}\nreturn b")]
  [TestCase("if x := slice0(a, 0, n); sum(x) > 1 {\nreturn b\n}\nreturn a")]
  [TestCase("x, y := slice0(a, 0, n), 1\nreturn b[:int(x[0])+y]")]
  public void ACopyThatIsKeptOrMadeAgain_Stays(string body) => Assert.That(IsPart(body), Is.False);

  [Test]
  public void TheVariableTheSourceIsHeldBy_IsWatched() {
    Assert.That(IsPart("d := []uint8{1, 2}\nx := slice0(d, 0, n)\nd[0] = 1\nreturn b[:x[0]]"), Is.False);
    Assert.That(IsPart("d := []uint8{1, 2}\nx := slice0(d, 0, n)\nd = append(d[:0], 5)\nreturn b[:x[0]]"), Is.False);
    Assert.That(IsPart("d := [2]uint8{1, 2}\nx := slice0(d[:], 0, n)\nd = [2]uint8{3, 4}\nreturn b[:x[0]]"), Is.False);
    Assert.That(IsPart("d := [2]uint8{1, 2}\ne := d[:]\ns.data = e\nx := slice0(e, 0, n)\nd = [2]uint8{3, 4}\nreturn b[:x[0]]"), Is.False);
    Assert.That(IsPart("d := []uint8{1, 2}\ne := fill(d, 1)\nx := slice0(d, 0, n)\ne[0] = 4\nreturn b[:x[0]]"), Is.False);
    Assert.That(IsPart("x := slice0(either(a), 0, n)\nset()\nreturn b[:x[0]]", "func either(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn a\n}\nreturn table\n}\n\n"), Is.False);
    Assert.That(IsPart("x := slice0(either(a), 0, n)\nreturn b[:x[0]]", "func either(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn a\n}\nreturn table\n}\n\n"), Is.False);
  }

  [TestCase("type S struct {\nstate [4]uint8\n}\n\nfunc all(s *S) []uint8 {\nreturn s.state[:]\n}\n\n", "s.state = [4]uint8{1, 2, 3, 4}")]
  [TestCase("type S struct {\nstates [][4]uint8\n}\n\nfunc all(s *S) []uint8 {\nreturn s.states[0][:]\n}\n\n", "s.states[0] = [4]uint8{1, 2, 3, 4}")]
  [TestCase("var state [4]uint8 = [4]uint8{}\n\nfunc all() []uint8 {\nreturn state[:]\n}\n\n", "state = [4]uint8{1, 2, 3, 4}")]
  [TestCase("type S struct {\nstate [4]uint8\n}\n\nfunc all(s *S) *[4]uint8 {\nreturn &s.state\n}\n\n", "s.state = [4]uint8{1, 2, 3, 4}")]
  [TestCase("type Block [4]uint8\n\ntype S struct {\nstate Block\n}\n\nfunc all(s *S) []uint8 {\nreturn s.state[:]\n}\n\n", "s.state = Block{1, 2, 3, 4}")]
  [TestCase("var state [4]uint8 = [4]uint8{}\n\nfunc all() *[4]uint8 {\nreturn &state\n}\n\n", "state = [4]uint8{1, 2, 3, 4}")]
  [TestCase("func first(a []uint8) *uint8 {\nreturn &a[0]\n}\n\n", "*s.first = 3")]
  public void AnArraySomebodyMayHaveSliced_IsWrittenAsAWhole(string more, string between) {
    Assert.That(IsPart($"x := slice0(a, 0, n)\n{between}\nreturn b[:x[0]]", more), Is.False);
    Assert.That(IsPart($"x := slice0(a, 0, n)\ns.count = sum(x)\nreturn b[:x[0]]", more.Replace("[:]", "", StringComparison.Ordinal).Replace("&a[0]", "nil", StringComparison.Ordinal).Replace("&s", "s", StringComparison.Ordinal)), Is.True);
  }

  #endregion

  #region Copies written in place

  [TestCase("x := append([]uint8{}, a[:n]...)\nreturn b[:x[0]]", "x := a[:n]\nreturn b[:x[0]]")]
  [TestCase("x := append([]uint8{}, a[n:]...)\nfor i := range x {\ns.count += int32(i)\n}\nreturn b[:len(x)]", "x := a[n:]\nfor i := range x {\ns.count += int32(i)\n}\nreturn b[:len(x)]")]
  [TestCase("x := append([]uint8{}, a[:n]...)\nd := []uint8{}\nd = append(d, x...)\nd = append(d, x[1:]...)\ncopy(d, x)\nreturn d", "x := a[:n]\nd := []uint8{}\nd = append(d, x...)\nd = append(d, x[1:]...)\ncopy(d, x)\nreturn d")]
  [TestCase("x := append([]uint8{}, a[:n]...)\ns.word = binary.LittleEndian.Uint32(x[4:])\nreturn b", "x := a[:n]\ns.word = binary.LittleEndian.Uint32(x[4:])\nreturn b")]
  [TestCase("s.count = sum(append([]uint8{}, a[:n]...))\nreturn b", "s.count = sum(a[:n])\nreturn b")]
  [TestCase("s.count = s.sum(append([]uint8{}, a[:n]...))\nreturn b", "s.count = s.sum(a[:n])\nreturn b")]
  [TestCase("s.count = again(append([]uint8{}, a[:n]...), 2)\nreturn b", "s.count = again(a[:n], 2)\nreturn b")]
  public void ACopyWrittenInPlace_IsThePart(string body, string expected) => Assert.That(Body(body, "func again(a []uint8, n int32) int32 {\nif n > 0 {\nreturn again(a, n-1)\n}\nreturn sum(a)\n}\n\n"), Is.EqualTo(expected));

  [TestCase("x := append([]uint8{}, a[:n]...)\nif x == nil {\nreturn a\n}\nreturn b[:x[0]]")]
  [TestCase("x := append([]uint8{}, a[:n]...)\nif isMissing(x) {\nreturn a\n}\nreturn b[:x[0]]")]
  [TestCase("x := append([]uint8{}, a[:n]...)\ns.text = string(x)\nreturn b")]
  [TestCase("x := append([]uint8{}, a[:n]...)\na[0] = 1\nreturn b[:x[0]]")]
  [TestCase("x := append([]uint8{}, a...)\nreturn b[:x[0]]")]
  [TestCase("x := append([]uint8{1}, a[:n]...)\nreturn b[:x[0]]")]
  [TestCase("x := append([]*T{}, rows[:n]...)\nreturn b[:x[0].size]")]
  [TestCase("x := append([]T{}, rows[:n]...)\nreturn b[:x[0].size]")]
  public void ACopyWrittenInPlace_StaysWhereItMayBeSeen(string body) => Assert.That(Body(body), Is.EqualTo(body));

  #endregion

  #region The functions

  [Test]
  public void AFunctionNobodyNeedsACopyOf_GivesThePartItself() {
    var text = Lines(GoPrinter.Print(Tree(_copying + "func F(a []uint8) uint8 {\nx := slice0(a, 0, 2)\nreturn x[0] + G(slice0(a, 1, 2))\n}\n\nfunc G(a []uint8) uint8 {\nreturn a[0]\n}\n")));
    Assert.That(text, Does.Not.Contain("part0"));
    Assert.That(text, Does.Contain("x := slice0(a, 0, 2)\nreturn x[0] + G(slice0(a, 1, 2))"));
    Assert.That(text, Does.Contain("func slice0(l []uint8, s, e int32) []uint8 {\nn := int32(len(l))\nr := []uint8{}\ni := min(s, n)\nj := min(e, n)\nif i < j {\nr = l[i:j:len(l)]\n}\nreturn r\n}"));
  }

  [Test]
  public void AFunctionNobodyCalls_StaysAsItIs()
    => Assert.That(GoPrinter.Print(Tree(_copying + "func F(a []uint8) uint8 {\nx := append([]uint8{}, a[:2]...)\nreturn x[0]\n}\n")), Does.Contain("r = append(r, l[i:j:len(l)]...)").And.Contain("x := a[:2]"));

  [Test]
  public void AFunctionThatStillCopies_StandsBesideItsTwin() {
    var text = GoPrinter.Print(Tree(_copying + "func F(a []uint8) []uint8 {\nx := slice0(a, 0, 2)\nreturn slice0(a, 1, int32(x[0]))\n}\n"));
    Assert.That(text, Does.Contain("func slice0(").And.Contain("func part0(").And.Contain("x := part0(a, 0, 2)").And.Contain("return slice0(a, 1, int32(x[0]))"));
  }

  [Test]
  public void ATwin_TakesANameNobodyHas() {
    var text = GoPrinter.Print(Tree(_copying + "func F(a []uint8) []uint8 {\npart0 := int32(2)\nx := slice0(a, 0, part0)\nreturn slice0(a, 1, int32(x[0]))\n}\n"));
    Assert.That(text, Does.Not.Contain("func part0(").And.Contain("func slice0("));
    Assert.That(text, Does.Match(@"func part0\w+\("));
  }

  [Test]
  public void AnExportedFunction_StaysInThePackage()
    => Assert.That(GoPrinter.Print(Tree(_copying.Replace("slice0", "Head", StringComparison.Ordinal) + "func F(a []uint8) uint8 {\nx := Head(a, 0, 2)\nreturn x[0]\n}\n")), Does.Contain("func Head(").And.Contain("func part(").And.Contain("x := part(a, 0, 2)"));

  [Test]
  public void AFunctionThatGivesAPointer_IsKnownToo() {
    var text = GoPrinter.Print(Tree(_copying.Replace(") []uint8 {", ") *[]uint8 {", StringComparison.Ordinal).Replace("return r", "return &r", StringComparison.Ordinal) + "func F(a []uint8) uint8 {\nx := slice0(a, 0, 2)\nreturn (*x)[0]\n}\n"));
    Assert.That(text, Does.Contain("r = l[i:j:len(l)]").And.Contain("return &r").And.Not.Contain("part0"));
  }

  [TestCase("r = append(r, l[i:j:len(l)]...)", "r = append(l, l[i:j:len(l)]...)")]
  [TestCase("r = append(r, l[i:j:len(l)]...)", "r = append(r, k[i:j:len(l)]...)")]
  [TestCase("r = append(r, l[i:j:len(l)]...)", "r = append(r, l[i:j:len(l)]...)\n    r[0] = 1")]
  [TestCase("r := []uint8{}", "r := []uint8{1}")]
  [TestCase("r := []uint8{}", "r := []uint8{}\n  r = append(r, 1)")]
  [TestCase("r := []uint8{}", "r := []uint8{}\n  s.step()")]
  [TestCase("r := []uint8{}", "r := []uint8{}\n  if n > 7 {\n    return l\n  }")]
  [TestCase("return r", "return l")]
  [TestCase("return r", "return &l")]
  [TestCase("return r", "return r[1:]")]
  [TestCase("(l []uint8, ", "(l []*T, ")]
  [TestCase("(l []uint8, ", "(l []T, ")]
  [TestCase("(l []uint8, ", "(l *[]uint8, ")]
  [TestCase("if i < j {", "if i := i + 1; i < j {")]
  [TestCase("  return r\n", "")]
  public void AFunctionThatDoesSomethingElse_IsCalled(string part, string other) {
    var changed = _copying.Replace(part, other, StringComparison.Ordinal);
    Assert.That(changed, Is.Not.EqualTo(_copying));
    var text = changed + "func F(a []uint8) uint8 {\nx := slice0(a, 0, 2)\nreturn x[0]\n}\n";
    Assert.That(GoPrinter.Print(Tree(text)), Does.Contain("x := slice0(a, 0, 2)").And.Contain(" = append(").And.Not.Contain("part0"));
  }

  [Test]
  public void AVariableNamedLikeTheFunction_IsCalled() => Assert.That(IsPart("slice0 := pick(n)\nx := slice0(a, 0, n)\nreturn b[:x[0]]"), Is.False);

  [Test]
  public void AHelper_StaysAsItIsWritten() {
    var declarations = GoSyntaxReader.ReadDeclarations(_copying + "func F(a []uint8) uint8 {\nx := slice0(a, 0, 2)\nreturn x[0]\n}\n").Select(declaration => declaration with { IsHelper = true }).ToList();
    var tree = new GoFile([], "p", [], declarations);
    Assert.That(GoReadParts.Run(tree), Is.SameAs(tree));
  }

  [Test]
  public void ACopyThatStandsInTwoPlaces_StaysThere() {
    var function = (GoFuncDecl)GoSyntaxReader.ReadDeclarations("func F(a []uint8, n int32) int32 {\nif n > 0 {\nn = sum(append([]uint8{}, a[:n]...))\n}\nreturn n\n}\n").Single();
    var shared = ((GoIf)function.Body.Statements[0]).Then.Statements[0];
    var twice = function with { Body = new([function.Body.Statements[0], shared, function.Body.Statements[1]]) };
    var tree = new GoFile([], "p", [], [.. GoSyntaxReader.ReadDeclarations(_library), twice]);
    Assert.That(GoPrinter.Print(GoReadParts.Run(tree).Declarations[^1]), Is.EqualTo(GoPrinter.Print(twice)));
  }

  #endregion

  [Test]
  public void Null_IsRefused() => Assert.That(() => GoReadParts.Run(null!), Throws.ArgumentNullException);

}
