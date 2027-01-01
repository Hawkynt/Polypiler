using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Patterns that name the value they test (#4524), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpNamedPatternTests {

  private static string Source(string body) => $$"""
    #nullable enable
    using System; using System.Collections.Generic;
    public enum Kind { None, One, Two }
    public class Node { public int Value; public Node? Next; public byte[]? Data; public int? Mark; }
    public sealed class Leaf : Node { public int Extra; }
    public struct Pair { public int A; public int B; public int Sum() => this.A + this.B; }
    public readonly record struct Head(int Size, int Rate) { public int Total => this.Size * this.Rate; }
    public static class Snippet {
      private static int _calls;
      private static int? Number(int n) { ++_calls; return n % 3 == 0 ? null : n; }
      private static Head? Parse(int n) { ++_calls; return n < 2 ? null : new Head(n, 2); }
      private static Pair? Two(int n) => n == 3 ? null : new Pair { A = n, B = 1 };
      private static byte[]? Data(int n) { ++_calls; return n <= 0 ? null : new byte[n - 1]; }
      private static string? Text(int n) => n == 2 ? null : "abcdefghijk".Substring(0, n & 7);
      private static Node? Item(int n) { if (n <= 0) return null; var x = new Node { Value = n, Data = Data(n) }; if (n > 2) x.Next = new Node { Value = n + 1, Mark = n }; return x; }
      private static int Twice(Head h) => h.Total * 2;
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  /// <summary>Test design 1: each kind of value, by <c>{ }</c> and by its type.</summary>
  [TestCase("return Number(n) is { } v ? v * 10 : -1;")]
  [TestCase("return Number(n) is int v ? v * 10 : -1;")]
  [TestCase("long? w = n > 2 ? n * 5000000000L : null; return w is long v ? (int)(v % 1000) : -1;")]
  [TestCase("bool? w = n > 2 ? n > 3 : null; return w is { } v ? v ? 1 : 2 : 3;")]
  [TestCase("Kind? w = n is >= 0 and < 3 ? (Kind)n : null; return w is { } v ? (int)v + 10 : 3;")]
  [TestCase("return Parse(n) is { } h ? h.Size * 100 + h.Rate + h.Total : -1;")]
  [TestCase("return Parse(n) is Head h ? Twice(h) : -1;")]
  [TestCase("return Two(n) is { } p ? p.Sum() * 10 + p.A : -1;")]
  [TestCase("return Data(n) is { } d ? d.Length : -1;")]
  [TestCase("return Data(n) is byte[] d ? d.Length : -1;")]
  [TestCase("return Text(n) is { } s ? s.Length : -1;")]
  [TestCase("return Text(n) is string s && s.Length > 1 ? s[1] : -1;")]
  [TestCase("return Item(n) is { } x ? x.Value : -1;")]
  [TestCase("return Item(n) is Node x && x.Value > 2 ? x.Value : -1;")]
  [TestCase("var l = new List<int> { n }; return l is { Count: > 0 } k ? k[0] + k.Count : -1;")]
  public void Value_GetsItsName(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 2: the places a variable is read from.</summary>
  [TestCase("if (Number(n) is { } v && v > 2) return v; return -1;")]
  [TestCase("if (Number(n) is not { } v) return -1; return v + 1;")]
  [TestCase("if (Number(n) is not { } v || v < 2) return -1; var w = v; w += v; return w;")]
  [TestCase("if (Item(n) is Node x) n += x.Value; else n = 7; return n;")]
  [TestCase("if (Item(n) is not Node x) return 5; return x.Value;")]
  [TestCase("if (!(Item(n) is Node x)) return 5; return x.Value;")]
  [TestCase("var i = n; var s = 0; while (Number(i) is { } v && v < 9) { s += v; i += v; } return s;")]
  [TestCase("var s = 0; for (var i = 0; i < n; ++i) if (Number(i) is { } v) s = s * 3 + v; return s;")]
  [TestCase("if (Number(n) is { } v) { Func<int, int> f = x => x + v; return f(v); } return 0;")]
  [TestCase("if (Number(n) is { } v) return Add(3); return 0; int Add(int x) => x * 2;")]
  [TestCase("if (Number(n) is { } v) { return Add(3); int Add(int x) => x * v; } return 0;")]
  [TestCase("if (Number(n) is { } v) n += v; if (Number(n + 1) is { } v2) n += v2; return n;")]
  [TestCase("{ if (Number(n) is { } v) n += v; } { if (Parse(n) is { } v) n += v.Size; } return n;")]
  [TestCase("{ var v = n; n += v; } { if (Number(n) is { } v) n += v; } return n;")]
  [TestCase("if (Two(n) is { } p) { var q = p; q.A = 9; return p.A * 100 + q.A; } return 0;")]
  [TestCase("if (Data(n) is { } d) { d = new byte[4]; return d.Length; } return 0;")]
  public void Variable_IsReadWhereItIsAssigned(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 3: types and discards instead of a name.</summary>
  [TestCase("int? v = n > 0 ? 0 : null; return v is int ? 1 : 0;")]
  [TestCase("return Number(n) is not int ? 1 : 0;")]
  [TestCase("return Number(n) is int _ ? 1 : 0;")]
  [TestCase("return Data(n) is byte[] ? 1 : 0;")]
  [TestCase("return Parse(n) is { } _ ? 1 : 0;")]
  [TestCase("const int K = 2; return Number(n) + 0 is int v ? v == K ? 1 : 2 : 0;")]
  [TestCase("const string K = \"abc\"; var s = \"abcdefgh\".Substring(0, n & 7); return s is K ? 1 : 0;")]
  public void Value_IsTestedWithoutAName(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: members beside the name.</summary>
  [TestCase("return Data(n) is { Length: > 2 } d ? d.Length : -1;")]
  [TestCase("return Data(n) is byte[] { Length: 3 } ? 1 : 0;")]
  [TestCase("return Data(n) is not { Length: 3 } d ? -1 : d.Length;")]
  [TestCase("return Parse(n) is { Size: > 2, Rate: 2 } h ? h.Size : -1;")]
  [TestCase("return Parse(n) is { Size: 3 } ? 1 : 0;")]
  [TestCase("return Item(n) is { Next: { Mark: { } m } x } ? m * 10 + x.Value : -1;")]
  [TestCase("return Item(n) is { Data: { Length: > 1 } d, Value: < 8 } ? d.Length : -1;")]
  [TestCase("return Item(n) is Node { Value: > 2 } x ? x.Value : -1;")]
  public void Members_AreTestedBesideTheName(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5: the value is evaluated once.</summary>
  [TestCase("var r = Number(n) is { } v ? v : 50; return r * 10 + _calls;")]
  [TestCase("var r = Parse(n) is { Size: > 2, Rate: 2 } h ? h.Size : 50; return r * 10 + _calls;")]
  public void Value_IsEvaluatedOnce(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 6: what is refused, by name.</summary>
  [TestCase("if (Number(n) is { } v) { v += 1; return v; } return 0;", "a pattern variable that is written")]
  [TestCase("if (Number(n) is { } v) { ++v; return v; } return 0;", "a pattern variable that is written")]
  [TestCase("if (Two(n) is { } p) { p.A = 3; return p.A; } return 0;", "a pattern variable that is written")]
  [TestCase("if (Two(n) is { } p) { (p).A = 3; return p.A; } return 0;", "a pattern variable that is written")]
  [TestCase("return Data(n) is object o ? 1 : 0;", "a type pattern such as 'is int i'")]
  [TestCase("if (Number(n) is { } v) { (v, n) = (n, 1); return v; } return 0;", "a pattern variable that is written")]
  [TestCase("var l = new List<Func<int>>(); for (var i = 0; i < n; ++i) if (Number(i) is { } v) l.Add(() => v); return l.Count;", "a pattern variable of a loop that a function in it keeps")]
  [TestCase("var p = new Pair { A = n }; return p is { A: 3 } q ? q.B : 0;", "a pattern that names a value of the type Pair, which is never missing")]
  [TestCase("object? o = Item(n); return o is int i ? i : 0;", "")]
  [TestCase("return Item(n) is Leaf l && l.Extra > 0 ? 1 : 0;", "a pattern declaration outside the condition of an if")]
  [TestCase("return n is int v ? v : 0;", "a pattern that names a value of the type i32, which is never missing")]
  [TestCase("const int K = 2; return Number(n) is K ? 1 : 0;", "a pattern on")]
  [TestCase("return Number(n) is var v ? 1 : 0;", "VarPattern")]
  public void OtherPattern_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
