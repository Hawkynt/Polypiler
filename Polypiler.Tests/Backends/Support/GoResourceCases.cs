using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Resources of every kind for the Go backend (#3653): a class, one others derive from, an inherited, an overridden
/// and an explicit <c>Dispose</c>, an interface, <c>null</c>; scopes in branches, loops, handlers and closures; and
/// <c>finally</c> blocks of one call. Each call returns the order in which the resources were made and disposed.
/// </summary>
internal static class GoResourceCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;

    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
    }

    public class Plain : IDisposable {
      public int Id;
      public Plain(int id) { this.Id = id; Log.Add(id); if (id == 9) throw new Exception("made"); }
      public void Dispose() { Log.Add(this.Id); if (this.Id == 8) throw new Exception("disposed"); }
      public int Next() => ++this.Id;
    }

    public sealed class Inherited : Plain { public Inherited(int id) : base(id) { } }

    public abstract class Base : IDisposable {
      public int Id;
      protected Base(int id) { this.Id = id; }
      public abstract void Dispose();
    }

    public class First : Base {
      public First(int id) : base(id) { }
      public override void Dispose() { Log.Add(1); Log.Add(this.Id); }
    }

    public sealed class Second : First {
      public Second(int id) : base(id) { }
      public override void Dispose() { Log.Add(2); base.Dispose(); }
    }

    public sealed class Hidden : IDisposable {
      public int Id;
      public Hidden(int id) { this.Id = id; }
      void IDisposable.Dispose() { Log.Add(3); Log.Add(this.Id); }
      public void Dispose(int id) { Log.Add(4); }
    }

    public static class Resources {
      private static Plain Make(int k) => k > 0 ? new Plain(k) : null;
      private static Base Any(int k) { if (k > 2) return new Second(k); if (k > 0) return new First(k); return null; }
      private static IDisposable Some(int k) { if (k > 4) return new Hidden(k); if (k > 2) return Any(k); if (k > 0) return new Inherited(k); return null; }
      private static int Traced(int value) => Log.Trace * 100 + value;

      private static int Hold(int k) { using var r = Make(k); return Log.Add(5); }
      private static int HoldAny(int k) { using var r = Any(k); return Log.Add(5); }
      private static int HoldSome(int k) { using (Some(k)) { return Log.Add(5); } }
      private static int HoldHidden(int k) { using var r = new Hidden(k); r.Dispose(1); return Log.Add(5); }
      private static int Value(int k) { using var r = new Plain(k); return r.Next(); }
      private static int Branch(int k) { if (k > 2) { using var r = new Plain(k); Log.Add(5); return 1; } else if (k > 1) { using var q = Any(k); Log.Add(6); } else { using var s = Some(k); using var t = Make(1); return 3; } return 2; }

      public static int Held(int k) { Log.Trace = 0; return Traced(0 * Hold(k)); }
      public static int HeldAny(int k) { Log.Trace = 0; return Traced(0 * HoldAny(k)); }
      public static int HeldSome(int k) { Log.Trace = 0; return Traced(0 * HoldSome(k)); }
      public static int HeldHidden(int k) { Log.Trace = 0; return Traced(0 * HoldHidden(k)); }
      public static int Branches(int k) { Log.Trace = 0; int value = Branch(k); return Traced(value); }

      // The value of a return is computed before the resource is disposed.
      public static int Valued(int k) { Log.Trace = 0; int value = Value(k); return Traced(value); }

      // Every way out of a scope in a loop.
      public static int Loop(int k) {
        Log.Trace = 0;
        for (int i = 1; i < 6; ++i) {
          using var r = new Plain(i);
          if (i == k) break;
          if (i == k - 1) continue;
          if (k == 9 && i == 3) return Traced(7);
          Log.Add(0);
        }
        return Traced(1);
      }

      // The constructor, the body, Dispose: whichever throws, what was acquired is disposed once.
      public static int Throws(int a, int b, int k) {
        Log.Trace = 0;
        int code = 0;
        try {
          using var r = new Plain(a);
          using var q = new Plain(b);
          code = 10 / k;
        } catch (Exception e) {
          code = e.Message == "made" ? 50 : e.Message == "disposed" ? 60 : 70;
        }
        return Traced(code);
      }

      private static int Written(int k) {
        var r = new Plain(k);
        try { return Log.Add(5); } finally { r.Dispose(); }
      }

      private static int Tested(int k) {
        var r = Make(k);
        try { return Log.Add(5); } finally { if (r != null) r.Dispose(); }
      }

      private static int Replaced(int k) {
        var r = new Plain(k);
        try { r = new Plain(k + 1); return Log.Add(5); } finally { r.Dispose(); }
      }

      private static int Late(int k) {
        var r = Make(k);
        try { return Log.Add(5); } finally { r.Dispose(); }
      }

      public static int Finally(int k) {
        Log.Trace = 0;
        int value = 0;
        try { value = Written(k) + Tested(k) + Replaced(k); value += Late(k - 1); } catch (Exception) { value = 99; }
        return Traced(value) % 100000007;
      }

      public static int Closure(int k) {
        Log.Trace = 0;
        Func<int, int> f = x => { using var r = new Plain(x); return Log.Add(5); };
        int value = f(k) + f(k + 1);
        return Traced(value);
      }
    }
    """;

  /// <summary>The calls compared with .NET.</summary>
  public static readonly IReadOnlyList<PrototypeCall> Calls = [
    .. new[] { "Held", "HeldAny", "HeldSome", "HeldHidden", "Branches", "Valued" }.SelectMany(method => Enumerable.Range(0, 7).Select(k => new PrototypeCall(method, [k]))),
    .. new[] { 1, 2, 4, 7, 9 }.Select(k => new PrototypeCall("Loop", [k])),
    .. new[] { (1, 2, 5), (1, 2, 0), (1, 9, 5), (9, 2, 5), (8, 2, 5), (1, 8, 5), (8, 8, 5), (8, 2, 0), (8, 9, 5) }.Select(each => new PrototypeCall("Throws", [each.Item1, each.Item2, each.Item3])),
    .. new[] { 1, 2 }.Select(k => new PrototypeCall("Finally", [k])),
    new PrototypeCall("Closure", [2])
  ];

}
