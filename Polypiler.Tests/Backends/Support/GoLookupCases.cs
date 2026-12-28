using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Lookups in dictionaries and sets for the Go backend (#3854): a test for a key with the reads behind it, whose map,
/// key and value stay as they are or change in between, for values of every kind.
/// </summary>
internal static class GoLookupCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System.Collections.Generic;
    public static class Lookups {
      public struct Pair { public int A; public int B; }
      public class Box { public int Value; public Dictionary<int, int> Map = new Dictionary<int, int>(); }
      private static Dictionary<int, int> Table() { var d = new Dictionary<int, int>(); d.Add(1, 10); d.Add(2, 20); return d; }
      public static int Both(int k) { var d = Table(); int r; if (d.TryGetValue(k, out var v)) r = v + 1; else r = v - 1; return r; }
      public static int Behind(int k) { var d = Table(); if (!d.TryGetValue(k, out var v)) return -7; v *= 2; return v; }
      public static int Zero(int k) { var d = Table(); if (d.TryGetValue(k, out var v)) { } return v; }
      public static int Twice(int k, int j) { var d = Table(); if (!d.TryGetValue(k, out var v)) return -1; if (!d.TryGetValue(j, out var w)) return -2; return v * 100 + w; }
      public static int Given(int k) { var d = Table(); var v = 5; if (d.TryGetValue(k, out v)) v++; return v; }
      public static int Count(int n) { var d = new Dictionary<string, int>(); for (var i = 0; i < n; ++i) { var key = i % 3 == 0 ? "a" : "b"; if (d.TryGetValue(key, out var c)) d[key] = c + 1; else d.Add(key, 1); } return (d.ContainsKey("a") ? d["a"] : 0) * 100 + (d.ContainsKey("b") ? d["b"] : -1); }
      public static int Choice(int k) { var d = Table(); var x = d.ContainsKey(k) ? d[k] * 3 : 4; return x + (d.ContainsKey(k) ? d[k] : 1); }
      public static int Returned(int k) { var d = Table(); return d.ContainsKey(k) ? d[k] + d[k] : -1; }
      public static int Plain(int k) { var d = Table(); return d.ContainsKey(k) ? d[k] : 0; }
      public static int Changed(int k) { var d = Table(); if (d.ContainsKey(k)) { d[k] = 7; return d[k]; } return 0; }
      public static int Removed(int k) { var d = Table(); if (d.ContainsKey(k)) { d.Remove(k); return d[k]; } return 0; }
      public static int OtherKey(int k) { var d = Table(); if (d.ContainsKey(k)) { var a = d[k]; k = 1; return a * 100 + d[k]; } return d[k]; }
      public static int OtherMap(int k) { var d = Table(); if (d.ContainsKey(k)) { d = new Dictionary<int, int>(); d[k] = 3; return d[k]; } return 0; }
      private static void Wipe(Dictionary<int, int> d) { d.Clear(); }
      public static int Called(int k) { var d = Table(); if (d.ContainsKey(k)) { Wipe(d); return d[k]; } return 0; }
      public static int Loop(int k) { var d = Table(); var s = 0; if (d.ContainsKey(k)) for (var i = 0; i < 3; ++i) { s += d[k]; d[k] = i; } return s; }
      public static int Added(int k) { var d = Table(); if (!d.ContainsKey(k)) d.Add(k, 3); return d.Count * 100 + d[k]; }
      public static int AddedOther(int k, int j) { var d = Table(); if (!d.ContainsKey(k)) d.Add(j, 3); return d.Count; }
      public static int Distinct(int n) { var s = new HashSet<int>(); var twice = 0; for (var i = 0; i < n; ++i) { if (s.Add(i * i % 7)) twice += 10; else twice++; } if (!s.Add(1)) twice += 1000; if (s.Contains(3)) twice += 5000; return twice; }
      public static int Structs(int k) { var d = new Dictionary<int, Pair>(); var p = new Pair(); p.A = 4; p.B = 5; d[1] = p; if (d.TryGetValue(k, out var q)) { q.A = 9; return q.A * 10 + d[1].A; } return q.A + q.B; }
      public static int Objects(int k) { var d = new Dictionary<int, Box>(); d[1] = new Box(); d[2] = null; if (d.TryGetValue(k, out var b)) { if (b == null) return -2; b.Value = 6; return d[k].Value; } return b == null ? -1 : 1; }
      public static bool Truth(int k) { var d = new Dictionary<int, bool>(); d[1] = true; d[2] = false; if (d.TryGetValue(k, out var b)) return !b; return b; }
      public static string Texts(int k) { var d = new Dictionary<int, string>(); d[1] = "one"; if (d.TryGetValue(k, out var s)) return s + "!"; return "none"; }
      public static int Field(int k) { var b = new Box(); b.Map[1] = 8; if (b.Map.ContainsKey(k)) return b.Map[k] + b.Map[k]; b.Map.Add(k, 2); return b.Map[k]; }
      public static int Closure(int k) { var d = Table(); if (d.ContainsKey(k)) { System.Func<int> f = () => d[k]; d[k] = 77; return f(); } return 0; }
      public static int Ok(int ok) { var d = Table(); var value = 3; if (d.ContainsKey(ok)) return d[ok] + value + ok; return value; }
      public static int Chain(int k) { var d = Table(); var s = new HashSet<int>(); s.Add(5); if (k == 0) return 0; else if (d.ContainsKey(k)) return d[k]; else if (s.Contains(k)) return 55; else return -1; }
      public static int Missing(int k) { var d = Table(); if (d.ContainsKey(k)) return 1; return d[k]; }
      public static double Rate(int k) { var d = new Dictionary<int, double>(); d[1] = 0.5; if (d.TryGetValue(k, out var x)) return x * 2; return x; }
      public static int Bytes(int n) { var d = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) { var b = (byte)(i * 171); if (d.ContainsKey(b & 3)) d[b & 3]++; if (d.ContainsKey(b)) d[b] = d[b] + 1; else d[b] = 1; if (d.ContainsKey(b)) { b++; if (d.ContainsKey(b)) d[b] += 5; } } var s = 0; for (var j = 0; j < 256; ++j) if (d.ContainsKey(j)) s = s * 7 + j + d[j]; return s; }
      public static int Lists(int k) { var d = new Dictionary<int, List<int>>(); if (!d.ContainsKey(k)) d[k] = new List<int>(); d[k].Add(4); if (d.ContainsKey(k)) { d[k].Add(5); return d[k].Count; } return 0; }
    }
    """;

  /// <summary>The calls: every method with keys that are present and keys that are not.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] {
      "Both", "Behind", "Zero", "Given", "Choice", "Returned", "Plain", "Changed", "Removed", "OtherKey", "OtherMap", "Called", "Loop", "Added", "Structs", "Objects",
      "Truth", "Texts", "Field", "Closure", "Ok", "Chain", "Missing", "Rate", "Lists"
    }.SelectMany(method => new[] { -1, 0, 1, 2, 3, 5 }.Select(key => new PrototypeCall(method, [key]))),
    .. new[] { "Count", "Distinct", "Bytes" }.SelectMany(method => new[] { 0, 1, 2, 4, 9 }.Select(count => new PrototypeCall(method, [count]))),
    .. new[] { "Twice", "AddedOther" }.SelectMany(method => new[] { (1, 2), (1, 5), (5, 1), (5, 6) }.Select(keys => new PrototypeCall(method, [keys.Item1, keys.Item2])))
  ];

}
