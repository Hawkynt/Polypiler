using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Structs and numbers that may be missing for the Go backend (#4209, #4229): made, copied, coalesced, held by objects and
/// globals, tested once and read behind the test, and changed between the test and the read.
/// </summary>
internal static class GoOptionalCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public struct P { public int X; public int Y; }
    public struct Q { public P A; public int[] D; }
    public sealed class Entry { public string Name { get; set; } = ""; public P? At { get; set; } public int? Size { get; set; } }
    public static class Optional {
      private static P? _last;
      private static int _calls;
      private static P? Make(int n) { _calls++; return n > 0 ? new P { X = n, Y = -n } : null; }
      private static int? Number(int n) => n > 0 ? n : null;
      private static Entry New(int n) => new Entry { Name = "e", At = Make(n), Size = Number(n) };
      private static int Clear(Entry e) { e.At = null; e.Size = null; _last = null; return 1; }
      private static int Sum(P p) { p.X += 1; return p.X * 10 + p.Y; }
      public static int Choice(int n) { P? p = n < 0 ? null : new P { X = n, Y = 1 }; return p.HasValue ? p.Value.X : -1; }
      public static int Fallback(int n) { P? p = n < 0 ? null : new P { X = n, Y = 1 }; var q = p ?? new P { X = 7, Y = 8 }; return q.X * 100 + q.Y; }
      public static int Once(int n) { _calls = 0; var x = Make(n) ?? new P { X = 3 }; return x.X * 10 + _calls; }
      public static int Default(int n) { var p = Make(n); return p.GetValueOrDefault().X + 1; }
      public static int Untested(int n) { P? p = n > 3 ? null : new P { X = n }; return p.Value.X; }
      public static int Passed(int n) { var p = Make(n); if (p != null) { var v = p.Value; v.Y = 5; return Sum(v) * 1000 + v.X * 100 + Sum(p.Value); } return -1; }
      public static int Nested(int n) { Q? q = n > 0 ? new Q { A = new P { X = n }, D = new[] { n, 2 } } : null; if (q == null) return 0; var d = q.Value.D; d[0]++; return q.Value.D[0] * 10 + q.Value.A.X; }
      public static int Field(int n) { var e = New(n); return e.At.HasValue ? e.At.Value.X * 10 + e.Size.Value : -1; }
      public static int And(int n) { var e = New(n); if (e.At.HasValue && e.At.Value.X > 2) return e.At.Value.Y; return 7; }
      public static int Or(int n) { var p = Make(n); if (p == null || p.Value.X == 3) return 1; return p.Value.X; }
      public static int Cleared(int n) { var e = New(n); if (!e.At.HasValue) return 0; var a = e.At.Value.X; Clear(e); return a + e.At.Value.X; }
      public static int Ordered(int n) { var e = New(n); if (!e.At.HasValue) return 0; return e.At.Value.X + Clear(e) * 100; }
      public static int OrderedNumber(int n) { var e = New(n); if (!e.Size.HasValue) return 0; return e.Size.Value + Clear(e) * 100; }
      public static int Behind(int n) { var e = New(n); if (!e.At.HasValue) return 0; return Clear(e) + e.At.Value.X; }
      public static int Global(int n) { _last = Make(n); if (_last != null) { var a = _last.Value.X; _last = Make(n - 2); return a * 10 + _last.Value.X; } return -5; }
      public static int Loop(int n) { var p = Make(n); var s = 0; if (p == null) return -1; for (var i = 0; i < 3; i++) { s = s * 10 + p.Value.X; p = Make(p.Value.X - 1); } return s; }
      public static int While(int n) { var p = Make(n); var s = 0; while (p.HasValue) { s += p.Value.X; p = Make(p.Value.X - 1); } return s; }
      public static int Kept(int n) { var a = new P { X = n, Y = 2 }; P? p = a; a.X = 50; return p.Value.X * 100 + a.X; }
      public static int Twice(int n) { var p = Number(n); var a = p.Value; return a + p.Value; }
    }
    """;

  /// <summary>The calls: numbers on both sides of the ones that give nothing.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Choice", "Fallback", "Once", "Default", "Untested", "Passed", "Nested", "Field", "And", "Or", "Cleared", "Ordered", "OrderedNumber", "Behind", "Global", "Loop", "While", "Kept", "Twice" }
      .SelectMany(method => new[] { -1, 0, 1, 2, 3, 4, 5 }.Select(value => new PrototypeCall(method, [value])))
  ];

}
