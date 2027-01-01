using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>TryGetValue</c> of arrays, strings and collections (#3745): .NET gives null where the key is missing, which nothing may read.</summary>
[TestFixture]
public sealed class CSharpMissingKeyTests {

  private static string Source(string body) => $$"""
    using System; using System.Collections.Generic;
    public static class Snippet {
      private static Dictionary<int, int[]> Rows(int n) { var m = new Dictionary<int, int[]>(); for (var i = 0; i < 3; ++i) m[i] = new int[] { i + 7, n }; return m; }
      private static Dictionary<int, string> Texts() { var m = new Dictionary<int, string>(); m[1] = "one"; m[3] = "three"; return m; }
      public static int F(int n) { {{body}} }
    }
    """;

  /// <summary>Test design 1 to 4: every form behind which the variable is not read where the key is missing.</summary>
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) return -1; return a[0];")]
  [TestCase("var m = Rows(n); if (m.TryGetValue(n, out var a)) return a[0] + a[1]; return -1;")]
  [TestCase("var m = Rows(n); if (m.TryGetValue(n, out var a)) return a[0]; else return -2;")]
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) throw new IndexOutOfRangeException(); return a.Length;")]
  [TestCase("var m = Rows(n); var r = 0; for (var i = -1; i < 5; ++i) { if (!m.TryGetValue(i, out var a)) continue; r = r * 3 + a[0]; } return r;")]
  [TestCase("var m = Rows(n); var r = 0; for (var i = 1; i < 5; ++i) { if (!m.TryGetValue(i, out var a)) break; r = r * 3 + a[0]; } return r;")]
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) { a = new int[] { 5 }; m[n] = a; } a[0]++; return a[0] * 10 + m.Count;")]
  [TestCase("var m = Rows(n); int[] a; if (m.TryGetValue(n, out a)) return a[0]; a = new int[3]; return a.Length;")]
  [TestCase("var m = new Dictionary<int, int[]>(); if (m.TryGetValue(n, out var a)) return a[0]; return m.Count;")]
  [TestCase("var m = Texts(); if (!m.TryGetValue(n, out var s)) return -1; return s.Length;")]
  [TestCase("var m = Texts(); if (!m.TryGetValue(n, out var s)) s = \"none\"; return s.Length;")]
  [TestCase("var m = new Dictionary<int, List<int>>(); var r = 0; for (var i = 0; i < 6; ++i) { if (!m.TryGetValue(i % 4, out var l)) { l = []; m[i % 4] = l; } l.Add(i * n); r += l.Count; } return r * 10 + m[1][1];")]
  [TestCase("var m = Rows(n); try { if (!m.TryGetValue(n, out var a)) throw new IndexOutOfRangeException(); return a[0]; } catch (IndexOutOfRangeException) { return -3; }")]
  public void Value_IsReadBehindTheKey(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5: a read of the null.</summary>
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) return a == null ? 1 : 0; return 0;", "TryGetValue of an array that is read where the key is missing, which .NET sets to null")]
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) n = 0; return a == null ? 1 : n;", "TryGetValue of an array")]
  [TestCase("var m = Rows(n); if (m.TryGetValue(n, out var a)) n = 0; return a == null ? 1 : n;", "TryGetValue of an array")]
  [TestCase("var m = Rows(n); int[] a = null; for (var i = 0; i < 5; ++i) { if (i > 0 && a == null) return i; if (!m.TryGetValue(i, out a)) continue; n += a[0]; } return n;", "TryGetValue of an array")]
  [TestCase("var m = Rows(n); if (!m.TryGetValue(n, out var a)) return 0; Func<int> f = () => a[0]; return f();", "TryGetValue of an array")]
  [TestCase("var m = Texts(); if (!m.TryGetValue(n, out var s)) n = 0; return s == null ? 1 : n;", "TryGetValue of a string that is read where the key is missing")]
  [TestCase("var m = new Dictionary<int, List<int>>(); if (!m.TryGetValue(n, out var l)) n = 0; return l == null ? 1 : n;", "TryGetValue of a collection")]
  [TestCase("var m = Rows(n); int[] a = [7]; try { if (!m.TryGetValue(n, out a)) throw new IndexOutOfRangeException(); } catch (IndexOutOfRangeException) { return a == null ? 1 : 2; } return a[0];", "TryGetValue of an array")]
  [TestCase("var m = Rows(n); int[] a = [7]; try { if (!m.TryGetValue(n, out a)) return 5; } finally { n = a == null ? 1 : 2; Rows(n)[n] = null; } return n;", "TryGetValue of an array")]
  public void Value_ReadWhereTheKeyIsMissingIsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

}
