using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Spans of truth values (#3874), which are the whole of a new array.</summary>
[TestFixture]
public sealed class CSharpTruthSpanTests {

  private static string Source(string body, string members = "") => $$"""
    using System;
    public sealed class Marks { private readonly bool[] _all = new bool[4]; public int Use(int n) { Span<bool> s = stackalloc bool[4]; s[n & 3] = true; return Snippet.Count(s) + this._all.Length; } }
    public static class Snippet {
      internal static int Count(ReadOnlySpan<bool> v) { var r = 0; foreach (var x in v) if (x) ++r; return r; }
      private static void Mark(Span<bool> v, int at) => v[at] = !v[at];
      private static int Bits(scoped ReadOnlySpan<bool> v) { var r = v.Length; for (var i = 0; i < v.Length; ++i) r = r * 2 + (v[i] ? 1 : 0); return r; }
      {{members}}
      public static int F(int n) { {{body}} }
    }
    """;

  /// <summary>Test design 1 to 4: what makes one and what is done with it.</summary>
  [TestCase("Span<bool> s = stackalloc bool[4]; s[n & 3] = true; return s[2] ? 1 : 0;")]
  [TestCase("Span<bool> s = stackalloc bool[4]; s[n] = true; return Bits(s);")]
  [TestCase("Span<bool> s = stackalloc bool[8]; Mark(s, 3); Mark(s, n & 7); return Bits(s) * 10 + Count(s);")]
  [TestCase("Span<bool> s = new bool[n < 0 ? 0 : n]; return s.Length * 10 + (s.IsEmpty ? 1 : 0) + Bits(s);")]
  [TestCase("Span<bool> s = n <= 3 ? stackalloc bool[4] : new bool[6]; s[^1] = true; return Bits(s);")]
  [TestCase("ReadOnlySpan<bool> s = [true, false, n > 2]; return Bits(s);")]
  [TestCase("Span<bool> s = stackalloc bool[] { true, n > 1 }; return Bits(s);")]
  [TestCase("Span<bool> s = stackalloc[] { true, n > 1 }; return Bits(s);")]
  [TestCase("var r = 0; foreach (var b in (ReadOnlySpan<bool>)[true, false]) r = r * 3 + (b ? n : 1); return r;")]
  [TestCase("Span<bool> s = stackalloc bool[5]; s.Fill(n > 1); s[1] = false; var r = Bits(s); s.Clear(); return r * 100 + Bits(s);")]
  [TestCase("Span<bool> a = stackalloc bool[4]; Span<bool> b = stackalloc bool[4]; a[n & 3] = true; for (var i = 0; i < 3; ++i) { b.Clear(); for (var j = 0; j < 4; ++j) b[j] = a[j] ^ a[(j + 1) & 3]; var t = a; a = b; b = t; } return Bits(a) * 64 + Bits(b);")]
  [TestCase("Span<bool> s = stackalloc bool[3]; s[0] |= n > 1; s[2] = s[1] = n > 2; return Bits(s);")]
  [TestCase("return new Marks().Use(n) + Bits(ReadOnlySpan<bool>.Empty) + Bits(new bool[] { true });")]
  [TestCase("var r = 0; for (var i = 0; i < 3; ++i) { Span<bool> s = new bool[2]; r = r * 4 + Count(s); s[0] = true; } return r + n;")]
  [TestCase("Span<bool> a = stackalloc bool[3]; Span<bool> b = stackalloc bool[3 + (n & 1)]; b[^1] = true; a[n & 1] = true; a.CopyTo(b); a[2] = true; return Bits(a) * 64 + Bits(b);")]
  [TestCase("Span<bool> a = stackalloc bool[3]; a[1] = true; a.CopyTo(a); ReadOnlySpan<bool> r = a; Span<bool> b = new bool[3]; r.CopyTo(b); return Bits(b);")]
  [TestCase("Span<bool> a = stackalloc bool[3]; a[1] = true; var b = a; Span<bool> c = new bool[4]; a.CopyTo(a = c); return Bits(a) * 64 + Bits(b);")]
  [TestCase("Span<bool> a = stackalloc bool[n < 0 ? 0 : n]; Span<bool> b = stackalloc bool[2]; try { a.CopyTo(b); return 1; } catch (ArgumentException) { return 2; }")]
  [TestCase("Span<bool> a = stackalloc bool[3]; var b = a; Span<bool> c = new bool[4]; a.Fill((a = c).Length > 2); return Bits(a) * 64 + Bits(b);")]
  [TestCase("return Bits((ReadOnlySpan<bool>)new bool[3]) + Bits((ReadOnlySpan<bool>)((Span<bool>)(new bool[] { true, n > 1 }))) * 100;")]
  [TestCase("return Bits(n > 1 ? [true, false] : [n > 0]);")]
  public void Span_IsTheArray(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5: what would tell the span from the array.</summary>
  [TestCase("Span<bool> s = stackalloc bool[4]; return s[1..].Length;", "a range of a System.Span<bool>")]
  [TestCase("Span<bool> s = stackalloc bool[4]; return s.Slice(1).Length;", "Span.Slice of a span of bool")]
  [TestCase("var a = new bool[4]; Span<bool> s = stackalloc bool[4]; s.CopyTo(a); return 0;", "System.Span<bool> of anything but a new array")]
  [TestCase("Span<bool> s = stackalloc bool[4]; return s.TryCopyTo(s) ? 1 : 0;", "Span.TryCopyTo of a span of bool")]
  [TestCase("Span<bool> s = stackalloc bool[4]; return s.IndexOf(true);", "MemoryExtensions.IndexOf of a span of bool")]
  [TestCase("var a = new bool[4]; return Bits(a);", "System.ReadOnlySpan<bool> of anything but a new array")]
  [TestCase("var a = new bool[4]; return Bits(a.AsSpan());", "MemoryExtensions.AsSpan of a span of bool")]
  [TestCase("bool[]? a = null; return ((ReadOnlySpan<bool>)a).Length;", "System.ReadOnlySpan<bool> of anything but a new array")]
  [TestCase("var a = new bool[4]; return Bits((Span<bool>)(n > 1 ? a : new bool[2]));", "System.ReadOnlySpan<bool> of anything but a new array")]
  [TestCase("return Bits(default);", "System.ReadOnlySpan<bool> of anything but a new array")]
  [TestCase("var a = new bool[4]; Span<bool> s = new Span<bool>(a, 1, 2); return Bits(s);", "System.Span<bool> of anything but a new array")]
  [TestCase("Span<bool> s = stackalloc bool[4]; return s == s ? 1 : 0;", "a comparison of two spans")]
  public void OtherUse_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body), named);

  /// <summary>Test design 5: a caller of the module would have to pass an array.</summary>
  [TestCase("public static int G(Span<bool> v) => v.Length;", "System.Span<bool> in the signature of a function the module exports")]
  [TestCase("public static ReadOnlySpan<bool> G() => new bool[2];", "System.ReadOnlySpan<bool> in the signature")]
  public void ExportedFunction_IsRefused(string member, string named) => CSharpSourceAgreement.RequireRefusal(Source("return n;", member), named);

}
