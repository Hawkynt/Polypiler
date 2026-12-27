using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Lazy sequences in Go (#3686): iterators, loops over them from Go 1.23 and below, generator objects that are kept,
/// and what is known behind a <c>yield</c>. <c>be-go-sequences.feature</c> compares what the packages compute with .NET and node.
/// </summary>
[TestFixture]
public sealed class SequenceTests {

  private const string Types = "public struct P { public int A; public int B; } public sealed class N { public int V; public int[] A; public List<int> L = new(); public N Next; } ";

  private static IrModule Module(string members)
    => PrototypeFixture.Import("Source.cs", $"using System; using System.Collections.Generic; {Types}public static class Source {{ static int _state; static IEnumerable<int> Up(int n) {{ yield return n; }} {members} }}");

  private static string BodyOf(string text, string name = "F") => text.Split($"func {name}(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  /// <summary>The Go of the body of a C# iterator method of a number, in its literal.</summary>
  private static string Iterator(string body, string parameters = "int n", string element = "int")
    => BodyOf(Emit(Module($"public static IEnumerable<{element}> F({parameters}) {{ {body} }}"))).Split("{\n", 2)[1].Split("\n\t}")[^2];

  /// <summary>The Go of the body of a C# method of a number.</summary>
  private static string Body(string body, string profile, string result = "int")
    => BodyOf(Emit(Module($"public static {result} F(int n) {{ {body} }}"), profile));

  // Rows 1 and 2: the iterator, its last value and any other.
  [TestCase("yield return n;", "\t\tyield(n)", TestName = "Go iterator: one value")]
  [TestCase("yield return 1; yield return n;", "\t\tif !yield(1) {\n\t\t\treturn\n\t\t}\n\t\tyield(n)", TestName = "Go iterator: two values")]
  [TestCase("for (int i = 0; i < n; ++i) yield return i;", "\t\tfor i := int32(0); i < n; i++ {\n\t\t\tif !yield(i) {\n\t\t\t\treturn\n\t\t\t}\n\t\t}", TestName = "Go iterator: a loop")]
  [TestCase("if (n > 1) yield break; yield return n;", "\t\tif n > 1 {\n\t\t\treturn\n\t\t}\n\t\tyield(n)", TestName = "Go iterator: an early end")]
  [TestCase("yield return n; yield break;", "\t\tif !yield(n) {\n\t\t\treturn\n\t\t}", TestName = "Go iterator: an end that is the end")]
  // Row 6: another sequence.
  [TestCase("foreach (var v in Up(n)) yield return v;", "\t\tup(n)(yield)", TestName = "Go iterator: another one last")]
  [TestCase("foreach (var v in Up(n)) yield return v; yield return 1;", "\t\tfor v := range up(n) {\n\t\t\tif !yield(v) {\n\t\t\t\treturn\n\t\t\t}\n\t\t}\n\t\tyield(1)", TestName = "Go iterator: another one first")]
  // Row 4: a finally block around a value.
  [TestCase("try { yield return n; } finally { _state = 1; }", "\t\tdefer func() {\n\t\t\tstate = 1\n\t\t}()\n\t\tif !yield(n) {\n\t\t\treturn\n\t\t}", TestName = "Go iterator: a finally at the end")]
  [TestCase("try { yield return n; } finally { _state = 1; } yield return 2;", "\t\tvar returned bool\n\t\tfunc() {\n\t\t\tdefer func() {\n\t\t\t\tstate = 1\n\t\t\t}()\n\t\t\tif !yield(n) {\n\t\t\t\treturned = true\n\t\t\t\treturn\n\t\t\t}\n\t\t}()\n\t\tif returned {\n\t\t\treturn\n\t\t}\n\t\tyield(2)", TestName = "Go iterator: a finally before a value")]
  // Row 5: parameters.
  [TestCase("while (n > 0) yield return n--;", "\t\tn := n\n\t\tfor n > 0 {\n", TestName = "Go iterator: a parameter that is stepped")]
  [TestCase("n = n * 2; yield return n;", "\t\tn := n\n\t\tn *= 2\n", TestName = "Go iterator: a parameter that is assigned")]
  [TestCase("Action f = () => { n = 3; }; f(); yield return n;", "\t\tn := n\n", TestName = "Go iterator: a parameter a closure assigns")]
  public void AnIterator_ReturnsALiteral(string body, string form) => Assert.That(Iterator(body), Does.StartWith(form));

  [TestCase("p.A = 3; yield return p.A;", "\t\tp := p\n", TestName = "Go iterator: a struct whose field is assigned")]
  [TestCase("p.A++; yield return p.A;", "\t\tp := p\n", TestName = "Go iterator: a struct whose field is stepped")]
  [TestCase("yield return p.A + p.B;", "\t\tyield(p.A + p.B)", TestName = "Go iterator: a struct that is read")]
  [TestCase("var q = new P(); q.A = p.A; yield return q.A;", "\t\tq := P{}\n", TestName = "Go iterator: another struct whose field is assigned")]
  public void AStructParameter_IsCopiedWhereItIsWritten(string body, string form) => Assert.That(Iterator(body, "P p"), Does.StartWith(form));

  [TestCase("go1.22", "func F(n int32) func(yield func(int32) bool) {\n\treturn func(yield func(int32) bool) {\n", TestName = "Go iterator: its type below 1.23")]
  [TestCase("go1.23", "import \"iter\"\n\nfunc F(n int32) iter.Seq[int32] {\n\treturn func(yield func(int32) bool) {\n", TestName = "Go iterator: its type from 1.23 on")]
  public void AnIterator_HasTheTypeOfTheProfile(string profile, string form)
    => Assert.That(Emit(PrototypeFixture.Import("S.cs", "using System.Collections.Generic; public static class S { public static IEnumerable<int> F(int n) { yield return n; } }"), profile), Does.Contain(form));

  // Rows 1 and 3 from Go 1.23 on.
  [TestCase("int s = 0; foreach (var v in Up(n)) s += v; return s;", "\tfor v := range up(n) {\n\t\ts += v\n\t}\n", TestName = "Go sequence loop: range")]
  [TestCase("int s = 0; foreach (var v in Up(n)) s++; return s;", "\tfor range up(n) {\n\t\ts++\n\t}\n", TestName = "Go sequence loop: an element nothing reads")]
  [TestCase("foreach (var v in Up(n)) { if (v == 1) continue; if (v == 2) break; if (v == 3) return v; n += v; } return n;",
    "\t\tif v == 1 {\n\t\t\tcontinue\n\t\t}\n\t\tif v == 2 {\n\t\t\tbreak\n\t\t}\n\t\tif v == 3 {\n\t\t\treturn v\n\t\t}\n", TestName = "Go sequence loop: every way out")]
  [TestCase("IEnumerable<int> a = new[] { n, 2 }; int s = 0; foreach (var v in a) s += v; return s;", "\ta := slices.Values([]int32{n, 2})\n", TestName = "Go sequence: the elements of an array")]
  public void ALoop_IsARange(string body, string form) => Assert.That(Body(body, "go1.23"), Does.Contain(form));

  // Rows 1 and 3 below.
  [TestCase("int s = 0; foreach (var v in Up(n)) s += v; return s;", "\tup(n)(func(v int32) bool {\n\t\ts += v\n\t\treturn true\n\t})\n\treturn s", TestName = "Go sequence loop below 1.23: the end")]
  [TestCase("int s = 0; foreach (var v in Up(n)) s++; return s;", "\tup(n)(func(_ int32) bool {\n", TestName = "Go sequence loop below 1.23: an element nothing reads")]
  [TestCase("int s = 0; foreach (var v in Up(n)) { if (v == 1) continue; if (v == 2) break; s += v; } return s;", "\tup(n)(func(v int32) bool {\n\t\tif v == 1 {\n\t\t\treturn true\n\t\t}\n\t\tif v == 2 {\n\t\t\treturn false\n\t\t}\n\t\ts += v\n\t\treturn true\n\t})\n", TestName = "Go sequence loop below 1.23: break and continue")]
  [TestCase("foreach (var v in Up(n)) { if (v == 1) break; return v; } return 0;", "\tvar result int32\n\tvar returned bool\n\tup(n)(func(v int32) bool {\n\t\tif v == 1 {\n\t\t\treturn false\n\t\t}\n\t\tresult = v\n\t\treturned = true\n\t\treturn false\n\t})\n\tif returned {\n\t\treturn result\n\t}\n\treturn 0", TestName = "Go sequence loop below 1.23: return")]
  [TestCase("foreach (var v in Up(n)) { while (true) { if (v == n) break; n++; } } return n;", "\t\t\tif v == n {\n\t\t\t\tbreak\n\t\t\t}\n", TestName = "Go sequence loop below 1.23: a loop inside")]
  [TestCase("foreach (var v in Up(n)) foreach (var w in Up(v)) if (w == 1) return w; return n;", "\t\tif returned2 {\n\t\t\treturned = true\n\t\t\treturn false\n\t\t}\n\t\treturn true\n\t})\n\tif returned {\n\t\treturn result\n\t}\n", TestName = "Go sequence loop below 1.23: return out of two")]
  [TestCase("IEnumerable<int> a = new[] { n, 2 }; int s = 0; foreach (var v in a) s += v; return s;", "\ta := plyValues([]int32{n, 2})\n", TestName = "Go sequence below 1.23: the elements of an array")]
  public void ALoopBelow_IsACall(string body, string form) => Assert.That(Body(body, "go1.22"), Does.Contain(form));

  [Test]
  public void ALoopWithoutAResult_IsLeftByItsFlag()
    => Assert.That(Body("foreach (var v in Up(n)) { if (v == 1) return; _state = 1; } _state = 2;", "go1.18", "void"), Does.Contain("\tif returned {\n\t\treturn\n\t}\n").And.Not.Contain("result"));

  private static readonly IrLocal _v = L("v", IrType.I32);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  /// <summary>A loop over an array as a sequence is one over the array; a closure keeps the element of its pass.</summary>
  [TestCase("go1.18", "\tfor _, v := range a {\n\t\tv := v\n\t\tg = func() int32 {\n")]
  [TestCase("go1.22", "\tfor _, v := range a {\n\t\tg = func() int32 {\n")]
  public void AnArray_IsRangedOver(string profile, string form) {
    var type = IrType.Function(IrType.I32);
    var g = L("g", type);
    var closure = new IrLambda(type, [_v], [], [], Block(new IrReturn(R(_v))));
    var loop = new IrForEachSequence(_v, new IrArraySequence(R(_a)), Block(new IrAssign(g, closure)));
    Assert.That(Emit(new("M", [Function("f", type, [_a, g], loop, new IrReturn(R(g)))]), profile), Does.Contain(form));
  }

  [Test]
  public void AnArrayWhoseElementsNothingReads_IsCounted() {
    var n = L("n", IrType.I32);
    var loop = new IrForEachSequence(_v, new IrArraySequence(R(_a)), Block(new IrAssign(n, Bin(IrBinaryOp.Add, R(n), I(2)))));
    Assert.That(Emit(new("M", [Function("f", IrType.I32, [_a, n], loop, new IrReturn(R(n)))])), Does.Contain("\tfor range a {\n\t\tn += 2\n\t}\n"));
  }

  /// <summary>The elements of an array are yielded one by one, last or not.</summary>
  [Test]
  public void AnArrayInAnIterator_IsALoop() {
    var function = Function("f", IrType.Sequence(IrType.I32, true), [_a], new IrYieldFrom(new IrArraySequence(R(_a))));
    Assert.That(Emit(new("M", [function])), Does.Contain("\t\tfor _, v := range a {\n\t\t\tif !yield(v) {\n\t\t\t\treturn\n\t\t\t}\n\t\t}\n"));
  }

  private static IrModule Script(string source) => JavaScriptFrontend.Import("module.mjs", "function* up(n) { for (let i = 0; i < n; i++) yield i; } " + source).Module!;

  // Row 7.
  [Test]
  public void AGeneratorLoopedOverInPlace_KeepsNoState([Values("go1.18", "go1.27")] string profile) {
    var text = Emit(Script("export function f() { let s = 0; for (const v of up(3)) s += v; return s; } export function* g() { yield* up(2); yield* up(3); }"), profile);
    Assert.That(text, Does.Not.Contain("plySinglePass"));
    Assert.That(text, Does.Contain("up(3)(yield)"));
  }

  [Test]
  public void AGeneratorObjectThatIsKept_IsOneEnumeration() {
    var text = Emit(Script("export function f() { const g = up(3); let s = 0; for (const v of g) { s += v; break; } for (const v of g) s += v; return s; }"));
    Assert.That(text, Does.Contain("g := plySinglePass(up(3))\n").And.Contain("next, stop = iter.Pull(s)"));
  }

  [Test]
  public void AGeneratorObjectThatIsKept_IsRefusedBelow() {
    var module = Script("export function f() { const g = up(3); let s = 0; for (const v of g) { s += v; break; } for (const v of g) s += v; return s; }");
    Assert.That(GoEmitter.Check(module, GoProfile.Parse("go1.22")).Select(problem => problem.ToString()), Has.One.Items.And.All.Contain("PLY2151").And.All.Contain("a generator object that is kept or passed on"));
  }

  // Row 8: a checked loop that waits at a yield.
  [TestCase("foreach (var x in F(l)) s += x;", null, TestName = "Go list in an iterator: a consumer that reads")]
  [TestCase("foreach (var x in F(l)) l.Add(x);", "a checked loop over a list<i32>", TestName = "Go list in an iterator: a consumer that appends")]
  [TestCase("foreach (var x in F(l)) l[0] = x;", "a checked loop over a list<i32>", TestName = "Go list in an iterator: a consumer that writes an element")]
  [TestCase("foreach (var x in F(l)) Grow(l);", "a checked loop over a list<i32>", TestName = "Go list in an iterator: a consumer that calls what appends")]
  [TestCase("Grow(l); foreach (var x in F(l)) s += x;", null, TestName = "Go list in an iterator: an append before the loop")]
  [TestCase("foreach (var x in F(l)) { var m = new List<int>(); m.Add(x); s += m.Count; }", null, TestName = "Go list in an iterator: a consumer with a list of its own")]
  [TestCase("foreach (var x in G(F(l))) s += x;", null, TestName = "Go list in an iterator: another iterator between")]
  [TestCase("foreach (var x in F(l)) foreach (var y in H(l)) s += y;", "a checked loop over a list<i32>", TestName = "Go list in an iterator: another iterator that appends")]
  [TestCase("foreach (var x in F(l)) d(x);", "a checked loop over a list<i32>", TestName = "Go list in an iterator: a consumer that calls a function value")]
  public void ACheckedLoopThatYields_IsRefusedWhereAConsumerMayChangeTheList(string body, string? refusal) {
    var iterators = "public static IEnumerable<int> F(List<int> l) { foreach (var x in l) yield return x; } static IEnumerable<int> G(IEnumerable<int> s) { foreach (var v in s) yield return v + 1; } "
      + (body.Contains("H(", StringComparison.Ordinal) ? "static IEnumerable<int> H(List<int> l) { l.Add(1); yield return 1; } " : "");
    var problems = GoEmitter.Check(Module($"{iterators} static void Grow(List<int> l) {{ l.Add(1); }} public static int Use(List<int> l, Action<int> d) {{ int s = 0; {body} return s; }}"), GoProfile.Default).Select(problem => problem.ToString()).ToList();
    Assert.That(problems, refusal is null ? Is.Empty : Has.One.Items.And.All.Contain("PLY2160").And.All.Contain(refusal));
  }

  // Row 9: what was known in front of a yield is asked again behind it.
  [Test]
  public void ATestForNull_DoesNotOutlastAYield() {
    var text = Emit(Module("public static IEnumerable<int> F(N n) { if (n.A == null) yield break; yield return n.A.Length; yield return n.A.Length; } public static void Clear(N n) { n.A = null; }"));
    Assert.That(text.Split("plyNotNil").Length - 1, Is.EqualTo(Emit(Module("public static int F(N n) { if (n.A == null) return 0; Clear(n); return n.A.Length; } public static void Clear(N n) { n.A = null; }")).Split("plyNotNil").Length - 1).And.GreaterThan(0), text);
  }

  [Test]
  public void ALoopOverAField_ReadsItAgainBehindAYield()
    => Assert.That(Iterator("for (int i = 0; i < n.L.Count; ++i) yield return n.L[i];", "N n"), Does.Contain("for i := int32(0); i < int32(len(*n.L)); i++ {"));

  /// <summary>The consumer may write an element between two values.</summary>
  [Test]
  public void AnElement_IsReadAgainBehindAYield()
    => Assert.That(Iterator("for (int i = 0; i < a.Length; ++i) { yield return a[i]; yield return a[i] * 2; }", "int[] a"), Does.Contain("if !yield(a[i]) {").And.Contain("if !yield(a[i] * 2) {"));

  /// <summary>A string that may be <c>null</c> has no place in a sequence of Go strings, as in a list.</summary>
  [Test]
  public void ANull_IsNoValueOfASequenceOfStrings() {
    var problems = GoEmitter.Check(new("M", [Function("f", IrType.Sequence(IrType.String, true), [], new IrYield(new IrNull(IrType.String)))]), GoProfile.Default);
    Assert.That(problems.Select(problem => problem.ToString()), Has.Some.Contains("a string that may be null where Go holds a string"));
  }

  [Test]
  public void AnArrayOfStringsThatMayBeNull_IsNoSequenceOfStrings() {
    var module = Script("export function* f(n) { const list = ['a', 'b']; if (n > 1) list[0] = null; yield* list; }");
    Assert.That(GoEmitter.Check(module, GoProfile.Default).Select(problem => problem.ToString()), Has.Some.Contains("a string that may be null where Go holds a string"));
  }

  [TestCase("go1.18")]
  [TestCase("go1.23")]
  [TestCase("go1.27")]
  public void TheSources_AreAccepted(string profile) {
    foreach (var module in new[] { SequenceFixtures.Imported(), PrototypeFixture.Import("Lazy.cs", GoSequenceCases.Source), PrototypeFixture.Import("Lists.cs", GoSequenceCases.ListSource) })
      Assert.That(GoFixtures.Translate(module, GoProfile.Parse(profile)).Problems, Is.Empty);
  }

}
