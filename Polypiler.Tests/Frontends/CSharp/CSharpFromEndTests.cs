using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Elements counted from the end, <c>x[^n]</c> (#3143), read and written, of arrays, views, lists and strings:
/// what the imported module computes against the C# compiler's build of the same source, and the refusals.
/// </summary>
[TestFixture]
public sealed class CSharpFromEndTests {

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    public struct Cell { public int V; public Pair P; }
    public struct Pair { public int A; }
    public sealed class Row { public int[] R; public Row(int[] r) { R = r; } }
    public sealed class Node { public int V; public int[] A = new int[] { 4, 5, 6 }; public List<int> L = new List<int>(); public int At(int n) => A[^n] * 10 + this.L[^n]; public void Put(int n) { A[^n] = 8; this.L[^n] += 3; } }
    public static class Snippet {
      static readonly int[] Table = { 7, 8, 9 };
      static readonly int[] State = { 1, 2, 3 };
      static int[] _a = { 1, 2, 3 };
      static List<int> _l = new List<int>();
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static int[] Made(int[] a) { _calls += 10; return a; }
      static int Drop(int n) { _l.RemoveAt(0); return n; }
      static void Set(ref int v) => v += 40;
      static int Sum(int[] a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int All(List<int> a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      static int G(int[] a, List<int> l, int n) { {{body}} }
      public static string F(int n) { _calls = 0; for (var i = 0; i < 3; ++i) State[i] = i; for (var i = 0; i < 3; ++i) _a[i] = i + 4; _l = new List<int>(); _l.Add(6); _l.Add(7); _l.Add(8); var a = new int[] { 1, 2, 3 }; var l = new List<int>(); l.Add(3); l.Add(4); l.Add(5); int r; try { r = G(a, l, n); } catch (Exception) { r = -1; } return r + " " + _calls + " " + Sum(a) + " " + All(l) + " " + Sum(_a) + " " + All(_l) + " " + Sum(State); }
    }
    """;

  /// <summary>Holds the result and everything <c>G</c> may have written against the C# compiler's build.</summary>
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

  /// <summary>The counts at, just inside and just outside the ends of three elements, and those no length reaches.</summary>
  private static readonly int[] _counts = [1, 2, 3, 0, 4, -1, int.MinValue, int.MaxValue];

  /// <summary>Test design 1 and 3: each kind of source, read at every boundary.</summary>
  [TestCase("return a[^n];"), TestCase("return l[^n];"), TestCase("return \"abc\"[^n];"), TestCase("var s = \"x\" + _calls + \"z\"; return s[^n];"), TestCase("ReadOnlySpan<int> s = a; return s[^n];")]
  [TestCase("Span<int> s = a.AsSpan(1); return s[^n];"), TestCase("return Table[^n];"), TestCase("return State[^n];"), TestCase("return _a[^n];"), TestCase("return _l[^n];"), TestCase("return Snippet._l[^n];")]
  [TestCase("var o = new Node(); o.L = l; return o.At(n);"), TestCase("var o = new Node(); return o.A[^n];"), TestCase("var o = new Node(); o.L = l; return o.L[^n];"), TestCase("int[][] r = [[1, 2], a]; return r[1][^n];"), TestCase("int[][] r = [[1, 2], a]; return r[^1][^n];")]
  [TestCase("var c = new List<Row>(); c.Add(new Row(a)); return c[0].R[^n];"), TestCase("int[][] r = [[1], a]; var i = 0; return r[i + 1][^n];"), TestCase("return (a)[^n];"), TestCase("var e = new int[0]; return e[^n];"), TestCase("var e = new List<int>(); return e[^n];")]
  [TestCase("return checked(a[^n] + l[^n]);"), TestCase("var b = (byte)n; return a[^b];"), TestCase("return a[^(n + 1)];")]
  public void Read_IsThatOfDotNet(string body) => AgreesWithDotNet(body, _counts);

  /// <summary>Test design 2 and 3: each kind of write, at every boundary.</summary>
  [TestCase("a[^n] = 9;"), TestCase("l[^n] = 9;"), TestCase("_a[^n] = 9;"), TestCase("_l[^n] = 9;"), TestCase("State[^n] = 9;"), TestCase("Span<int> s = a; s[^n] = 9;"), TestCase("var o = new Node(); o.L = l; o.Put(n); return Sum(o.A);")]
  [TestCase("a[^n] += 4;"), TestCase("l[^n] -= 2;"), TestCase("_l[^n] *= 2;"), TestCase("a[^n]++;"), TestCase("--l[^n];"), TestCase("return a[^n]++ * 10;"), TestCase("return --a[^n];"), TestCase("Made(a)[^n] = 9;"), TestCase("Made(a)[^n] += N(4);")]
  [TestCase("int[][] r = [[1], a]; r[1][^n] = 7;"), TestCase("int[][] r = [[1], a]; r[^1][^n] += 7;"), TestCase("(a[^n], a[0]) = (a[0], a[^n]);"), TestCase("a[^n] = l[^n] = 5;"), TestCase("Set(ref a[^n]);")]
  [TestCase("var c = new Cell[3]; c[^n].V = 5; c[^n].V += 2; return c[0].V * 100 + c[1].V * 10 + c[2].V;"), TestCase("var c = new Cell[3]; c[^n].P.A = 5; c[^n].P.A++; return c[0].P.A * 100 + c[1].P.A * 10 + c[2].P.A;"), TestCase("var o = new List<Node>(); o.Add(new Node()); o.Add(new Node()); o[^n].V = 5; return o[0].V * 10 + o[1].V;")]
  public void Write_IsThatOfDotNet(string body) => AgreesWithDotNet(body.Contains("return") ? body : body + " return 1;", _counts);

  /// <summary>Test design 4: what is evaluated once and in the order of C#, where it leaves the source alone.</summary>
  [TestCase("return a[^N(n)];"), TestCase("return l[^N(n)] + _calls;"), TestCase("return a[^n++] * 10 + n;"), TestCase("a[^N(n)] = N(5); return 1;"), TestCase("l[^N(n)] += N(5); return 1;"), TestCase("a[^n] = (n = 1) + 4; return n;")]
  [TestCase("a[^n] = (a = new int[] { 8, 8, 8, 8 })[0]; return Sum(a);"), TestCase("var i = n; a[^i] += i = 2; return i;")]
  public void Effects_HappenOnceAndInOrder(string body) => AgreesWithDotNet(body, 1, 2, 3, 4);

  /// <summary>Test design 2: chains of such targets.</summary>
  [TestCase("a[^1] = a[^2] = n; return 1;"), TestCase("l[^2] = l[^1] = a[^n]; return 1;"), TestCase("a[^n] = a[^(n - 1)] = 7; return 1;")]
  public void Chain_WritesEveryTarget(string body) => AgreesWithDotNet(body, 0, 1, 2, 3, 4);

  /// <summary>Test design 1: the C# written back compiles and computes the same.</summary>
  [TestCase("return a[^n] * 100 + l[^n];"), TestCase("a[^n] += 4; l[^n] = a[^1]; return \"abc\"[^n];")]
  public void WrittenBack_ComputesTheSame(string body) {
    var module = AgreesWithDotNet(body, 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [2]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("return Made(a)[^n];", "an index from the end of an expression that is not a variable"), TestCase("return Made(a)[^1] + Made(a)[^2];", "an index from the end of an expression that is not a variable")]
  [TestCase("return _l[^Drop(n)];", "an index from the end whose count may change what it is counted in"), TestCase("return a[^(a = new int[5]).Length];", "an index from the end whose count may change what it is counted in")]
  [TestCase("return \"abc\"[1..].Length;", "a range of a string"), TestCase("Index i = ^1; return a[i];", "System.Index")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Test design 5: C# reads the length, where a missing array traps, before a step of a field that would run in front.</summary>
  [Test]
  public void StepBehindTheTarget_IsRefusedByName() {
    var result = CSharpFrontend.Import("Snippet.cs", "public sealed class Reader { int _at; public void Take(int[] a, int[] b) { a[^1] = b[this._at++]; } } public static class Snippet { public static int F(int n) { var r = new Reader(); var a = new int[] { n, 2 }; r.Take(a, a); return a[1]; } }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a step of a field whose value is used"));
  }

}
