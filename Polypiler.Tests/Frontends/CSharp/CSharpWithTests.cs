using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary><c>with</c> expressions (#4525), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpWithTests {

  private static string Source(string body, string types = "") => $$"""
    #nullable enable
    using System; using System.Collections.Generic;
    public readonly record struct Point(int X, int Y, int Z = 4);
    public struct Pair { public int A; public int B; }
    public readonly record struct Line(Point From, Point To);
    public readonly record struct Chunk(string Name, byte[] Data, int Size);
    public readonly record struct Turn(int X, int Y) { public Turn Turned() => this with { X = this.Y, Y = this.X }; public Turn Changed() => this with { X = Math.Max(this.Y, 2) }; }
    public sealed record Entry(string Name, int Size, bool Packed);
    {{types}}
    public static class Snippet {
      private static int _calls;
      private static int Next() => ++_calls;
      private static Point At(int n) { ++_calls; return new Point(n, _calls); }
      private static Entry? Find(int n) { ++_calls; return n < 0 ? null : new Entry("e", n, n > 2); }
      private static int Sum(Point p) => p.X * 100 + p.Y * 10 + p.Z;
      private static int Sum(Entry e) => e.Name.Length * 100 + e.Size * 10 + (e.Packed ? 1 : 0);
      public static int F(int n) { _calls = 0; {{body}} }
    }
    """;

  /// <summary>Test design 1: each kind of record.</summary>
  [TestCase("var p = new Point(n, 2); var q = p with { X = p.X + 1 }; return Sum(q) * 1000 + Sum(p);")]
  [TestCase("var p = new Pair { A = n, B = 2 }; var q = p with { B = n * 3 }; return q.A * 1000 + q.B * 10 + p.B;")]
  [TestCase("var c = new Chunk(\"abc\", new byte[3], n); var d = c with { Name = \"x\", Size = c.Size * 2 }; return d.Name.Length * 1000 + d.Data.Length * 100 + d.Size + c.Name.Length;")]
  [TestCase("var e = new Entry(\"abc\", n, true); var f = e with { Size = 5 }; return Sum(e) * 1000 + Sum(f);")]
  [TestCase("var t = (A: n, B: 2); var u = t with { B = 7 }; return u.A * 10 + u.B + t.B;")]
  public void Copy_DiffersInItsEntries(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 2: no entry, one, all fields.</summary>
  [TestCase("var p = new Point(n, 2); return Sum(p with { });")]
  [TestCase("var p = new Point(n, 2); return Sum(p with { Z = 9 });")]
  [TestCase("var p = new Point(n, 2); return Sum(p with { X = 1, Y = p.X, Z = p.Y });")]
  [TestCase("var e = new Entry(\"abc\", n, true); return Sum(e with { Name = \"a\", Size = 2, Packed = n > 2 });")]
  [TestCase("var e = new Entry(\"abc\", n, true); return Sum(e with { });")]
  public void Copy_HasAnyNumberOfEntries(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 3: the order of the entries, which that of the fields is not.</summary>
  [TestCase("var p = new Point(n, 2); return Sum(p with { X = Next(), Z = Next() });")]
  [TestCase("var p = new Point(n, 2); return Sum(p with { Z = Next(), X = Next() });")]
  [TestCase("var p = new Point(n, 2); return Sum(p with { Z = p.X, X = p.Z });")]
  [TestCase("var a = new int[3]; var p = new Point(n, 2); var q = p with { Z = a[n], X = a[n - 1] + p.X }; return Sum(q);")]
  [TestCase("var p = new Point(n, 2); var q = p with { X = (p = new Point(8, 8)).X }; return Sum(q) + Sum(p);")]
  [TestCase("var e = new Entry(\"abc\", n, true); return Sum(e with { Packed = Next() > 0, Size = Next() });")]
  [TestCase("var e = new Entry(\"abc\", n, true); return Sum(e with { Name = Next() > 0 ? \"q\" : \"\" });")]
  public void Entries_KeepTheirOrder(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: where the record comes from and where the copy goes.</summary>
  [TestCase("return Sum(At(n) with { X = Next() });")]
  [TestCase("var r = Sum(At(n) with { Z = 0 }) ; return r * 10 + _calls;")]
  [TestCase("var a = new[] { new Point(1, 2), new Point(n, 3) }; a[1] = a[1] with { Y = a[1].X + 1 }; return Sum(a[1]);")]
  [TestCase("var l = new Line(new Point(n, 1), new Point(2, 3)); var m = l with { To = l.From with { X = 6 } }; return Sum(m.To) * 1000 + Sum(m.From);")]
  [TestCase("var l = new Line(new Point(n, 1), new Point(2, 3)); return Sum(l.To with { Y = 8 });")]
  [TestCase("var p = new Point(n, 2); for (var i = 0; i < 3; ++i) p = p with { X = p.X + i, Y = p.X }; return Sum(p);")]
  [TestCase("Func<Point, Point> f = p => p with { X = 5 }; return Sum(f(new Point(n, n)));")]
  [TestCase("return new Turn(n, 3).Turned().Changed().X;")]
  [TestCase("var p = new Point(n, 2); int Bump() { p = new Point(9, 9, 9); return 1; } var q = p with { X = Bump() }; return Sum(q) + Sum(p);")]
  [TestCase("var p = new Point(n, 2); Func<int> bump = () => { p = new Point(9, 9, 9); return 1; }; var q = p with { X = bump() }; return Sum(q) + Sum(p);")]
  [TestCase("var p = new Point(n, 2); void Set(ref Point r) => r = r with { X = r.Y }; Set(ref p); return Sum(p);")]
  [TestCase("var e = Find(n)! with { Size = Next() }; return Sum(e) * 10 + _calls;")]
  [TestCase("var e = Find(n)! with { Name = \"ab\", Size = Next(), Packed = false }; return Sum(e) * 10 + _calls;")]
  [TestCase("var e = Find(n); return Sum(e! with { Name = \"ab\", Size = 1, Packed = false });")]
  [TestCase("var l = new List<Entry>(); l.Add(new Entry(\"a\", n, false)); l.Add(l[0] with { Packed = true }); return Sum(l[0]) * 1000 + Sum(l[1]);")]
  [TestCase("Point? p = n > 2 ? new Point(n, 2) with { Z = 0 } : null; return p is { } q ? Sum(q with { Y = 3 }) : -1;")]
  public void Record_IsEvaluatedOnce(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 5: what is refused, by name.</summary>
  [TestCase("public sealed record More(int A, int B) { public int C { get; init; } }", "var m = new More(n, 2); return (m with { A = 3 }).C;", "a with expression of More, which is not made of the fields its primary constructor takes")]
  [TestCase("public sealed record Own(int A, int B) { private Own(Own other) { this.A = other.A + 1; this.B = other.B; } }", "var m = new Own(n, 2); return (m with { B = 3 }).A;", "a with expression of Own")]
  [TestCase("public record Base(int A); public record Derived(int A, int B) : Base(A);", "var m = new Derived(n, 2); return (m with { B = 3 }).A;", "a record in a hierarchy")]
  [TestCase("public sealed record Empty();", "var m = new Empty(); return (m with { }) == m ? 1 : 0;", "a with expression of Empty")]
  [TestCase("", "return n > 3 && Sum(At(n) with { X = 2 }) > 0 ? 1 : 0;", "a with expression whose record or entries have an effect")]
  public void OtherRecord_IsRefused(string types, string body, string named) => CSharpSourceAgreement.RequireRefusal(Source(body, types), named);

}
