using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Classes whose objects the Go backend makes with struct literals (#3590), and calls of them: constructors that are
/// one, constructors that compute, fields of base classes, zeros, and values whose order a program can tell.
/// </summary>
internal static class GoObjectLiteralCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
    }

    public sealed class Size { public int Min; public int Max; public Size(int min, int max) { this.Min = min; this.Max = max; } }
    public sealed class Area { public Size Size; public int Step; public Area(Size size, int step) { this.Size = size; this.Step = step; } }
    public sealed class Swapped { public int A; public int B; public Swapped(int b, int a) { this.A = a; this.B = b; } }
    public sealed class Twice { public int A; public int B; public Twice(int x) { this.A = x; this.B = x; } }
    public sealed class Unused { public int A; public Unused(int a, int b) { this.A = a; } }
    public sealed class Total { public int Sum; public Total(int a, int b) { this.Sum = a + b; } }
    public sealed class Kinds {
      public int I = 0; public int J = 0; public long L = 0; public double D = 0.0; public bool B = false; public int[] A = null;
      public double M = -0.0; public int K = 7;
      public Kinds(bool none) { if (none) this.I = 1; }
    }
    public sealed class Traced { public int First; public int Second; public Traced(int x) { this.First = Log.Add(x); this.Second = Log.Trace; } }
    public sealed class Calls { public int First; public int Second; public Calls(int x) { this.First = Log.Add(x); this.Second = Log.Add(x + 1); } }
    public sealed class Own { public int A; public int B; public Own(int x) { this.A = x + 1; this.B = this.A * 2; } }
    public sealed class Again { public int A; public int B; public Again(int x) { this.A = x + 1; this.A = x + 2; this.B = x; } }
    public sealed class Quotient { public int Q; public int R; public Quotient(int a, int b) { this.Q = a / b; this.R = Log.Add(9); } }

    public class Item { public int Text; public Item(int text) { this.Text = text; } public int Get() => this.Text; }
    public class Part : Item { public int Count; public Part(int text, int count) : base(text) { this.Count = count; } }
    public class Shape { public int Id; public int Zero; public Shape(int id) { this.Zero = 0; this.Id = id; } public Shape() : this(4) { this.Zero = 0; } public virtual int Kind() => this.Id; }
    public class Disc : Shape { public int Radius; public Disc(int radius) : base(8) { this.Radius = radius; } public override int Kind() => this.Radius; }
    public class Early { public int A; public int B; public Early(int a) { this.B = 0; this.A = a; if (a > 3) return; this.B = 1; } }

    public static class Objects {
      static int Width(Size size) => size.Max - size.Min;
      static Size Maybe(bool none) => none ? null : new Size(1, 2);
      public static int Sizes(int low) { var s = new Size(low, 32); var fixedSize = new Size(8, 32); var t = s; t.Min += 1; return s.Min * 100 + Width(s) + fixedSize.Min + new Size(0, 5).Max; }
      public static int Nested(int a) { var area = new Area(new Size(a, a * 2), 3); return area.Size.Max * 10 + area.Step; }
      public static int NoSize(int a) { var area = new Area(null, a); return area.Size == null ? area.Step : 0; }
      public static int Orders(int a, int b) { var s = new Swapped(a, b); var t = new Twice(a); var u = new Unused(a, b); return ((s.A * 10 + s.B) * 10 + t.A + t.B) * 10 + u.A; }
      public static int ArgumentOrder() { Log.Trace = 0; var s = new Swapped(Log.Add(1), Log.Add(2)); var t = new Size(Log.Add(3), Log.Add(4)); return Log.Trace * 100 + s.A * 10 + t.Max; }
      public static int Sum(int a, int b) => new Total(a, b).Sum;
      public static bool Zeros(bool none) { var k = new Kinds(none); return (k.I == 1) == none && k.L == 0 && k.D == 0 && !k.B && k.A == null && 1 / k.M < 0 && k.J == 0 && k.K == 7; }
      public static int Trace(int x) { Log.Trace = 5; var t = new Traced(x); return t.First * 1000 + t.Second; }
      public static int Called(int x) { Log.Trace = 0; var t = new Calls(x); return t.First * 1000 + t.Second * 100 + Log.Trace; }
      public static int Owns(int x) { var o = new Own(x); var a = new Again(x); return o.B * 100 + a.A * 10 + a.B; }
      public static int Divided(int a, int b) { var q = new Quotient(a, b); return q.Q * 10 + q.R; }
      public static int Based(int a) { var p = new Part(3, a); return p.Get() * 10 + p.Count; }
      public static int Shapes(int a) { Shape s = new Shape(); Shape d = new Disc(a); return (s.Kind() * 10 + d.Kind()) * 10 + d.Id + s.Zero; }
      public static int Returns(int a) { var e = new Early(a); return e.A * 10 + e.B; }
      public static int Dropped(int a) { new Size(a, Log.Add(1)); new Total(a, a); return a; }
      public static bool Asked(int a) { if (new Size(a, 2).Min == 1) return true; if (Maybe(a == 0) == new Size(1, 2)) return true; while (new Size(a, 1) == Maybe(false)) return true; return new Size(a, 3) == null; }
      public static int Missing(bool none) => Width(Maybe(none));
    }
    """;

  /// <summary>Calls of the module, one of them on <c>null</c>.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { 0, 1, 7 }.SelectMany(a => new[] { "Sizes", "Nested", "NoSize", "Trace", "Called", "Owns", "Based", "Shapes", "Returns", "Dropped", "Asked" }.Select(method => new PrototypeCall(method, [a]))),
    new("Orders", [1, 2]), new("ArgumentOrder", []), new("Sum", [3, 4]), new("Zeros", [true]), new("Zeros", [false]), new("Divided", [9, 2]), new("Missing", [false]), new("Missing", [true])
  ];

}
