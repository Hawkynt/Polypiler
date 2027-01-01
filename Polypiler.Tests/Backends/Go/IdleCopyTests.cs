using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Copies of slices nobody else holds, and copies that are only read (#3906). The packages are built and run in <c>tests/features/lang/go/be-go-idle-copies.feature</c>.</summary>
[TestFixture]
public sealed class IdleCopyTests {

  /// <summary>What the functions under test call.</summary>
  private const string Library = """
    var table []uint8 = []uint8{1, 2}

    var count int32 = 0

    func join(a, b []uint8) []uint8 {
      r := make([]uint8, len(a) + len(b))
      copy(r, a)
      copy(r[len(a):], b)
      return r
    }

    func list(n int32) *[]uint8 {
      r := &[]uint8{}
      for i := int32(0); i < n; i++ {
        *r = append(*r, uint8(i))
      }
      return r
    }

    func add(r, p *[]uint8) *[]uint8 {
      if len(*p) > 0 {
        *r = append(*r, *p...)
      }
      return r
    }

    func fill(a []uint8, v uint8) []uint8 {
      for i := range a {
        a[i] = v
      }
      return a
    }

    func shared() []uint8 {
      return table
    }

    func sum(a []uint8) int32 {
      s := int32(0)
      for _, x := range a {
        s += int32(x)
      }
      return s
    }

    func counted(a []uint8) int32 {
      count++
      return int32(len(a))
    }

    """;

  private static GoFile Tree(string declarations, bool ordered = false)
    => GoIdleCopies.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations(Library + declarations)), ordered);

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));

  /// <summary>The statements of a function after the pass, without the tabs.</summary>
  private static string Body(string body, string more = "", bool ordered = false)
    => Lines(GoPrinter.Print(Tree(more + $"func F(a, b []uint8, p, l *[]uint8, s *S, n int32, f func([]uint8) int32) []uint8 {{\n{body}\n}}\n", ordered).Declarations[^1]).Split("{\n", 2)[1]);

  /// <summary>Whether <c>slices.Clone</c> of what a function gives stays.</summary>
  private static bool Copied(string function, string call = "g(a)") {
    var statement = Body($"return slices.Clone({call})", function + "\n\n");
    Assert.That(statement, Is.EqualTo($"return {call}").Or.EqualTo($"return slices.Clone({call})"));
    return statement.Contains("Clone", StringComparison.Ordinal);
  }

  #region What is made for the caller

  [TestCase("join(a, b)")]
  [TestCase("*list(n)")]
  [TestCase("*add(list(n), p)")]
  [TestCase("*add(add(&[]uint8{}, p), p)")]
  [TestCase("*add(add(&[]uint8{1}, p), l)")]
  [TestCase("fill(make([]uint8, 4), 7)")]
  [TestCase("fill(append([]uint8{}, a...), 7)")]
  [TestCase("fill(join(a, b), 7)")]
  [TestCase("join(a, b)[1:]")]
  [TestCase("(*list(n))[1:3:4]")]
  [TestCase("append(join(a, b), 1)")]
  [TestCase("binary.BigEndian.AppendUint32(join(a, b), x)")]
  [TestCase("strconv.AppendInt(join(a, b), x, 10)")]
  [TestCase("slices.Clone(a)")]
  public void ASliceMadeForTheCaller_IsNotCopied(string made) {
    Assert.That(Body($"return slices.Clone({made})"), Is.EqualTo($"return {made}"));
    Assert.That(Body($"return append([]uint8{{}}, {made}...)"), Is.EqualTo($"return {made}"));
  }

  [TestCase("shared()")]
  [TestCase("fill(a, 7)")]
  [TestCase("*add(p, l)")]
  [TestCase("table")]
  [TestCase("a")]
  [TestCase("*p")]
  [TestCase("s.data")]
  [TestCase("s.make()")]
  [TestCase("unknown(a)")]
  [TestCase("f(a)")]
  [TestCase("add(p)[0]")]
  [TestCase("func() []uint8 {\nreturn nil\n}()")]
  [TestCase("a[1:]")]
  [TestCase("append(a, 1)")]
  [TestCase("rows(n)[0]")]
  [TestCase("rows(n)[0][1:]")]
  public void ASliceSomebodyMayHold_IsCopied(string held)
    => Assert.That(Body($"return slices.Clone({held})", "func rows(n int32) [][]uint8 {\nreturn [][]uint8{table}\n}\n\n"), Is.EqualTo(Lines($"return slices.Clone({held})\n}}")));

  [Test]
  public void OnlyACopyIntoNothing_IsOne() {
    Assert.That(Body("return append([]uint8{1}, join(a, b)...)"), Is.EqualTo("return append([]uint8{1}, join(a, b)...)"));
    Assert.That(Body("return append([]uint8{}, 1)"), Is.EqualTo("return append([]uint8{}, 1)"));
    Assert.That(Body("return append(a, join(a, b)...)"), Is.EqualTo("return append(a, join(a, b)...)"));
  }

  [TestCase("return []uint8{1}")]
  [TestCase("return slices.Clone(a)")]
  [TestCase("r := []uint8{}\nif len(a) > 3 {\nr = join(a, a)\n}\nreturn r")]
  [TestCase("var r *[]uint8\nif len(a) > 3 {\nr = list(1)\n} else {\nr = &[]uint8{}\n}\nreturn *r")]
  [TestCase("r := []uint8{}\nadd(&r, list(2))\nreturn r")]
  [TestCase("r := []uint8{}\nr = append(r, a...)\nr[0] = 1\nr[1]++\nr[2] ^= 3\nx := r[0]\nr = append(r, x)\nreturn r[1:]")]
  [TestCase("r := make([]uint8, 3)\nfor i := range r {\nr[i] = a[i]\n}\nswitch len(r) {\ncase 1:\nreturn r\n}\nreturn r")]
  [TestCase("if len(a) == 0 {\npanic(\"none\")\n}\nreturn join(a, a)")]
  [TestCase("r := &[]uint8{}\n*r = append(*r, 1)\nreturn *r")]
  [TestCase("r := join(a, a)\nif r == nil {\nreturn []uint8{}\n}\n_ = r\nreturn r")]
  [TestCase("var r []uint8 = make([]uint8, 2)\nclear(r)\ncopy(r, a)\nreturn r")]
  [TestCase("{\nr := make([]uint8, 2)\nreturn r\n}")]
  [TestCase("r := make([]uint8, 2)\nfor i, j := 0, 1; i < 2; i++ {\nr[i] = uint8(j)\n}\nreturn r")]
  [TestCase("r := make([]uint8, 2)\nbinary.LittleEndian.PutUint16(r, x)\nif binary.LittleEndian.Uint16(r[0:]) == 1 {\nreturn r\n}\nreturn r")]
  [TestCase("r := make([]uint8, 2)\nif sum(r) == 1 && string(r) != strings.ToUpper(string(r)) {\nreturn r\n}\nreturn r")]
  [TestCase("r := make([]uint8, 2)\nwalk:\nfor i := range r {\nif i > 0 {\nbreak walk\n}\n}\nreturn r")]
  [TestCase("r := make([]uint8, 2)\nfor {\nif !(len(r) > 1) {\nreturn r\n}\nr = r[1:]\n}")]
  [TestCase("r := make([]uint8, 2)\nvar x, y int32 = 1, 2\nuse(x, y)\nswitch {\ndefault:\nreturn r\n}\nreturn r")]
  [TestCase("r := [4]uint8{}\nr[2] = 1\nreturn r[1:]")]
  public void AFunctionThatGivesOnlyWhatItMade_MakesIt(string body) => Assert.That(Copied($"func g(a []uint8) []uint8 {{\n{body}\n}}"), Is.False);

  [TestCase("table = make([]uint8, 1)\nreturn table")]
  [TestCase("r := make([]uint8, 1)\ntable = r\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nholder.data = r\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nrows[0] = r\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nrows = append(rows, r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := r\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := r\nreturn q")]
  [TestCase("r := make([]uint8, 1)\nq := r[1:]\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := &r[0]\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nholder.data = &r\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nuse(r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nholder.use(r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nslices.Grow(r, 1)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nhold(r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\ndefer sum(r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := func() []uint8 {\nreturn r\n}\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nswitch x := r.(type) {\ncase int:\nuse(x)\n}\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nuse(&T{Data: r})\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := add(&r, p)\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nif len(a) > 2 {\nr = a\n}\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nr, q := two()\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nfor _, r = range rows {\nuse(1)\n}\nreturn r")]
  [TestCase("for _, r := range rows {\nreturn r\n}\nreturn []uint8{}")]
  [TestCase("var r []uint8\nreturn r")]
  [TestCase("table := make([]uint8, 1)\nreturn table")]
  [TestCase("return nil")]
  [TestCase("return a")]
  [TestCase("if len(a) > 2 {\nreturn table\n}\nreturn []uint8{}")]
  [TestCase("r := make([]uint8, 1)\nvar q, x = r, 1\nuse(q, x)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nvar q, x = two(r)\nuse(q, x)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nholder.data = any(r)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nholder.data = r.(*T)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\nq := &r[0].Part\nuse(q)\nreturn r")]
  [TestCase("r := make([]uint8, 1)\ngo_ := map[string][]uint8{\"a\": r}\nuse(go_)\nreturn r")]
  [TestCase("r := [][4]uint8{}\nq := r[0][1:]\nuse(q)\nreturn r[1][1:]")]
  public void AFunctionThatGivesWhatIsHeld_DoesNot(string body)
    => Assert.That(Copied($"var rows [][]uint8 = nil\n\nfunc hold(a []uint8) {{\ntable = a\n}}\n\nfunc g(a []uint8) []uint8 {{\n{body}\n}}"), Is.True);

  [Test]
  public void FunctionsThatCallThemselves_AreFollowedToTheEnd() {
    Assert.That(Copied("func g(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn g(a[1:])\n}\nreturn make([]uint8, 1)\n}"), Is.False);
    Assert.That(Copied("func g(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn h(a[1:])\n}\nreturn make([]uint8, 1)\n}\n\nfunc h(a []uint8) []uint8 {\nreturn g(a)\n}"), Is.False);
    Assert.That(Copied("func g(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn h(a[1:])\n}\nreturn make([]uint8, 1)\n}\n\nfunc h(a []uint8) []uint8 {\nif len(a) > 5 {\nreturn table\n}\nreturn g(a)\n}"), Is.True);
    Assert.That(Copied("func g(a []uint8) []uint8 {\nif len(a) > 2 {\nreturn h(a[1:])\n}\nreturn make([]uint8, 1)\n}\n\nfunc h(a []uint8) []uint8 {\nif len(a) > 5 {\nreturn a\n}\nreturn g(a)\n}"), Is.True);
  }

  #endregion

  #region Variables

  [Test]
  public void AVariableNotNamedAgain_IsTheCopy() {
    Assert.That(Body("t := make([]uint8, 4)\nt[0] = 1\nblock := slices.Clone(t)\nblock[1] = 2\ns.data = block\nreturn block"),
      Is.EqualTo("block := make([]uint8, 4)\nblock[0] = 1\nblock[1] = 2\ns.data = block\nreturn block"));
    Assert.That(Body("made := make([]uint8, 4)\nt2 := slices.Clone(made)\ns.data = &t2\nreturn t2"), Is.EqualTo("made := make([]uint8, 4)\ns.data = &made\nreturn made"));
    Assert.That(Body("t := make([]uint8, 4)\ns.data = slices.Clone(t)\nreturn a"), Is.EqualTo("t := make([]uint8, 4)\ns.data = t\nreturn a"));
    Assert.That(Body("t := list(4)\nu := slices.Clone(*t)\ns.data = &u\nreturn u"), Is.EqualTo("t := list(4)\nu := *t\ns.data = &u\nreturn u"));
    Assert.That(Body("t := make([]uint8, 4)\nreturn slices.Clone(t)"), Is.EqualTo("t := make([]uint8, 4)\nreturn t"));
  }

  [Test]
  public void AChainOfCopies_IsNone()
    => Assert.That(Body("t := slices.Clone(join(a, b))\nt2 := slices.Clone(t)\nt3 := slices.Clone(t2)\ns.data = t3\nreturn a"), Is.EqualTo("t := join(a, b)\ns.data = t\nreturn a"));

  [TestCase("t := make([]uint8, 4)\nu := slices.Clone(t)\nu[0] = 1\nreturn join(t, u)")]
  [TestCase("t := make([]uint8, 4)\nfor i := range n {\nu := slices.Clone(t)\nu[0] = uint8(i)\ns.data = u\n}\nreturn a")]
  [TestCase("t := make([]uint8, 4)\nif n > 0 {\ns.data = slices.Clone(t)\n}\nreturn a")]
  [TestCase("t := make([]uint8, 4)\ns.data = t\nu := slices.Clone(t)\nu[0] = 1\nreturn u")]
  [TestCase("t := make([]uint8, 4)\ns.set(slices.Clone(t), t)\nreturn a")]
  [TestCase("t := a\nu := slices.Clone(t)\nu[0] = 1\nreturn u")]
  [TestCase("u := slices.Clone(a)\nu[0] = 1\nreturn u")]
  public void AVariableSomebodyMayRead_IsCopied(string body) => Assert.That(Body(body), Is.EqualTo(body));

  [Test]
  public void AVariableDeclaredTwice_KeepsItsName()
    => Assert.That(Body("t := make([]uint8, 4)\nblock := slices.Clone(t)\ns.data = block\nfor i := range n {\nblock := i\nuse(block)\n}\nreturn a"),
      Is.EqualTo("t := make([]uint8, 4)\nblock := t\ns.data = block\nfor i := range n {\nblock := i\nuse(block)\n}\nreturn a"));

  #endregion

  #region Copies that are only read

  [TestCase("*l = append(*l, t...)", "*l = append(*l, *p...)")]
  [TestCase("s.data = join(t, b)", "s.data = join(*p, b)")]
  [TestCase("x := sum(t)", "x := sum(*p)")]
  [TestCase("sum(t)", "sum(*p)")]
  [TestCase("var x int32 = sum(t) + sum(b)", "var x int32 = sum(*p) + sum(b)")]
  [TestCase("s.data = join(join(b, t), b)", "s.data = join(join(b, *p), b)")]
  public void ACopyTheNextStatementReads_IsReadInPlace(string reader, string read) {
    Assert.That(Body($"t := slices.Clone(*p)\n{reader}\nreturn a"), Is.EqualTo($"{read}\nreturn a"));
    Assert.That(Body($"t := slices.Clone(*p)\n{reader}\nreturn a", ordered: true), Is.EqualTo($"t := slices.Clone(*p)\n{reader}\nreturn a"), "A module that tells the traps apart.");
  }

  [Test]
  public void ACopyThatIsAnArgument_IsReadInPlace() {
    Assert.That(Body("return join(slices.Clone(*p), slices.Clone(a))"), Is.EqualTo("return join(*p, a)"));
    Assert.That(Body("return slices.Clone(join(slices.Clone(*p), b))"), Is.EqualTo("return join(*p, b)"));
    Assert.That(Body("t := slices.Clone(*p)\nu := slices.Clone(join(t, slices.Clone(*s.rows[n])))\ns.data = &u\nreturn a"), Is.EqualTo("u := join(*p, *s.rows[n])\ns.data = &u\nreturn a"));
    Assert.That(Body("return join(slices.Clone(*p), b)", ordered: true), Is.EqualTo("return join(slices.Clone(*p), b)"));
  }

  [TestCase("t := slices.Clone(*p)\n(*p)[0] = 1\nreturn join(t, b)")]
  [TestCase("t := slices.Clone(*p)\nx := sum(t)\nreturn join(t, a[:x])")]
  [TestCase("t := slices.Clone(*p)\ns.data = join(t, t)\nreturn a")]
  [TestCase("t := slices.Clone(*p)\ns.data = t\nreturn a")]
  [TestCase("t := slices.Clone(*p)\nx := counted(t)\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nx := f(t)\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nx := s.read(t)\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nx := sum(t) + s.read(b)\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nx := sum(t) + sum(fill(b, 1))\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nx := n > 0 && sum(t) > 0\nuse(x)\nreturn a")]
  [TestCase("t := slices.Clone(*p)\nx := n > 0 || sum(t) > 0\nuse(x)\nreturn a")]
  [TestCase("t := slices.Clone(*s.read(b))\nx := sum(t)\nreturn a[:x]")]
  [TestCase("t := slices.Clone(*p)\nif sum(t) > 0 {\nreturn b\n}\nreturn a")]
  [TestCase("t := slices.Clone(*p)\ns.rows[counted(b)] = join(t, b)\nreturn a")]
  [TestCase("t := slices.Clone(*p)\n*s.list() = append(*s.list(), t...)\nreturn a")]
  [TestCase("t := slices.Clone(*p)\n*l = append(*l, t[0])\nreturn a")]
  [TestCase("s.data = fill(slices.Clone(a), 1)\nreturn a")]
  [TestCase("s.data = s.join(slices.Clone(a), b)\nreturn a")]
  public void ACopyThatIsNotOnlyRead_Stays(string body) => Assert.That(Body(body), Is.EqualTo(body));

  /// <summary>Whether a function reads the copy it is given in place.</summary>
  private static bool IsRead(string body, string type = "[]uint8") {
    var text = Body($"x := g(slices.Clone(a), b)\nuse(x)\nreturn a", $"var rows [][]uint8 = nil\n\nfunc g(p []uint8, q {type}) int32 {{\n{body}\n}}\n\n");
    Assert.That(text, Is.EqualTo("x := g(a, b)\nuse(x)\nreturn a").Or.EqualTo("x := g(slices.Clone(a), b)\nuse(x)\nreturn a"));
    return !text.Contains("Clone", StringComparison.Ordinal);
  }

  [TestCase("return int32(p[0])")]
  [TestCase("r := make([]uint8, 4)\ncopy(r[1:], p)\nfill(r[1:], 3)\nfill(append(r, 1), 3)[0] = 2\nreturn int32(r[0])")]
  [TestCase("r := list(3)\n(*r)[0] = p[0]\nfill((&[]uint8{1})[0:], 1)\nreturn sum(*r)")]
  [TestCase("s := 0\nn := len(p)\nfor i := range n {\ns += i\n}\nfor i := range 3 {\ns += i\n}\nfor i := range q {\ns += i\n}\nr := make([]uint8, 2)\nfor i := range r {\ns += i\n}\nreturn int32(s)")]
  [TestCase("if len(p) > 3 {\npanic(\"long\")\n}\nreturn int32(math.Sqrt(2.0))")]
  [TestCase("clear(make([]uint8, 3))\nreturn -int32(p[0])")]
  public void AFunctionThatWritesOnlyWhatItMade_ReadsInPlace(string body) => Assert.That(IsRead(body), Is.True);

  [TestCase("p[0] = 1\nreturn 1")]
  [TestCase("p[0]++\nreturn 1")]
  [TestCase("copy(p, q)\nreturn 1")]
  [TestCase("fill(p[1:], 1)\nreturn 1")]
  [TestCase("fill(p, 1)[0] = 1\nreturn 1")]
  [TestCase("shared()[0] = 1\nreturn 1")]
  [TestCase("rows[0][0] = 1\nreturn 1")]
  [TestCase("table[0] = 1\nreturn 1")]
  [TestCase("count = 1\nreturn 1")]
  [TestCase("count += 2\nreturn 1")]
  [TestCase("holder.count++\nreturn 1")]
  [TestCase("table = p\nreturn 1")]
  [TestCase("r := table\nr[0] = 1\nreturn 1")]
  [TestCase("r := table\nfor i := range r {\nuse(i)\n}\nreturn 1")]
  [TestCase("r := holder.all\nfor i := range r {\ncopy(p[:0], q)\n_ = i\n}\nreturn 1")]
  [TestCase("for i := range holder.all {\n_ = i\n}\nreturn 1")]
  [TestCase("r := holder.all\nfor i := range r {\n_ = i\n}\nreturn 1")]
  [TestCase("holder.run()\nreturn 1")]
  [TestCase("binary.BigEndian.PutUint16(p, 1)\nreturn 1")]
  public void AFunctionThatWritesMore_IsGivenTheCopy(string body) => Assert.That(IsRead(body), Is.False);

  [Test]
  public void AFunctionThatWalksAFunction_IsGivenTheCopy() {
    Assert.That(IsRead("for i := range q {\n_ = i\n}\nreturn 1", "func(func(int32) bool)"), Is.False);
    Assert.That(IsRead("for i := range q {\n_ = i\n}\nreturn 1", "iter.Seq[int32]"), Is.False);
  }

  [Test]
  public void AListGivenTheSliceOfAnother_IsHeldByBoth() {
    Assert.That(Copied("func share(p *[]uint8) *[]uint8 {\n*p = table\nreturn p\n}\n\nfunc g(a []uint8) []uint8 {\nr := &[]uint8{}\nshare(r)\nreturn *r\n}"), Is.True);
    Assert.That(Copied("func grow(p *[]uint8) *[]uint8 {\n*p = append(*p, 1)\nreturn p\n}\n\nfunc g(a []uint8) []uint8 {\nr := &[]uint8{}\ngrow(r)\nreturn *r\n}"), Is.False);
  }

  #endregion

  [Test]
  public void TwoBlocksWithACopy_AreBothSeen()
    => Assert.That(Body("if n > 0 {\nt := make([]uint8, 4)\ns.data = slices.Clone(t)\n} else {\nt2 := make([]uint8, 5)\ns.data = slices.Clone(t2)\n}\nreturn a"),
      Is.EqualTo("if n > 0 {\nt := make([]uint8, 4)\ns.data = t\n} else {\nt2 := make([]uint8, 5)\ns.data = t2\n}\nreturn a"));

  [Test]
  public void AGenericFunction_IsKnown()
    => Assert.That(Body("return slices.Clone(pick[uint8](n))", "func pick[T any](n int32) []T {\nreturn make([]T, n)\n}\n\n"), Is.EqualTo("return pick[uint8](n)"));

  [Test]
  public void AFunctionOfTwoResults_KeepsWhatItGives()
    => Assert.That(Copied("func both(p []uint8) ([]uint8, int32) {\nreturn p, 1\n}\n\nfunc g(a []uint8) []uint8 {\nr := make([]uint8, 2)\nq, x := both(r)\nuse(q, x)\nreturn r\n}"), Is.True);

  [Test]
  public void ACommentOfTheCopy_StandsInFrontOfItsReader() {
    var function = (GoFuncDecl)GoSyntaxReader.ReadDeclarations("func F(p, l *[]uint8) {\nt := slices.Clone(*p)\n*l = append(*l, t...)\n}\n").Single();
    var tree = new GoFile([], "p", [], [function with { Body = new([function.Body.Statements[0] with { Leading = new(0, ["The rest."]) }, function.Body.Statements[1]]) }]);
    Assert.That(GoPrinter.Print(GoIdleCopies.Run(tree, false).Declarations[0]), Does.Contain("// The rest.\n\t*l = append(*l, *p...)"));
  }

  [Test]
  public void AHelper_StaysAsItIsWritten() {
    var declarations = GoSyntaxReader.ReadDeclarations(Library + "func F(a []uint8) []uint8 {\nreturn slices.Clone(join(a, a))\n}\n").Select(declaration => declaration with { IsHelper = true }).ToList();
    var tree = new GoFile([], "p", [], declarations);
    Assert.That(GoPrinter.Print(GoIdleCopies.Run(tree, false)), Is.EqualTo(GoPrinter.Print(tree)));
  }

  /// <summary>Whether <c>slices.Clone</c> of what a method gives stays.</summary>
  private static bool IsMethodCopied(string methods, string call = "s.made()")
    => GoPrinter.Print(Tree(methods + $"\n\nfunc (s *S) join(o *O) []uint8 {{\nreturn slices.Clone({call})\n}}\n").Declarations[^1]).Contains("slices.Clone", StringComparison.Ordinal);

  [Test]
  public void AMethod_IsKnownByAllThatHaveItsName() {
    const string Made = "func (s *S) made() []uint8 {\nreturn slices.Clone(join(s.data, s.data))\n}";
    Assert.That(GoPrinter.Print(Tree(Made + "\n").Declarations[^1]), Does.Contain("return join(s.data, s.data)"));
    Assert.That(IsMethodCopied(Made), Is.False);
    Assert.That(IsMethodCopied(Made, "s.other.made()"), Is.False);
    Assert.That(IsMethodCopied(Made + "\n\nfunc (t *T) made() []uint8 {\nreturn t.data\n}"), Is.True, "The method of another type.");
    Assert.That(IsMethodCopied(Made + "\n\ntype T struct {\nmade func() []uint8\n}"), Is.True, "A field.");
  }

  [Test]
  public void AMethodOfAnExportedName_IsKnownOfTheReceiverAlone() {
    const string Made = "func (s *S) Made() []uint8 {\nreturn make([]uint8, 2)\n}";
    Assert.That(IsMethodCopied(Made, "s.Made()"), Is.False);
    Assert.That(IsMethodCopied(Made, "o.Made()"), Is.True, "What may be of the standard library.");
    Assert.That(IsMethodCopied(Made + "\n\ntype I interface {\nMade() []uint8\n}", "s.Made()"), Is.True, "What somebody else may have written.");
    Assert.That(IsMethodCopied("func (s *S) made() []uint8 {\nreturn make([]uint8, 2)\n}\n\ntype I interface {\nmade() []uint8\n}"), Is.False, "Nobody else writes one.");
  }

  [Test]
  public void Null_IsRefused() => Assert.That(() => GoIdleCopies.Run(null!, false), Throws.ArgumentNullException);

}
