using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Lists and sets created from another collection, <c>new List&lt;T&gt;(source)</c> and
/// <c>new HashSet&lt;T&gt;(source)</c> (#3290), against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpCollectionCopyTests {

  /// <summary>Holds what <c>G</c> returns, its calls and what is left of its arguments against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public class Base { public int N; }
    public sealed class Derived : Base { }
    public sealed class Box {
      public int[] V; public List<int> L = new List<int>(); public HashSet<int> H = new(Snippet.Table);
      public Box(int[] v) { V = v; L = new List<int>(v); L = new(L) { 4 }; }
      public List<int> Flushed(int n) { var r = new List<int>(this.L); r.Add(n); return r; }
    }
    public static class Snippet {
      public static readonly int[] Table = { 7, 8, 7 };
      public static readonly string[] Names = { "x", "y", "x" };
      static readonly byte[] Bytes = { 200, 1, 200 };
      static readonly string[] Words = { "u", "v", "u" };
      static int _calls;
      static List<int> Same(List<int> l, int n) { _calls = _calls * 10 + 3; if (n > 1) throw new InvalidOperationException("no"); return l; }
      static int N(int n) { _calls = _calls * 10 + 4; return n; }
      static string Text(IEnumerable<int> s) { var t = ""; foreach (var x in s) t += " " + x; return t; }
      static string Of(List<int> l) { var t = ""; foreach (var x in l) t += " " + x; return t; }
      static string Of(HashSet<int> h) { var t = ""; foreach (var x in h) t += " " + x; return t; }
      static List<int> Arrow(List<int> l) => new List<int>(l);
      static HashSet<int> ArrowSet(List<int> l) => new HashSet<int>(l);
      static int[] Made(int n) => new int[n];
      static int Walked(ref int p) { var s = 0; foreach (var x in Made(p++)) ++s; foreach (var x in new HashSet<int>(Made(p++))) s += 7; return s * 10 + p; }
      static IEnumerable<int> Yielded(List<int> l) { var h = new HashSet<int>(l); foreach (var x in h) yield return x; yield return h.Count; }
      static string G(int[] a, List<int> l, HashSet<int> h, Dictionary<int, int> d, int n) { {{body}} }
      public static string F(int n) {
        _calls = 0; var a = new int[] { 3, 1, 3, 2 }; var l = new List<int> { 5, 6, 5 }; var h = new HashSet<int> { 9, 4 }; var d = new Dictionary<int, int> { { 2, 20 }, { 1, 20 } }; var s = "";
        try { s = G(a, l, h, d, n); } catch (Exception) { s = "-"; }
        s += " " + _calls + ":" + Of(l) + Of(h) + " " + d.Count; foreach (var x in a) s += " " + x; return s;
      }
    }
    """;

  /// <summary>Test design 1: a list of each kind of source.</summary>
  [TestCase("var m = new List<int>(l); m.Add(n); return Of(m);"), TestCase("var m = new List<int>(a); m.Add(n); return Of(m);"), TestCase("var m = new List<int>(Table); m.Add(n); return Of(m);")]
  [TestCase("var m = new List<int>(h); m.Add(n); return Of(m);"), TestCase("var m = new List<int>(d.Keys); m.Add(n); return Of(m);"), TestCase("var m = new List<int>(d.Values); m.Add(n); return Of(m);")]
  [TestCase("var m = new List<int>(l.Where(x => x != n + 5)); m.Add(n); return Of(m);"), TestCase("var m = new List<int>(a.OrderBy(x => x)); m.Add(n); return Of(m);"), TestCase("return Of(new Box(a).Flushed(n));")]
  public void List_HoldsTheElementsOfTheSource(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 2: a set of each kind of source, each element once, in the order .NET gives.</summary>
  [TestCase("var m = new HashSet<int>(l); m.Add(n); return Of(m);"), TestCase("var m = new HashSet<int>(a); m.Add(n); return Of(m);"), TestCase("var m = new HashSet<int>(Table); m.Add(n); return Of(m);"), TestCase("var m = new HashSet<int>(a[1..]); m.Add(n); return Of(m);")]
  [TestCase("var m = new HashSet<int>(d.Keys); m.Add(n); return Of(m);"), TestCase("var m = new HashSet<int>(d.Values); m.Add(n); return Of(m);"), TestCase("var m = new HashSet<int>(l.Select(x => x / 2)); m.Add(n); return Of(m);")]
  [TestCase("var m = new HashSet<int>(l); m.Remove(5); m.Add(8); m.Add(5); return Of(m);"), TestCase("return Of(new Box(a).H);")]
  public void Set_HoldsEachElementOnce(string body) => AgreesWithDotNet(body, 0, 1, 5);

  /// <summary>Test design 3: each place a value may stand.</summary>
  [TestCase("l = new List<int>(l); l.Add(n); return Of(l);"), TestCase("h = new HashSet<int>(l); return Of(h);"), TestCase("List<int> m = new(h); HashSet<int> k = new(m); return Of(m) + Of(k);"), TestCase("var b = new Box(a); b.L = new List<int>(h); b.H = new HashSet<int>(b.L); return Of(b.L) + Of(b.H);")]
  [TestCase("return Of(new List<int>(l));"), TestCase("return Of(new List<int>(h));"), TestCase("return Of(new HashSet<int>(l)) + n;"), TestCase("return n + Of(new HashSet<int>(a)) + new List<int>(Table).Count;"), TestCase("return n > 0 ? Of(new List<int>(Table)) : \"none\";"), TestCase("var (p, q) = (new HashSet<int>(l), n); return Of(p) + q;"), TestCase("return Of(Arrow(l)) + Of(ArrowSet(l));"), TestCase("return Text(Yielded(l));")]
  [TestCase("var m = new List<int>(l) { n, 1 }; return Of(m);"), TestCase("var m = new List<int>(h) { n, 1 }; return Of(m);"), TestCase("var m = new HashSet<int>(l) { n, 5 }; return Of(m);"), TestCase("h = new HashSet<int>(l) { n, 5 }; return Of(h);"), TestCase("h = new HashSet<int>((h.Count > n ? l : Arrow(l))); return Of(h);")]
  [TestCase("var t = \"\"; foreach (var x in new List<int>(d.Keys)) { d.Remove(x); t += x; } return t;"), TestCase("var t = \"\"; foreach (var x in new List<int>(l)) { l.Add(x); t += x; } return t;"), TestCase("var t = \"\"; foreach (var x in new HashSet<int>(a)) t += x; return t;")]
  [TestCase("if (new HashSet<int>(a).Count > n + 2) return \"more\"; return \"less\";"), TestCase("while (new HashSet<int>(l).Count < 4) l.Add(l.Count + 5); return Of(l);"), TestCase("Func<HashSet<int>> f = () => new HashSet<int>(l); return Of(f());"), TestCase("var t = 0; for (var i = 0; i < 3; ++i) { var m = new HashSet<int>(l) { i }; t += m.Count; } return \"\" + t;")]
  [TestCase("return n > 0 ? Of(new List<int>(l)) : \"none\";"), TestCase("var p = n; return Walked(ref p) + \" \" + p;")]
  public void EveryPlace_TakesTheCopy(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 4: each element type of numbers.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double"), TestCase("char")]
  public void EveryElement_IsCopied(string type)
    => AgreesWithDotNet($"var m = new List<{type}> {{ ({type})1, ({type})n, ({type})100 }}; var k = new List<{type}>(m); var s = new HashSet<{type}>(k); var r = new List<{type}>(s) {{ ({type})2 }}; return \"\" + (int)k[1] + (int)r[^1] + (int)r[^2] + s.Count + r.Count;", 0, 1);

  /// <summary>Test design 4: texts, truth values, objects and arrays.</summary>
  [TestCase("var m = new List<string> { \"ab\", \"c\", \"ab\" }; var k = new List<string>(m) { \"d\" }; var s = new HashSet<string>(k); return k[3] + k.Count + m.Count + s.Count;"), TestCase("var m = new List<bool> { true, n > 0 }; var k = new List<bool>(m); k[0] = false; return \"\" + (m[0] ? 1 : 0) + (k[1] ? 1 : 0);")]
  [TestCase("var m = new List<Box> { new Box(a) }; var k = new List<Box>(m); k[0].L.Add(8); k.Add(k[0]); return Of(m[0].L) + m.Count + k.Count;"), TestCase("var m = new List<int[]> { a }; var k = new List<int[]>(m); k[0][0] = 8; return \"\" + a[0] + k.Count;")]
  [TestCase("var k = new List<string>(Names) { \"z\" }; var s = new HashSet<string>(Names); return k[1] + k[3] + k.Count + s.Count;"), TestCase("var k = new List<string>(new[] { \"a\", \"b\" }); return k[n];"), TestCase("return new List<string>(Names).Count + \"\" + n;"), TestCase("var k = new List<string>(Words) { \"w\" }; var s = new HashSet<string>(Words); return k[2] + k.Count + s.Count;")]
  [TestCase("var e = new Dictionary<string, List<int>> { { \"x\", l } }; var k = new List<List<int>>(e.Values); k[0].Add(1); var t = new List<string>(e.Keys); return t[0] + k.Count;")]
  public void OtherElements_AreCopied(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 5: sources without an element, with one, and with a slot freed.</summary>
  [TestCase("var e = new List<int>(); var m = new List<int>(e); var s = new HashSet<int>(e); s.Add(n); m.Add(n); return Of(m) + Of(s) + e.Count;"), TestCase("return Of(new List<int>(new HashSet<int>())) + n;"), TestCase("return n + Of(new HashSet<int>(new int[n]));"), TestCase("d.Clear(); return Of(new List<int>(d.Keys)) + \".\";")]
  [TestCase("h.Remove(9); h.Add(n); h.Add(7); return Of(new List<int>(h));"), TestCase("d.Remove(2); d[5] = n; d[6] = 7; var k = new List<int>(d.Keys); var v = new List<int>(d.Values); return Of(k) + Of(v);")]
  public void Boundaries_AreThoseOfDotNet(string body) => AgreesWithDotNet(body, 0, 1, 3);

  /// <summary>Test design 6: the source is evaluated once and before the elements behind it, and nothing is assigned where it throws.</summary>
  [TestCase("var m = new List<int>(Same(l, n)) { N(n) }; return Of(m);"), TestCase("var m = new HashSet<int>(Same(l, n)) { N(n) }; return Of(m);"), TestCase("try { l = new List<int>(Same(l, n)); l.Add(1); } catch (InvalidOperationException) { } return Of(l);"), TestCase("try { h = new HashSet<int>(Same(l, n)); } catch (InvalidOperationException) { } return Of(h);")]
  [TestCase("return Of(new HashSet<int>(Same(l, n))) + N(n);"), TestCase("var b = new Box(a); b.V = null; return Of(new List<int>(b.V));"), TestCase("var b = new Box(a); b.V = null; var m = new HashSet<int>(b.V); return Of(m);")]
  public void Source_IsEvaluatedOnce(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 7: neither side sees a change of the other.</summary>
  [TestCase("var m = new List<int>(l); l.Add(1); m[0] = n; return Of(m) + Of(l);"), TestCase("var m = new HashSet<int>(l); l.Clear(); m.Remove(5); return Of(m) + l.Count;"), TestCase("var m = new List<int>(h); h.Clear(); m.Add(n); return Of(m) + h.Count;"), TestCase("var m = new List<int>(d.Values); d[2] = n; m.Add(1); return Of(m) + d[2];")]
  public void Copy_IsApartFromItsSource(string body) => AgreesWithDotNet(body, 0, 1);

  /// <summary>Test design 3: an <c>async</c> method holds no span, which C# before version 13 does not allow.</summary>
  [Test]
  public void AsyncMethod_HoldsNoSpan() {
    var module = PrototypeFixture.Import("Snippet.cs", """
      using System.Collections.Generic; using System.Threading.Tasks;
      public static class Snippet { static async Task<int> H(int n) { return n; } public static async Task<int> F(int[] a) { var m = new HashSet<int>(a[1..]); return m.Count + await H(2); } }
      """);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body), Has.None.Matches<IrExpr>(node => node is IrLocalRef { Type.IsView: true }));
  }

  /// <summary>Test design 8: the C# written back compiles and gives the same; the copy of a list is no loop.</summary>
  [TestCase("var m = new List<int>(l) { n }; return Of(m);", "List<int>(l.ToArray())"), TestCase("var m = new List<int>(d.Keys); return Of(m);", ".Add("), TestCase("return Of(new HashSet<int>(l));", ".Add("), TestCase("var m = new HashSet<int>(l.Where(x => x > n)); return Of(m);", ".Add(")]
  public void WrittenBack_GivesTheSame(string body, string written) {
    var module = AgreesWithDotNet(body, 1);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text.Replace("System.Collections.Generic.", ""), Does.Contain(written));
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.CompileSource(text).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 1: a private table that is only copied stays a constant of the module, and the copy is apart from it.</summary>
  [TestCase("var m = new List<byte>(Bytes); m[0] = (byte)n; m.Add(3); return \"\" + m[0] + m[2] + m.Count + Bytes[0];"), TestCase("var m = new HashSet<byte>(Bytes) { (byte)n }; return \"\" + m.Count + Bytes[0];")]
  public void Table_StaysAConstant(string body)
    => Assert.That(AgreesWithDotNet(body, 0, 1).Constants.Select(constant => constant.Name), Has.Member("Bytes"));

  /// <summary>Test design 9: what stays refused, by name.</summary>
  [TestCase("var m = new HashSet<int>(h); return Of(m);", "new HashSet<int>(System.Collections.Generic.HashSet<int>)"), TestCase("var m = new Dictionary<int, int>(d); return \"\" + m.Count;", "new Dictionary<int, int>(System.Collections.Generic.Dictionary<int, int>)"), TestCase("var m = new HashSet<int>(l, null); return Of(m);", "new HashSet<int>(System.Collections.Generic.List<int>, )")]
  [TestCase("var k = new List<Derived>(); var m = new List<Base>(k); return \"\" + m.Count;", "new List<Base>(System.Collections.Generic.List<Derived>)"), TestCase("var k = new HashSet<Derived>(); var m = new List<Base>(k); return \"\" + m.Count;", "new List<Base>(System.Collections.Generic.HashSet<Derived>)"), TestCase("var m = new List<char>(\"ab\"); return \"\" + m.Count;", "new List<char>(string)")]
  [TestCase("return n > 0 ? Of(new HashSet<int>(l)) : \"none\";", "new HashSet<int>(System.Collections.Generic.List<int>)"), TestCase("return N(n) + Of(new List<int>(h));", "new List<int>(System.Collections.Generic.HashSet<int>)"), TestCase("return Of(new HashSet<int>(l) { 1 });", "a collection initializer other than"), TestCase("return n > 0 ? new List<string>(Names)[0] : \"none\";", "new List<string>(string[])"), TestCase("return N(n) + Of(new List<int>(d.Keys));", "Dictionary<int, int>.KeyCollection")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
