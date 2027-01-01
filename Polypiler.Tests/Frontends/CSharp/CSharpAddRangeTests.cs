using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>AddRange</c> of a list (#3051): what the imported module appends, in which order it evaluates what
/// it appends, and that it appends nothing where that throws, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpAddRangeTests {

  /// <summary>Holds the list, the source and the count of calls after <c>G</c> against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    {{(body.Contains("Select") ? "using System.Linq;" : "")}}
    {{(body.Contains("More") ? "public class Box { } public sealed class More : Box { }" : "public sealed class Box { public int[] V; public List<int> L = new List<int>(); public Box(int[] v) { V = v; } public void Put(int[] s) => L.AddRange(s); }")}}
    public static class Snippet {
      static readonly int[] Table = { 7, 8, 9 };
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static int[] Made(int[] a) { _calls = _calls * 10 + 2; return a; }
      static List<int> Same(List<int> l) { _calls = _calls * 10 + 3; return l; }
      static int Throws(int n) { if (n > 1) throw new InvalidOperationException("no"); return n; }
      static int Step(int[] a, List<int> l, ref int p) { l.AddRange([a[p++], p, a[p++]]); return p; }
      static int G(int[] a, List<int> l, int n) { {{body}}{{(body.Contains("return") ? "" : " return 1;")}} }
      public static string F(int n) { _calls = 0; var a = new int[] { 1, 2, 3 }; var l = new List<int> { 5 }; int r; try { r = G(a, l, n); } catch (Exception) { r = -1; } var s = r + " " + _calls; foreach (var x in l) s += " " + x; foreach (var x in a) s += " " + x; return s; }
    }
    """;

  /// <summary>Test design 1 and 2: each kind of source, empty ones among them.</summary>
  [TestCase("l.AddRange(a);"), TestCase("(l).AddRange((a));"), TestCase("l.AddRange(Table);"), TestCase("var b = new Box(a); l.AddRange(b.V); b.Put(a); l.AddRange(b.L); return b.L.Count;")]
  [TestCase("l.AddRange(Made(a));"), TestCase("l.AddRange(new int[n]);"), TestCase("var m = new List<int>(); l.AddRange(m); m.Add(n); l.AddRange(m); m.Add(4); l.AddRange(m); return m.Count;")]
  [TestCase("Span<int> v = a; l.AddRange(v); v[0] = 9; return l[1];"), TestCase("ReadOnlySpan<int> v = a; l.AddRange(v); l.AddRange(v[1..]); l.AddRange(v.Slice(n, 1));")]
  public void Range_IsThatOfDotNet(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 2: a slice that ends at the end of its array, and one that ends behind it.</summary>
  [TestCase("l.AddRange(a.AsSpan(0, n));"), TestCase("l.AddRange(a.AsSpan(n).ToArray());"), TestCase("l.AddRange(a[1..n]);"), TestCase("l.AddRange(a[..n]);"), TestCase("ReadOnlySpan<int> v = a; l.AddRange(v.Slice(1, n).ToArray());")]
  public void Slice_IsAppendedWholeOrNotAtAll(string body) => AgreesWithDotNet(body, 0, 1, 2, 3, 4);

  /// <summary>Test design 3: each element type.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsAppended(string type)
    => AgreesWithDotNet($"var x = new {type}[] {{ 1, 100 }}; var m = new List<{type}>(); m.AddRange(x); m.AddRange([({type})n, 3]); m.AddRange(m); return (int)(m[1] * 1000 + m[2] * 7 + m[6]) + m.Count;", 0, 1, 2);

  /// <summary>Test design 3: texts, characters and truth values.</summary>
  [TestCase("var m = new List<string>(); m.AddRange(new string[] { \"ab\", \"c\" }); m.AddRange([\"d\", m[0]]); return m[0].Length * 100 + m[3].Length * 10 + m.Count;")]
  [TestCase("var m = new List<char>(); m.AddRange(new char[] { 'x', (char)(n + 65) }); return m[1];"), TestCase("var m = new List<bool>(); m.AddRange(new bool[] { true, n > 1 }); return m[1] ? 2 : 1;")]
  public void OtherElements_AreAppended(string body) => AgreesWithDotNet(body, 0, 2);

  /// <summary>Test design 4: a list appended to itself is doubled.</summary>
  [TestCase("l.AddRange(l); l.AddRange(l);"), TestCase("l.Add(n); l.AddRange(l.ToArray());"), TestCase("l.Add(n); l.AddRange(Same(l));"), TestCase("var m = l; m.Add(n); l.AddRange(m); return m.Count;")]
  public void Itself_IsDoubled(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 5: elements written out are all evaluated, once and in order, before the first is appended.</summary>
  [TestCase("l.AddRange([]);"), TestCase("l.AddRange([1, 2, 3]);"), TestCase("l.AddRange([n]);"), TestCase("l.AddRange([a[n]]);"), TestCase("l.AddRange([4, a[n], a[n + 1]]);"), TestCase("l.AddRange([a[n], 4, n + 1]);")]
  [TestCase("l.AddRange([l.Count, l.Count, n]);"), TestCase("l.AddRange(new int[] { n, l.Count, Throws(n) });"), TestCase("l.AddRange(new[] { N(n), N(4) });"), TestCase("l.AddRange([n, n++, n, ++n]); return n;")]
  [TestCase("l.AddRange([_calls, N(3), _calls]);"), TestCase("return Step(a, l, ref n) * 10 + n;"), TestCase("l.AddRange(new int[3] { n, -n, ~n });"), TestCase("l.AddRange([n, (n = 4), n]); return n;")]
  public void ElementsWrittenOut_AreEvaluatedFirst(string body) => AgreesWithDotNet(body, 0, 1, 2, 3);

  /// <summary>Test design 5: the list is evaluated before the source.</summary>
  [TestCase("Same(l).AddRange(Made(a));"), TestCase("var m = l; m.AddRange((m = new List<int>(a)).ToArray()); return m.Count;"), TestCase("Same(l).AddRange([N(n), Throws(n)]);"), TestCase("Same(l).AddRange([]);"), TestCase("var m = l; m.AddRange([(m = new List<int>()).Count, n]); return m.Count;")]
  public void List_ComesBeforeTheSource(string body) => AgreesWithDotNet(body, 0, 2);

  /// <summary>Test design 6: only a source with elements is a change to a loop over the list.</summary>
  [Test]
  public void InsideALoopOverTheList_AnEmptySourceIsNoChange() => AgreesWithDotNet("foreach (var x in l) l.AddRange(new int[n]);", 0, 1);

  /// <summary>Test design 7: a source that is null appends nothing.</summary>
  [Test]
  public void NullSource_Throws() => AgreesWithDotNet("var b = new Box(null); l.AddRange(b.V);", 0);

  /// <summary>Test design 1: neither a copy made only to be appended nor an array around elements written out is made.</summary>
  [TestCase("l.AddRange(a.AsSpan(1).ToArray());"), TestCase("l.AddRange(a[1..n]);"), TestCase("l.AddRange(l.ToArray());"), TestCase("l.AddRange(new int[] { n, 2 });")]
  public void Copy_IsNotMade(string body) {
    var function = AgreesWithDotNet(body, 2).Functions.Single(function => function.Name == "G");
    Assert.That(IrTree.Nodes(function.Body).Where(node => node.Type.IsArray), Has.All.Matches<IrExpr>(node => node is IrLocalRef));
  }

  /// <summary>Test design 1: where C# before version 13 allows no variable of a span type, in an <c>async</c> method and in an iterator, the copy is made.</summary>
  [TestCase("static async Task<int> F(int[] a) { var l = new List<int>(); l.AddRange(a[1..3]); var k = await G(2); return l.Count + k; }", false)]
  [TestCase("static async Task<int> F(int[] a) { var l = new List<int>(); l.AddRange(a.AsSpan(1)); var k = await G(2); return l.Count + k; }", false)]
  [TestCase("static int F(int[] a) { var l = new List<int>(); void H() { l.AddRange(a[1..3]); } H(); return l.Count; }", true)]
  [TestCase("static IEnumerable<int> F(int[] a) { var l = new List<int>(); l.AddRange(a[1..3]); yield return l.Count; }", false)]
  [TestCase("static async Task<int> F(int[] a) { Action<List<int>> f = l => l.AddRange(a[1..3]); var m = new List<int>(); f(m); return m.Count + await G(2); }", true)]
  [TestCase("static int F(int[] a) { var l = new List<int>(); l.AddRange(a[1..3]); return l.Count; }", true)]
  public void AsyncMethodAndIterator_HoldNoSpan(string function, bool isView) {
    var module = PrototypeFixture.Import("Snippet.cs", $$"""
      using System; using System.Collections.Generic; using System.Threading.Tasks;
      public static class Snippet { {{(function.Contains("await") ? "static async Task<int> G(int n) { return n; }" : "")}} public {{function}} }
      """);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var nodes = IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == "F").Body);
    Assert.That(nodes.Any(node => node is IrLocalRef { Type.IsView: true }), Is.EqualTo(isView));
  }

  /// <summary>Test design 1: the C# written back compiles and appends the same.</summary>
  [TestCase("l.AddRange(Made(a)); l.AddRange(l);"), TestCase("l.AddRange(a.AsSpan(1).ToArray()); l.AddRange([a[0], l.Count]);")]
  public void WrittenBack_AppendsTheSame(string body) {
    var module = AgreesWithDotNet(body, 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [2]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 8: what stays refused.</summary>
  [TestCase("l.AddRange(a.Select(x => x + 1));", "List<int>.AddRange of IEnumerable<int>"), TestCase("new List<char>().AddRange(\"ab\");", "List<char>.AddRange of string"), TestCase("l.AddRange(new HashSet<int>());", "List<int>.AddRange of HashSet<int>")]
  [TestCase("new List<object>().AddRange(new string[1]);", "object"), TestCase("l.AddRange([.. a, 1]);", "a spread in a collection expression"), TestCase("l.AddRange(collection: a);", "List<int>.AddRange"), TestCase("l.AddRange(1, 2);", "List<int>.AddRange")]
  [TestCase("l.AddRange(3);", "List<int>.AddRange of int"), TestCase("l.InsertRange(0, a);", "List<int>.InsertRange")]
  [TestCase("new List<Box>().AddRange(new More[] { new More() });", "List<Box>.AddRange of More[]"), TestCase("new List<Box>().AddRange(new More[1]);", "new More[1], an array of objects without its elements"), TestCase("l.AddRange(null);", "")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
