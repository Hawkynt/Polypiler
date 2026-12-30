using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>TryGetValue</c> anywhere (#4533) and <c>GetValueOrDefault</c> (#4534), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpLookupTests {

  private static string Source(string body) => $$"""
    #nullable enable
    using System; using System.Collections.Generic;
    public enum Kind { None, One, Two }
    public class Node { public int Value; public Node? Next; }
    public struct Pair { public int A; public int B; }
    public static class Snippet {
      private static int _calls;
      private static Dictionary<int, int> Numbers() { ++_calls; var d = new Dictionary<int, int>(); d[0] = 5; d[2] = 0; d[3] = 9; d[4] = 2; return d; }
      private static Dictionary<int, int[]> Rows() { var d = new Dictionary<int, int[]>(); d[1] = new int[] { 7, 8 }; d[3] = new int[0]; return d; }
      private static Dictionary<int, string> Texts() { var d = new Dictionary<int, string>(); d[1] = "one"; d[3] = ""; return d; }
      private static Dictionary<int, List<int>> Lists() { var d = new Dictionary<int, List<int>>(); List<int> a = [4, 5]; d[1] = a; d[3] = new List<int>(); return d; }
      private static Dictionary<int, HashSet<int>> Sets() { var d = new Dictionary<int, HashSet<int>>(); HashSet<int> a = [4, 5]; d[1] = a; d[3] = new HashSet<int>(); return d; }
      private static Dictionary<int, Node> Nodes() { var d = new Dictionary<int, Node>(); d[1] = new Node { Value = 6 }; d[3] = new Node { Value = 1 }; return d; }
      private static Dictionary<int, Node?> Gaps() { var d = new Dictionary<int, Node?>(); d[1] = new Node { Value = 6 }; d[3] = null; return d; }
      private static Dictionary<int, int[]?> Holes() { var d = new Dictionary<int, int[]?>(); d[1] = new int[] { 7, 8 }; d[3] = null; return d; }
      private static int Key(int n) { _calls += 10; return n; }
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  /// <summary>Test design 1 and 3 of #4533: each kind of value, present and missing.</summary>
  [TestCase("return Numbers().TryGetValue(n, out var v) ? v * 10 : -1;")]
  [TestCase("var d = new Dictionary<byte, long>(); d[3] = 5000000000L; return d.TryGetValue((byte)n, out long v) ? (int)(v % 1000) + 1 : -1;")]
  [TestCase("var d = new Dictionary<int, bool>(); d[1] = true; d[3] = false; return d.TryGetValue(n, out var v) ? v ? 1 : 2 : 3;")]
  [TestCase("var d = new Dictionary<int, double>(); d[1] = 1.5; return d.TryGetValue(n, out var v) ? (int)(v * 4) : 3;")]
  [TestCase("var d = new Dictionary<int, Kind>(); d[1] = Kind.Two; d[3] = Kind.None; return d.TryGetValue(n, out var v) && v == Kind.Two ? 1 : (int)v + 5;")]
  [TestCase("var d = new Dictionary<int, Pair>(); d[1] = new Pair { A = 3, B = 4 }; return d.TryGetValue(n, out var v) ? v.A * 10 + v.B : v.B - 1;")]
  [TestCase("var d = new Dictionary<int, (int Low, int High)>(); d[1] = (3, 4); return d.TryGetValue(n, out var v) ? v.Low * 10 + v.High : -1;")]
  [TestCase("var d = new Dictionary<int, (string Name, int At)>(); d[1] = (\"abc\", 4); return d.TryGetValue(n, out var v) ? v.Name.Length * 10 + v.At : -1;")]
  [TestCase("return Rows().TryGetValue(n, out var v) ? v.Length : -1;")]
  [TestCase("return Texts().TryGetValue(n, out var v) ? v.Length : -1;")]
  [TestCase("return Lists().TryGetValue(n, out var v) ? v.Count : -1;")]
  [TestCase("return Sets().TryGetValue(n, out var v) ? v.Count : -1;")]
  [TestCase("return Nodes().TryGetValue(n, out var v) ? v.Value : -1;")]
  [TestCase("var d = new Dictionary<int, Dictionary<int, int>>(); d[2] = Numbers(); return d.TryGetValue(n, out var v) ? v.Count : -1;")]
  [TestCase("return Nodes().TryGetValue(key: n, value: out var v) ? v.Value : -1;")]
  [TestCase("return Gaps().TryGetValue(n, out var v) ? v == null ? -2 : v.Value : -1;")]
  [TestCase("return Holes().TryGetValue(n, out var v) ? v == null ? -2 : v.Length : -1;")]
  [TestCase("return new Dictionary<int, int>().TryGetValue(n, out var v) ? v : -1;")]
  public void Lookup_GivesEachKindOfValue(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 2 of #4533: where the variable is read.</summary>
  [TestCase("return Numbers().TryGetValue(n, out var v) ? v : v - 3;")]
  [TestCase("var d = Numbers(); if (n > 0 && d.TryGetValue(n, out var v) && v > 1) return v; return -1;")]
  [TestCase("var d = Numbers(); if (d.TryGetValue(n, out var v) && v > 1) n = 7; return v * 10 + n;")]
  [TestCase("var d = Numbers(); if (d.TryGetValue(n, out var v) && v > 1) return v; else return v - 2;")]
  [TestCase("var d = Numbers(); if (!d.TryGetValue(n, out var v) || v == 0) return -1; return v * 3;")]
  [TestCase("var d = Numbers(); if (!d.TryGetValue(n, out var v) || v == 0) n = 40; return v * 3 + n;")]
  [TestCase("var d = Numbers(); if (!(d.TryGetValue(n, out var v) && v > 1)) return v; return v * 3;")]
  [TestCase("var d = Numbers(); var hit = d.TryGetValue(n, out var v) && v > 1; return hit ? v : v + 100;")]
  [TestCase("var d = Numbers(); return n < 0 || !d.TryGetValue(n, out var v) ? -1 : v;")]
  [TestCase("var d = Numbers(); if (n < 9 && d.TryGetValue(n, out var v) && v > 1) n = 1; else return -5; return v * 10 + n;")]
  [TestCase("var d = Numbers(); if (d.TryGetValue(n, out var v) && v > 1) n = 1; else n = 2; return v * 10 + n;")]
  [TestCase("var t = Texts(); if (t.TryGetValue(n, out var s) && s.Length > 1) n = 1; else return -5; return s.Length * 10 + n;")]
  [TestCase("var d = Numbers(); var r = 0; if (n > 0 && d.TryGetValue(n, out var v)) r = v; if (n < 3 && d.TryGetValue(n + 1, out var w)) r += w; { var q = n < 2 && d.TryGetValue(n + 2, out var z) ? z : 1; r = r * 10 + q; } return r;")]
  [TestCase("var d = Numbers(); var m = Nodes(); var r = 0; if (n > 0) { r = n < 4 && d.TryGetValue(n, out var v) ? v : -1; } else { r = n < 0 || !m.TryGetValue(n + 1, out var v) ? -2 : v.Value; } return r;")]
  [TestCase("var d = Numbers(); return (d.TryGetValue(n, out var v) == (n > 2) ? 1 : 2) + v * 10;")]
  [TestCase("var d = Numbers(); var r = 0; while (d.TryGetValue(n, out var v) && r < 30) { r += v + 1; n = v; } return r;")]
  [TestCase("var d = Numbers(); var r = 0; for (var i = n; r < 30 && d.TryGetValue(i, out var v); i = v) r += v + 1; return r;")]
  [TestCase("var d = Numbers(); var r = 0; do { r += 7; if (r > 40) break; n -= 1; } while (d.TryGetValue(n, out var v) && v > 0); return r;")]
  [TestCase("var d = Numbers(); var r = 0; for (var i = -1; i < 6; ++i) { if (!d.TryGetValue(i, out var v) || v < n) continue; r = r * 3 + v; } return r;")]
  [TestCase("Func<int, int> f = k => Numbers().TryGetValue(k, out var v) ? v : -1; return f(n) * 10 + f(3);")]
  [TestCase("var t = Texts(); if (!t.TryGetValue(n, out var s) || s.Length == 0) return -1; return s[0];")]
  [TestCase("var t = Texts(); if (t.TryGetValue(n, out var s) && s.Length > 0) { n = 9; return s.Length + n; } return n;")]
  [TestCase("var m = Rows(); if (n > 0 && m.TryGetValue(n, out var a) && a.Length > 0) return a[0]; return -1;")]
  [TestCase("var m = Rows(); if (!m.TryGetValue(n, out var a) || a.Length == 0) { return -1; } else { return a[1]; }")]
  [TestCase("var m = Nodes(); if (!m.TryGetValue(n, out var x) || x.Value < 3) { x = new Node { Value = n + 20 }; m[n] = x; } return x.Value * 10 + m.Count;")]
  [TestCase("var m = Nodes(); if (n > 0 && !m.TryGetValue(n, out var x)) return x == null ? 5 : 6; return 7;")]
  public void Variable_IsReadAsItIsInDotNet(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4 of #4533: as a statement, a discard, an existing variable, two lookups in one condition.</summary>
  [TestCase("var d = Numbers(); d.TryGetValue(n, out var v); d[n] = v + 1; return d[n] * 10 + d.Count;")]
  [TestCase("var d = Numbers(); var v = 77; d.TryGetValue(n, out v); return v;")]
  [TestCase("var d = Numbers(); var v = n; d.TryGetValue(v, out v); return v;")]
  [TestCase("var d = Nodes(); d.TryGetValue(n, out var x); return x == null ? -1 : x.Value;")]
  [TestCase("var d = Nodes(); Node? x = new Node(); return d.TryGetValue(n, out x) ? x.Value : x == null ? -1 : -2;")]
  [TestCase("var d = Numbers(); var r = 0; for (var i = 0; i < 5; ++i) { d.TryGetValue(i * n, out var v); r = r * 3 + v; } return r;")]
  [TestCase("var d = Numbers(); return d.TryGetValue(n, out _) ? 1 : 2;")]
  [TestCase("var d = Numbers(); return n > 0 && d.TryGetValue(n, out var _) ? 1 : 2;")]
  [TestCase("Node? x = new Node { Value = n }; return Nodes().TryGetValue(x.Value, out x) ? x.Value : x == null ? -1 : -2;")]
  [TestCase("var d = Numbers(); d.TryGetValue(n, out _); return d.TryGetValue(n, out var v) ? 1 : 2;")]
  [TestCase("var t = Texts(); t.TryGetValue(n, out var s); return t.Count;")]
  [TestCase("var d = Numbers(); return d.TryGetValue(n, out var a) && d.TryGetValue(a, out var b) ? a * 10 + b : -1;")]
  [TestCase("var d = Numbers(); if (d.TryGetValue(n, out var a) && d.TryGetValue(a, out var b) && b < 9) return a * 10 + b; return -1;")]
  [TestCase("var d = Numbers(); var p = 0; int[] k = [n, 4]; if (d.TryGetValue(k[p++], out var a) && a > 1) return a * 10 + p; return p;")]
  public void Lookup_TakesEveryForm(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5 of #4533: the dictionary and the key are evaluated once, in that order.</summary>
  [TestCase("var r = Numbers().TryGetValue(Key(n), out var v) ? v : -1; return r * 100 + _calls;")]
  [TestCase("var r = n > -5 && Numbers().TryGetValue(Key(n), out var v) && v > 2 ? v : -1; return r * 100 + _calls;")]
  [TestCase("var t = Rows(); var r = t.TryGetValue(Key(n), out var v) ? v.Length : -1; return r * 100 + _calls;")]
  [TestCase("var t = Gaps(); var r = t.TryGetValue(Key(n), out var v) ? 3 : -1; return r * 100 + _calls;")]
  [TestCase("Numbers().TryGetValue(Key(n), out var v); return v * 100 + _calls;")]
  [TestCase("if (Numbers().TryGetValue(Key(n), out var v) && v > 1) return v * 100 + _calls; return _calls;")]
  public void DictionaryAndKey_AreEvaluatedOnce(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 6 of #4533: what is refused, by name.</summary>
  [TestCase("return Texts().TryGetValue(n, out var s) ? s.Length : s == null ? 1 : 2;", "TryGetValue of a string that is read where the key is missing, which .NET sets to null")]
  [TestCase("Rows().TryGetValue(n, out var a); return a == null ? 1 : 2;", "TryGetValue of an array that is read where the key is missing")]
  [TestCase("if (!Lists().TryGetValue(n, out var l) || l.Count == 0) n = 1; return l == null ? 1 : n;", "TryGetValue of a collection that is read where the key is missing")]
  [TestCase("if (Texts().TryGetValue(n, out var s) && s.Length > 0) return 1; return s == null ? 2 : 3;", "TryGetValue of a string that is read where the key is missing")]
  [TestCase("var hit = Texts().TryGetValue(n, out var s); return hit ? s!.Length : 0;", "TryGetValue of a string that is read where the key is missing")]
  [TestCase("if (!Numbers().TryGetValue(n, out var v) || v == 0) v = 4; return v;", "an out argument of TryGetValue inside an expression that is not declared there or is written again")]
  [TestCase("if (!Numbers().TryGetValue(n, out var v) || v == 0) (v, n) = (4, 5); return v + n;", "an out argument of TryGetValue inside an expression that is not declared there or is written again")]
  [TestCase("if (!Numbers().TryGetValue(n, out var v) || v == 0) (v)++; return v;", "an out argument of TryGetValue inside an expression that is not declared there or is written again")]
  [TestCase("var d = new Dictionary<int, Pair>(); if (!d.TryGetValue(n, out var v) || v.A == 0) v.A = 4; return v.A;", "an out argument of TryGetValue inside an expression that is not declared there or is written again")]
  [TestCase("var d = new Dictionary<int, (string Name, int At)>(); d.TryGetValue(n, out var v); return v.At;", "TryGetValue of a tuple with a text or a collection that is read where the key is missing")]
  [TestCase("var d = Numbers(); d.TrimExcess(); return d.Count;", "Dictionary<int, int>.TrimExcess")]
  [TestCase("var l = new List<int>(); l.TrimExcess(); return l.Count;", "List<int>.TrimExcess")]
  [TestCase("var v = 3; return Numbers().TryGetValue(n, out v) ? 1 : v;", "an out argument of TryGetValue inside an expression that is not declared there or is written again")]
  [TestCase("int[] a = [1]; return Numbers().TryGetValue(n, out a[0]) ? 1 : 2;", "an out argument of TryGetValue inside an expression")]
  [TestCase("int[] a = [1]; Numbers().TryGetValue(n, out a[0]); return a[0];", "an out argument of TryGetValue other than a variable of the value type")]
  [TestCase("Node[] a = [new Node()]; return Nodes().TryGetValue(n, out a[0]!) ? 1 : 2;", "an out argument of TryGetValue other than a variable of the value type")]
  [TestCase("var f = new List<Func<int>>(); for (var i = 0; i < 3; ++i) if (i > 0 && Numbers().TryGetValue(i, out var v)) f.Add(() => v); return f[0]();", "a variable of a lookup in a loop that a function in it keeps")]
  public void Lookup_ThatCannotBeKeptIsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

  /// <summary>Test design 1 to 4 of #4534.</summary>
  [TestCase("return Numbers().GetValueOrDefault(n) + 1;")]
  [TestCase("return Numbers().GetValueOrDefault(n, -7);")]
  [TestCase("var d = Numbers(); d[n] = d.GetValueOrDefault(n, 0) + 1; d[n] = d.GetValueOrDefault(n) + 1; return d[n] * 10 + d.Count;")]
  [TestCase("return Numbers().GetValueOrDefault(n, n * 3 + 1);")]
  [TestCase("var d = new Dictionary<int, Pair>(); d[1] = new Pair { A = 3, B = 4 }; return d.GetValueOrDefault(n).B;")]
  [TestCase("var d = new Dictionary<int, bool>(); d[1] = true; d[3] = false; return d.GetValueOrDefault(n, true) ? 1 : 2;")]
  [TestCase("var d = new Dictionary<int, Kind>(); d[1] = Kind.Two; return (int)d.GetValueOrDefault(n, Kind.One);")]
  [TestCase("var x = Nodes().GetValueOrDefault(n); return x == null ? -1 : x.Value;")]
  [TestCase("var y = new Node { Value = 50 }; var x = Gaps().GetValueOrDefault(n, y); return x == null ? -1 : x.Value;")]
  [TestCase("var y = new Node { Value = 50 }; return (Gaps().GetValueOrDefault(n) ?? y).Value;")]
  [TestCase("return Texts().GetValueOrDefault(n, \"none\").Length;")]
  [TestCase("return (Texts().GetValueOrDefault(n) ?? \"none\").Length;")]
  [TestCase("return ((Rows().GetValueOrDefault(n)) ?? new int[5]).Length;")]
  [TestCase("return (Holes().GetValueOrDefault(n) ?? new int[5]).Length;")]
  [TestCase("return (Lists().GetValueOrDefault(n) ?? new List<int>()).Count;")]
  [TestCase("var r = Numbers().GetValueOrDefault(Key(n), 4); return r * 100 + _calls;")]
  [TestCase("var r = (Texts().GetValueOrDefault(Key(n)) ?? \"none\").Length; return r * 100 + _calls;")]
  public void Default_IsTheValueOfAMissingKey(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5 of #4534.</summary>
  [TestCase("return Texts().GetValueOrDefault(n) == null ? 1 : 2;", "GetValueOrDefault of a string, which .NET sets to null where the key is missing")]
  [TestCase("var a = Rows().GetValueOrDefault(n); return a!.Length;", "GetValueOrDefault of an array")]
  [TestCase("return Numbers().GetValueOrDefault(n, Key(n));", "GetValueOrDefault with a default value that may do something or trap")]
  [TestCase("return Texts().GetValueOrDefault(n, Key(n) > 1 ? \"a\" : \"b\").Length;", "GetValueOrDefault with a default value that may do something or trap")]
  [TestCase("return Numbers().GetValueOrDefault(defaultValue: 3, key: n);", "Dictionary<int, int>.GetValueOrDefault")]
  [TestCase("return Sets().GetValueOrDefault(n)!.Count;", "GetValueOrDefault of a collection")]
  public void Default_ThatCannotBeKeptIsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
