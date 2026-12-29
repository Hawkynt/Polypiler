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

  #region Stores by the type of the element

  /// <summary>What the functions below store into, one field for each type.</summary>
  private const string _state = """
    type Row [4]uint8

    type Bytes []uint8

    type Pair struct {
      low uint8
    }

    type W struct {
      words []uint32
      held *[]uint64
      flags []bool
      octets []byte
      named Bytes
      table [][]uint32
      rows [][]uint8
      blocks []Row
      pairs []Pair
      either []uint8
      sum *big.Int
      counts map[int32][]uint32
      order []string
    }

    type V struct {
      either []uint32
      stream *W
    }

    var words []uint32 = []uint32{1, 2}

    var masks = [2]uint32{1, 2}

    func (w *W) mix(i int32) {
      t := w.words
      t[i] ^= 1
    }

    func (w *W) crypt(a []uint8) []uint8 {
      w.mix(0)
      r := make([]uint8, len(a))
      copy(r, a)
      return r
    }

    func swap(d []uint32) {
      d[0], d[1] = d[1], d[0]
    }

    func store[T any](d []T, v T) {
      kept = d
      d[0] = v
    }

    func numbers(n int32) []uint32 {
      return words[n:]
    }

    func (w *W) numbers() *[]uint64 {
      return w.held
    }

    func pick(a []uint8, isOther bool) []uint8 {
      return a
    }


    """;

  private static readonly string _arrays = _state.ReplaceLineEndings("\n") + "func (r *Row) keep() {\n}\n\nfunc turned(m [4]uint8) [4]uint8 {\nm[0] = m[1]\nreturn m\n}\n\n";

  private static bool IsPartBeside(string between) => IsPart($"x := slice0(a, 0, n)\n{between}\nreturn b[:x[0]]", _state.ReplaceLineEndings("\n"));

  /// <summary>Go reads memory as one type alone: no slice of words has an element that is a byte of the part.</summary>
  [TestCase("w2 := s.words\nw2[0] = 1")]
  [TestCase("s.words[n] = 1")]
  [TestCase("s.words[n]++")]
  [TestCase("(*s.held)[n] = 1")]
  [TestCase("t := s.held\n(*t)[0] = 1")]
  [TestCase("t := &s.words\n(*t)[0] = 1")]
  [TestCase("s.flags[0] = true")]
  [TestCase("s.table[0][1] = 1")]
  [TestCase("t := s.table[1]\nt[0] = 1")]
  [TestCase("copy(s.words[2:], w)")]
  [TestCase("clear(s.words)")]
  [TestCase("w[0] = 1")]
  [TestCase("words[0] = 1")]
  [TestCase("masks[0] = 1")]
  [TestCase("swap(s.words)")]
  [TestCase("swap(words[1:])")]
  [TestCase("s.mix(3)")]
  [TestCase("y := s.crypt(x)\n_ = y")]
  [TestCase("t := numbers(n)\nt[0] = 1")]
  [TestCase("(*s.numbers())[0] = 1")]
  [TestCase("t := append(s.words, 1)\nt[0] = 1")]
  [TestCase("t := s.any.([]uint32)\nt[0] = 1")]
  [TestCase("var t []uint32 = s.other\nt[0] = 1")]
  [TestCase("var t []uint32\nt = s.other\nt[0] = 1")]
  [TestCase("var t = s.words\nt[0] = 1")]
  [TestCase("s.counts[1][0] = 1")]
  [TestCase("s.order[0] = \"a\"")]
  [TestCase("t := new([]uint32)\n(*t)[0] = 1")]
  [TestCase("t := new(s.words)\n(*t)[0] = 1")]
  [TestCase("t := []uint32(s.other)\nt[0] = 1")]
  [TestCase("s.stream.words[0] = 1")]
  [TestCase("s.sum.Add(s.sum, big.NewInt(3))")]
  [TestCase("t := new(big.Int).Set(s.sum)\nt.Mul(t, s.sum)")]
  [TestCase("y := s.words\nfor i := range y {\ny[i] = 0\n}")]
  [TestCase("for _, row := range s.table {\nrow[0] = 1\n}")]
  [TestCase("for i, row := range s.table {\nrow[i] = 1\n}")]
  public void AStoreIntoElementsOfAnotherType_ChangesNoPart(string between) => Assert.That(IsPartBeside(between), Is.True);

  /// <summary>What gives a slice its type, one declaration for each.</summary>
  private static readonly string _origins = """
    type Q[T any] struct {
      items []T
      count int32
    }

    type Words []uint32

    type X struct {
      runes []rune
      signs []int32
      grid *[2]uint32
      lines *[2][]uint32
      sized [size]uint32
      calls []func()
      name string
      clash []uint32
      sum *big.Int
      any interface{}
    }

    var mirrored = words

    var strange = elsewhere

    var words []uint32 = []uint32{1, 2}

    func reset[T any](q *Q[T]) {
      q.words[0] = 1
      q.words = nil
    }

    func (q *Q[T]) empty() {
      words[0] = 1
    }

    func (x *X) mark(a []uint32, k int32) {
      a[0] = 1
    }

    func (y *Y) mark(k int32, a []uint32) {
      a[0] = 1
    }

    func (x *X) Words() []uint32 {
      return words
    }

    func (x *X) words() []uint32 {
      return words
    }

    func (x *X) pair() ([]uint32, bool) {
      return words, true
    }

    func (x *X) clash() []uint32 {
      return words
    }

    func share(x *X) *uint8 {
      d := x.Words()
      return &x.octets[len(d)]
    }


    """.ReplaceLineEndings("\n");

  [TestCase("x.runes[0] = 1", true)]
  [TestCase("x.signs[0] = 1", true)]
  [TestCase("x.grid[0] = 1", true)]
  [TestCase("t := x.grid[:]\nt[0] = 1", true)]
  [TestCase("x.lines[0][1] = 1", true)]
  [TestCase("t := (*x.lines)[1]\nt[0] = 1", true)]
  [TestCase("*x.grid = [2]uint32{1}", true)]
  [TestCase("mirrored[0] = 1", true)]
  [TestCase("x.mark(w, n)", true)]
  [TestCase("x.mark(w, true)", true)]
  [TestCase("x.words()[0] = 1", true)]
  [TestCase("x.Words()[0] = 1", true)]
  [TestCase("y := X{}\ny.Words()[0] = 1", true)]
  [TestCase("x.name = x.name + \"a\"", true)]
  [TestCase("t := x.name + \"a\"\nr := t[1:]\nt = r[1:]", true)]
  [TestCase("t := \"a\" + x.other\nr := t[1:]\nt = r", true)]
  [TestCase("t := x.sum\nt.Add(t, x.sum)", true)]
  [TestCase("t := map[int32][]uint32{1: w}\nfor i := range t {\nt[i][0] = 1\n}", true)]
  [TestCase("t := x.sum\nfor range t {\nn++\n}", true)]
  [TestCase("t := x.name\nfor range t {\nn++\n}", true)]
  [TestCase("t := new(Words)\n(*t)[0] = 1", true)]
  [TestCase("t := new(*[2]uint32)\n(**t)[0] = 1", false)]
  [TestCase("t := new([2]uint32)\nt[0] = 1", true)]
  [TestCase("t := int32(n)\nr := &t\n*r = 1", false)]
  [TestCase("m := [2]*uint32{}\nm[0] = nil", true)]
  [TestCase("t := n + n\nr := &t\nt = 2\n*r = 3", false)]
  [TestCase("x.sized[0] = 1", false)]
  [TestCase("t := x.sized\nr := t[:]\nr[0] = 1", false)]
  [TestCase("x.calls[0] = nil", false)]
  [TestCase("x.items[0] = 1", false)]
  [TestCase("reset(x.q)", false)]
  [TestCase("x.q.empty()", false)]
  [TestCase("strange[0] = 1", false)]
  [TestCase("t := &x.other\n(*t)[0] = 1", false)]
  [TestCase("t := new(x.other)\n(*t)[0] = 1", false)]
  [TestCase("t := new(x.sum)\n(*t)[0] = 1", false)]
  [TestCase("t := x.other[1:]\nt[0] = 1", false)]
  [TestCase("t := *x.other\nt[0] = 1", false)]
  [TestCase("x.clash()[0] = 1", false)]
  [TestCase("x.other.Words()[0] = 1", false)]
  [TestCase("t := Words(x.other)\nt[0] = 1", false)]
  [TestCase("t, ok := x.pair()\nn = int32(len(ok))\nt[0] = 1", false)]
  [TestCase("x.pair()[0] = 1", false)]
  [TestCase("switch t := x.any.(type) {\ncase []uint8:\nt[0] = 1\n}", false)]
  [TestCase("func(d []uint32) {\nd[0] = 1\n}(w)", false)]
  public void TheTypeOfASlice_IsThatOfItsDeclaration(string between, bool isPart)
    => Assert.That(IsPart($"x := slice0(a, 0, n)\n{between.Replace("x.", "p2.", StringComparison.Ordinal)}\nreturn b[:x[0]]", _origins + "var p2 *X = nil\n\n"), Is.EqualTo(isPart));

  /// <summary>A pointer to a new slice is held like the slice.</summary>
  [TestCase("x := new(slice0(a, 0, n))\nreturn b[:(*x)[0]]", true)]
  [TestCase("x := new(slice0(a, 0, n))\nreturn b[:sum(*x)]", true)]
  [TestCase("x := new(slice0(a, 0, n))\ny := total(x)\nreturn b[:y]", true)]
  [TestCase("x := new(slice0(a, 0, n))\na[0] = 1\nreturn b[:(*x)[0]]", false)]
  [TestCase("x := new(slice0(a, 0, n))\n(*x)[0] = 1\nreturn b", false)]
  [TestCase("x := new(slice0(a, 0, n))\n*x = append(*x, 1)\nreturn b", false)]
  [TestCase("x := new(slice0(a, 0, n))\ns.held = x\nreturn b", false)]
  [TestCase("x := new(slice0(a, 0, n))\nreturn *x", false)]
  [TestCase("new := pick(n)\nx := new(slice0(a, 0, n))\nreturn b[:(*x)[0]]", false)]
  [TestCase("x := slice0(a, 0, n)\nempty(new(slice0(b, 0, 2)))\nreturn b[:x[0]]", null)]
  [TestCase("x := slice0(a, 0, n)\nempty(new([]uint8))\nreturn b[:x[0]]", true)]
  [TestCase("x := slice0(a, 0, n)\nempty(nil)\nreturn b[:x[0]]", true)]
  [TestCase("x := slice0(a, 0, n)\nempty(new(b))\nreturn b[:x[0]]", false)]
  public void ANewPointer_LeadsToMemoryOfItsOwn(string body, bool? isPart) {
    const string More = "func total(a *[]uint8) int32 {\nreturn sum(*a)\n}\n\nfunc empty(a *[]uint8) {\nif a != nil {\n(*a)[0] = 0\n}\n}\n\n";
    if (isPart is { } expected)
      Assert.That(IsPart(body, More), Is.EqualTo(expected));
    else
      Assert.That(Body(body, More), Does.StartWith("x := part0(a, 0, n)\nempty(new(slice0(b, 0, 2)))"));
  }

  /// <summary>A package where an array of bytes, one of words and an element are sliced or pointed to.</summary>
  private static bool IsPartOfShared(string between) => IsPart($"x := slice0(a, 0, n)\n{between}\nreturn b[:x[0]]", _state.ReplaceLineEndings("\n") + "type Z struct {\nstate [4]uint8\nkeys [4]uint32\nbuffer []uint8\nlow *uint8\nhigh *uint32\n}\n\nvar row Row\n\nfunc all(z *Z, d []uint8) *uint8 {\nz.buffer = z.state[:]\ns := z.keys[:]\ns = s[1:]\nr := row[:]\nreturn &d[len(s)+len(r)]\n}\n\n");

  [TestCase("z.keys = [4]uint32{1}")]
  [TestCase("z.buffer = b")]
  [TestCase("words = w")]
  [TestCase("*z.high = 1")]
  [TestCase("masks = [2]uint32{3, 4}")]
  [TestCase("text := \"ab\"\ntext = text[1:] + text\nn = int32(len(text))")]
  [TestCase("m := [2]uint32{1, 2}\nt := m[:]\nm = [2]uint32{3, 4}\nn = int32(t[0])")]
  public void APlaceWithoutBytes_ChangesNoPart(string between) => Assert.That(IsPartOfShared(between), Is.True);

  [TestCase("z.state = [4]uint8{1}")]
  [TestCase("row = Row{1}")]
  [TestCase("*z.low = 1")]
  [TestCase("*z.other = 1")]
  [TestCase("*s = W{}")]
  [TestCase("m := [2]byte{1, 2}\nt := m[:]\nm = [2]byte{3, 4}\nn = int32(t[0])")]
  [TestCase("s.count = 1")]
  public void APlaceWithBytes_NeedsTheCopy(string between) => Assert.That(IsPartOfShared(between), Is.False);

  [TestCase("m := [2]uint8{1, 2}\nm[0] = 3\nn = int32(m[0])", true)]
  [TestCase("var m [2]uint8\nm[0]++\nn = int32(m[0])", true)]
  [TestCase("var m [2][2]uint8\nm[0][1] = 3\nn = int32(m[0][1])", true)]
  [TestCase("n = int32(turned([4]uint8{1})[0])", true)]
  [TestCase("s.blocks[0][1] = 3", false)]
  public void AnArrayOfTheFunction_IsWrittenForItself(string between, bool isPart) => Assert.That(IsPart($"x := slice0(a, 0, n)\n{between}\nreturn b[:x[0]]", _arrays), Is.EqualTo(isPart));

  /// <summary>The part is of a field that may be the array by now.</summary>
  [TestCase("m := [2]uint8{1, 2}", "m[0] = 3", true)]
  [TestCase("m := [2]uint8{1, 2}\ns.octets = m[:]", "m[0] = 3", false)]
  [TestCase("m := [2]uint8{1, 2}\nt := &m\ns.array = t", "m[0] = 3", false)]
  [TestCase("m := [2]uint8{1, 2}\ns.first = &m[0]", "m[0] = 3", false)]
  [TestCase("var m [2][2]uint8\ns.octets = m[1][:]", "m[1][1] = 3", false)]
  [TestCase("m := &[2]uint8{1, 2}\ns.array = m", "m[0] = 3", false)]
  [TestCase("m := Row{1, 2}\nm.keep()", "m[0] = 3", false)]
  [TestCase("var m [2]Row\nm[1].keep()", "m[1][0] = 3", false)]
  [TestCase("rows := [][2]uint8{}\ns.array = &rows[0]", "rows[0][1] = 3", false)]
  public void AnArrayOfTheFunction_IsSharedWhereItIsSliced(string before, string between, bool isPart)
    => Assert.That(IsPart($"{before}\nx := slice0(s.octets, 0, n)\n{between}\nreturn b[:x[0]]", _arrays), Is.EqualTo(isPart));

  [Test]
  public void AFlagThatIsHandedOver_IsNoSliceSomebodyWrites() {
    var more = "func turn(a []uint8, isBack bool) []uint8 {\nif isBack {\na[0] = 1\n}\nreturn a\n}\n\n";
    Assert.That(IsPart("x := slice0(a, 0, n)\nd := make([]uint8, 4)\nturn(d, true)\nreturn b[:x[0]]", more), Is.True);
    Assert.That(IsPart("x := slice0(a, 0, n)\nturn(b, true)\nreturn b[:x[0]]", more), Is.False);
  }

  /// <summary>Elements that are bytes, that have bytes in them, and those nobody knows the type of.</summary>
  [TestCase("s.octets[0] = 1", TestName = "byte is uint8")]
  [TestCase("s.named[0] = 1", TestName = "a named slice of bytes")]
  [TestCase("s.rows[0][0] = 1", TestName = "a row of bytes")]
  [TestCase("s.blocks[0] = Row{1}", TestName = "an element that is an array of bytes")]
  [TestCase("s.blocks[0][1] = 1", TestName = "a byte of such an element")]
  [TestCase("s.pairs[0] = Pair{1}", TestName = "an element that is a struct")]
  [TestCase("s.either[0] = 1", TestName = "a field two structs have with two types")]
  [TestCase("s.other[0] = 1", TestName = "a field nobody declares")]
  [TestCase("t := s.words\nif n > 1 {\nt := s.octets\nt[0] = 1\n}\nt[0] = 2", TestName = "a name two variables have")]
  [TestCase("w := s.octets\nw[0] = 1", TestName = "a parameter hidden by a variable")]
  [TestCase("store(s.octets, 1)", TestName = "a type parameter")]
  [TestCase("s.words, s.octets[0] = w, 1", TestName = "the second place of an assignment")]
  [TestCase("s.words[0] = 1\ns.octets[0] = 1", TestName = "both")]
  [TestCase("t := s.any.([]uint8)\nt[0] = 1", TestName = "an asserted slice of bytes")]
  [TestCase("t, ok := s.any.([]uint32)\n_ = ok\nt[0] = 1", TestName = "a value of two")]
  [TestCase("rand.Read(s.octets)", TestName = "the library writes bytes")]
  [TestCase("json.Unmarshal(s.other, s)", TestName = "the library writes what a pointer leads to")]
  [TestCase("json.Unmarshal(s.other, &s.rows)", TestName = "the library writes the rows of rows")]
  [TestCase("s.sum.FillBytes(s.octets)", TestName = "a number writes bytes")]
  [TestCase("for _, row := range s.rows {\nrow[0] = 1\n}", TestName = "the rows of a loop")]
  [TestCase("t := s.words\nif n > 1 {\nt := t[1:]\nt[0] = 1\n}", TestName = "a name made of one like it")]
  public void AStoreThatMayBeAByte_NeedsTheCopy(string between) => Assert.That(IsPartBeside(between), Is.False);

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
