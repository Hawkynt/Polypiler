using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Prototype.Testing;

/// <summary>Function values that take or give a string that may be <c>null</c> (#4921), and strings that may be joined (#4922); what they give is what .NET gives.</summary>
internal static class GoNullFunctionCases {

  /// <summary>Functions, lambdas and methods as values of one type, some of which take or give <c>null</c>.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;
    public interface INamed { string Name(int n); int Size(string s); }
    public sealed class Full : INamed { public string Name(int n) => "p" + n; public int Size(string s) => s.Length; }
    public sealed class Gaps : INamed { public string Name(int n) => n % 2 == 0 ? null : "g" + n; public int Size(string s) => s == null ? -1 : s.Length * 3; }
    public class Giver { public Func<int, string> Give; public Giver(Func<int, string> give) { Give = give; } }
    public static class S {
      private static int _calls;
      private static string Maybe(int n) => n > 0 ? "m" + n : null;
      private static string Always(int n) => "a" + n;
      private static int Len(string s) => s == null ? -1 : s.Length;
      private static int Twice(string s) => s.Length * 2;
      private static Func<int, string> Choose(int k) { if (k == 0) return Maybe; if (k == 1) return Always; return n => n > 3 ? null : "l" + n; }
      public static string Called(int k, int n) { var f = Choose(k); var s = f(n); return s == null ? "none" : s; }
      public static int Measured(int k, int n) => Choose(k)(n).Length;
      public static int Taken(int k) { Func<string, int> f = Len; if (k == 1) f = Twice; if (k == 2) f = s => s == null ? 0 : s.Length + 7; if (k == 3) f = s => s.Length - 7; return f("abc") + f("d" + k); }
      public static string Listed(int n) { var all = new List<Func<int, string>> { Maybe, Always }; all.Add(k => k == 1 ? null : "x"); var t = ""; for (var i = 0; i < all.Count; ++i) { var s = all[i](n); t += s == null ? "-" : s; } return t; }
      public static string OfAnObject(int k, int n) { INamed o = k == 0 ? new Full() : new Gaps(); Func<int, string> f = o.Name; Func<string, int> g = o.Size; var s = f(n); return (s == null ? "null" : s) + g("ab"); }
      public static string OfAField(int n) { var o = new Giver(Maybe); var s = o.Give(n); o.Give = Always; return (s == null ? "-" : s) + o.Give(n); }
      public static int Dropped(int n) { Func<int, string> f = k => { _calls++; return k > 1 ? null : "d"; }; _calls = 0; f(n); f(0); return _calls; }
      public static int Compared(int n) { Func<int, string> f = Maybe, g = k => k > 2 ? null : "m1"; return (f(n) == g(n) ? 1 : 0) + (f(n) == null ? 2 : 0) + (g(n) == "m1" ? 4 : 0); }
      public static string OfAFunction(int n) { Func<int, Func<int, string>> f = a => b => a > b ? null : "n" + a + b; var s = f(n)(2); return s == null ? "x" : s; }
      public static string Plain(int n) => Maybe(n) == null ? "no" : Always(n);
    }
    """;

  /// <summary>The calls of <see cref="Source"/>.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from k in Enumerable.Range(0, 3) from n in new[] { 0, 1, 3, 4 } select new PrototypeCall("Called", [k, n]),
    .. from k in Enumerable.Range(0, 3) from n in new[] { 0, 3, 4 } select new PrototypeCall("Measured", [k, n]),
    .. Of("Taken", 0, 1, 2, 3), .. Of("Listed", 0, 1, 2),
    .. from k in Enumerable.Range(0, 2) from n in Enumerable.Range(1, 2) select new PrototypeCall("OfAnObject", [k, n]),
    .. Of("OfAField", 0, 1), .. Of("Dropped", 0, 2), .. Of("Compared", 0, 1, 2, 3), .. Of("OfAFunction", 1, 2, 3), .. Of("Plain", 0, 1)
  ];

  /// <summary>Strings that may be <c>null</c> and are joined as the empty text.</summary>
  public const string Joined = """
    public static class S {
      private static string Maybe(int n) => n > 0 ? "m" + n : null;
      public static string Two(int n) { string s = Maybe(n), t = "t"; return string.Join(", ", s, t); }
      public static string Same(int n) { var s = Maybe(n); return string.Join("-", s, "x", s); }
      public static string Every(int n) { string s = Maybe(n), t = Maybe(n - 1); return string.Join(", ", s, t); }
      public static string Measured(int n) { string s = Maybe(n), t = Maybe(n - 1); return string.Join(",", s, t) + t.Length; }
    }
    """;

  /// <summary>The calls of <see cref="Joined"/>.</summary>
  public static IReadOnlyList<PrototypeCall> JoinedCalls { get; } = [.. new[] { "Two", "Same", "Every", "Measured" }.SelectMany(name => Of(name, 0, 1, 2))];

  private static IEnumerable<PrototypeCall> Of(string method, params int[] arguments) => arguments.Select(argument => new PrototypeCall(method, [argument]));

}
