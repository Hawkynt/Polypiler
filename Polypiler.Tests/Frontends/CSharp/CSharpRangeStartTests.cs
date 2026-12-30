using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Ranges whose start is computed (#4526), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpRangeStartTests {

  private static string Source(string body) => $$"""
    using System;
    public sealed class Box { public int Offset; public int Size; public ReadOnlyMemory<byte> Whole(ReadOnlyMemory<byte> file) => file[this.Offset..(this.Offset + this.Size)]; }
    public static class Snippet {
      private static int _calls;
      private static int Next(int n) { ++_calls; return n + _calls - 1; }
      private static ReadOnlySpan<byte> View(byte[] a) => a;
      private static int Sum(ReadOnlySpan<byte> s) { var r = s.Length; foreach (var b in s) r = r * 7 + b; return r; }
      public static int F(int n) { _calls = 0; var a = new byte[] { 1, 2, 3, 4, 5, 6 }; ReadOnlySpan<byte> s = a; {{body}} }
    }
    """;

  /// <summary>Test design 1 and 2: each kind of start, before, on and behind the ends.</summary>
  [TestCase("long from = n, to = n + 2; return Sum(s[(int)from..(int)to]);")]
  [TestCase("return Sum(s[(n - 1)..(n + 1)]);")]
  [TestCase("return Sum(s[(n + 1)..n]);")]
  [TestCase("return Sum(s[(n * 2)..6]);")]
  [TestCase("return Sum(new Box { Offset = n, Size = 2 }.Whole(a).Span);")]
  [TestCase("return Sum(a[(n - 1)..(n + 1)]);")]
  [TestCase("return Sum(a.AsMemory()[(n - 1)..(n + 1)].Span);")]
  [TestCase("return Sum(s[^(n + 1)..^1]);")]
  public void Start_IsAnyExpression(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 3: the start is evaluated once, before the end.</summary>
  [TestCase("return Sum(s[Next(n)..Next(n)]) * 10 + _calls;")]
  [TestCase("var i = n; return Sum(s[i++..(i + 1)]) * 10 + i;")]
  [TestCase("var i = n & 3; return Sum(s[i..(i += 2)]) * 10 + i;")]
  [TestCase("var i = n & 3; int Move() { i += 2; return i; } return Sum(s[i..Move()]) * 10 + i;")]
  [TestCase("return Sum(View(a)[Next(n)..5]) * 10 + _calls;")]
  public void Start_IsEvaluatedOnce(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: an end that would read the view twice.</summary>
  [Test]
  public void EndOfACall_IsRefused() => CSharpSourceAgreement.RequireRefusal(Source("return Sum(View(a)[^2..]);"), "an index from the end of a view that is not a variable");

}
