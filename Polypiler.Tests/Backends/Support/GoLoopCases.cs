using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Loops over collections for the Go backend, in C# the C# compiler builds as well, whose results are the expected ones:
/// lists and maps changed behind the last step of a checked loop, and functions of the module called in one (#4439), lists cut into parts (#4465), variables that get a new collection (#4479),
/// lists a function called in the loop fills (#4482), copies made for the loop (#4899);
/// dictionaries and sets that lose keys, in the order of .NET's slots (#4441); tuples compared with literals (#4440).
/// </summary>
internal static class GoLoopCases {

  /// <summary>Loops no step of which sees a change.</summary>
  public const string Changes = """
    using System;
    using System.Collections.Generic;
    public static class Changes {
      public static int Steps(int n) { var fs = new List<Func<int, int>>(); for (var i = 0; i < 4; ++i) { var j = i; fs.Add(x => x * j + 1); } var s = n; foreach (var f in fs) s = s * 3 + f(s); return s; }
      private static int Twice(int x) => x * 2;
      public static int Named(int n) { var fs = new List<Func<int, int>>(); fs.Add(Twice); fs.Add(x => x - 7); fs.Add(Twice); foreach (var f in fs) n = f(n); return n; }
      public static int Counted(int n) { var seen = new List<string>(); Action<int, int> note = (a, b) => seen.Add(a > b ? "x" : "yy"); var l = new List<int>(); l.Add(n); l.Add(3); l.Add(-1); foreach (var x in l) note(x, n - 1); var s = 0; foreach (var t in seen) s = s * 10 + t.Length; return s; }
      public static int[] Break(int[] a, int n) { var l = new List<int>(a); foreach (var x in l) { if (x == n) { l.Add(x * 2); break; } } return l.ToArray(); }
      public static int[] At(int[] a, int n) { var l = new List<int>(a); var i = 0; foreach (var x in l) { if (x == n) { l.RemoveAt(i); l.Insert(0, 99); break; } i++; } return l.ToArray(); }
      private static bool Take(List<int> l, int n) { foreach (var x in l) if (x > n) { l[0] = x; l.Add(n); return true; } return false; }
      public static int[] Return(int[] a, int n) { var l = new List<int>(a); var b = Take(l, n) || Take(l, n - 5); l.Add(b ? 1 : 0); return l.ToArray(); }
      private static int Thrower(List<int> l, int n) { foreach (var x in l) { if (x == n) { l.Clear(); throw new InvalidOperationException("found"); } } return l.Count; }
      public static int Throw(int[] a, int n) { var l = new List<int>(a); try { return Thrower(l, n); } catch (InvalidOperationException) { return -1 - l.Count; } }
      public static int[] Deep(int[] a, int n) { var l = new List<int>(a); foreach (var x in l) { if (x > 0) { if (x % 2 == 1) n += x; else if (x > n) { foreach (var y in a) l.Add(y); break; } else n--; } } l.Add(n); return l.ToArray(); }
      public static int Map(int n) { var d = new Dictionary<int, int>(); d[1] = 5; d[2] = 6; d[3] = n; foreach (var p in d) if (p.Value == n) { d[p.Key + 10] = 1; break; } var s = 0; foreach (var p in d) s = s * 100 + p.Key + p.Value; return s; }
      public static int[] Own(int[] a, int n) { var l = new List<int>(a); var r = new List<int>(l); foreach (var x in l) { var o = new List<int>(); o.Add(x); foreach (var y in o) r.Add(y + n); if (x > n) r.Insert(0, x); else r[r.Count - 1] = n; if (r.Count > 7) r.Clear(); } return r.ToArray(); }
      private static List<int> Doubled(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(x * 2); return r; }
      public static int[] Called(int[] a, int n) { var l = new List<int>(a); var r = new List<int>(); foreach (var x in l) foreach (var y in Doubled(l)) if (y > x + n) r.Add(y - x); return r.ToArray(); }
      public static int Inverse(int n) { var d = new Dictionary<int, int>(); d[1] = n; d[2] = 6; d[n] = 4; var r = new Dictionary<int, int>(); var h = new HashSet<int>(); foreach (var p in d) { r[p.Value] = p.Key; h.Add(p.Key % 3); } var s = h.Count; foreach (var p in r) s = s * 10 + p.Key - p.Value; return s; }
      public static int Counter(int n) { var r = new List<int>(); r.Add(n); r.Add(7); r.Add(n + 2); for (var i = 0; i < r.Count; ++i) r[i] = 1; var s = 0; for (var i = 0; i < r.Count; ++i) { s = s * 10 + r[i]; if (r.Count < 6) r.Add(i); r[i] = i + 2; s += r[i]; } return s; }
      public static int Looked(int n) { var d = new Dictionary<int, int>(); d[4] = 3; d[n] = 8; var s = 0; if (d.ContainsKey(4)) { s += d[4]; d[4] = s + n; s = s * 10 + d[4]; } if (d.TryGetValue(n, out var v)) { d[n] = v + 1; s = s * 10 + d[n]; } return s; }
      private static int Grown(List<int> l) { l.Add(l.Count); return l.Count; }
      public static int Operands(int n) { var r = new List<int>(); r.Add(n); var s = 0; for (var i = 0; i < r.Count && i < 5; ++i) s = s * 10 + r[i] + r.Count; r.Add(3); r.Add(r[0] + r.Count); return s * 100 + r[2] + r.Count * Grown(r); }
      private static List<List<int>> Cut(List<int> l, int k) { var all = new List<List<int>>(); var part = new List<int>(); foreach (var x in l) { if (part.Count == k) { all.Add(part); part = new List<int>(); } part.Add(x); } if (part.Count > 0) all.Add(part); return all; }
      public static int[] Parts(int[] a, int n) { var l = new List<int>(a); var r = new List<int>(); foreach (var part in Cut(l, n)) { r.Add(-part.Count); foreach (var x in part) r.Add(x); } foreach (var x in l) { var o = new List<int>(); _held = o; o.Add(x + n); r.Add(_held[0]); r.Add(Kept(x)); } return r.ToArray(); }
      private static List<int> _held;
      private static int Kept(int x) { var r = new List<int>(); _held = r; r.Add(x); r.Add(x); return _held.Count * 10 + _held[0]; }
      private static void Put(List<int> o, int x) { o.Add(x); if (x % 3 == 0) Put(o, x + 1); }
      private static void Flush(List<int> run, List<int> o) { if (run.Count == 0) return; o.Add(-run.Count); foreach (var x in run) o.Add(x); run.Clear(); }
      private static void Copy(List<int> a, List<int> b, int k) { foreach (var x in a) b.Add(x * k); if (k > 1) Copy(b, new List<int>(), k - 1); b.Add(k); }
      public static int[] Helped(int[] a, int n) { var l = new List<int>(a); var o = new List<int>(); foreach (var x in l) { Put(o, x + n); o.Add(l.Count); } return o.ToArray(); }
      public static int[] Runs(int[] a, int n) { var run = new List<int>(); var o = new List<int>(); foreach (var x in a) { run.Add(x); if (run.Count > n || x == 9) Flush(run, o); } Flush(run, o); Copy(o, run, n); Flush(run, o); return o.ToArray(); }
      public static int[] Shared(int[] a, int n) { var run = new List<int>(); var o = new List<int>(); void Write() { foreach (var x in run) Put(o, x); run = new List<int> { n }; } foreach (var x in a) { run.Add(x); if (x > n) Write(); } Write(); Write(); return o.ToArray(); }
      public static int[] Renewed(int[] a, int n) { var l = new List<int>(a); var r = new List<int>(); foreach (var x in l) { r.Add(x); if (x >= n) { l = new List<int>(l); l.Add(x); if (l.Count > 6) l.RemoveAt(0); r.Add(l.Count); } else if (x > 1) { l = new List<int> { x, n }; l.Add(r.Count); } } foreach (var x in l) r.Add(-x); return r.ToArray(); }
      public static int RenewedMap(int n) { var d = new Dictionary<int, int>(); d[1] = n; d[2] = 6; d[n] = 4; var s = 0; foreach (var p in d) { s = s * 10 + p.Value; d = new Dictionary<int, int>(); d[p.Key] = s; d[9] = 1; } foreach (var p in d) s = s * 3 + p.Key + p.Value; return s; }
      public static int MapParts(int n) { var d = new Dictionary<int, int>(); d[1] = n; d[2] = 6; d[n] = 4; d[8] = 3; var all = new List<Dictionary<int, int>>(); var part = new Dictionary<int, int>(); foreach (var p in d) { if (part.Count == 2) { all.Add(part); part = new Dictionary<int, int>(); } part[p.Key] = p.Value; } all.Add(part); var s = 0; foreach (var q in all) { s = s * 10 + q.Count; foreach (var p in q) s = s * 7 + p.Key + p.Value; } return s; }
      public static int Set(int n) { var h = new HashSet<int>(); h.Add(4); h.Add(n); foreach (var x in h) if (x == n) { h.Add(77); break; } return h.Count; }
    }
    """;

  /// <summary>Loops over collections nothing but the method has, which call function values of a type that comes from outside as well (#4924).</summary>
  public const string Own = """
    using System;
    using System.Collections.Generic;
    public class Hook { public Func<int, int> Call; public Hook(Func<int, int> call) { Call = call; } public virtual int Next(int x) => x + 1; }
    public class Other : Hook { public Other() : base(x => x * 2) { } public override int Next(int x) => x - 5; }
    public static class Own {
      private static List<int> _seen = new List<int>();
      private static int See(int x) { _seen.Add(x); return _seen.Count; }
      public static int Calls(int n) { var all = new List<Func<int, int>> { See, new Hook(See).Next, new Other().Next }; all.Add(new Other().Call); _seen = new List<int>(); var s = n; foreach (var f in all) s = s * 3 + f(s); return s + all.Count; }
      public static int Nested(int n) { var h = n > 4 ? new Other() : new Hook(See); var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i * i); var s = 0; _seen = new List<int>(); foreach (var x in l) foreach (var y in l) s += h.Call(x) - h.Next(y); l.Add(s); return l.Count + s; }
      public static int Renewed(int n) { var h = new Hook(See); var l = new List<int> { n, 2, 3 }; _seen = new List<int>(); var s = 0; foreach (var x in l) { l = new List<int>(); s = s * 10 + h.Call(x) + l.Count; } return s; }
      public static int Keyed(int n) { var h = new Other(); var d = new Dictionary<int, int>(); d[1] = n; d[n] = 7; var u = new HashSet<int>(); u.Add(n); u.Add(3); var s = 0; foreach (var p in d) s = s * 3 + h.Call(p.Value) + p.Key; foreach (var x in u) s += h.Call(x); return s; }
    }
    """;

  /// <summary>The calls of <see cref="Own"/>.</summary>
  public static IReadOnlyList<PrototypeCall> OwnCalls { get; } = [.. new[] { "Calls", "Nested", "Renewed", "Keyed" }.SelectMany(method => new[] { 0, 1, 3, 6 }.Select(number => new PrototypeCall(method, [number])))];

  /// <summary>Dictionaries and sets keys are taken from.</summary>
  public const string Slots = """
    using System;
    using System.Collections.Generic;
    public static class Slots {
      private static void Add(Dictionary<int, int> d, int from, int to) { for (var i = from; i <= to; ++i) d[i] = i * i; }
      private static int Order(Dictionary<int, int> d) { var s = d.Count; foreach (var k in d.Keys) s = unchecked(s * 13 + k); foreach (var v in d.Values) s = unchecked(s * 7 + v); return s; }
      public static int Reused(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 3); d.Remove(1); d.Remove(3); Add(d, 4, n); return Order(d); }
      public static int All(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 5); for (var i = 5; i > 0; --i) d.Remove(i); var s = Order(d); Add(d, 20, n); return unchecked(s * 31 + Order(d)); }
      public static int Cleared(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 6); d.Remove(2); d.Remove(n); d.Clear(); var s = Order(d); Add(d, 7, 9); d.Remove(8); Add(d, 1, 3); return unchecked(s * 31 + Order(d)); }
      public static int While(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 8); var s = 0; foreach (var p in d) { s = s * 3 + p.Key; if (p.Key % n == 0) d.Remove(p.Key + 1); if (p.Key == 5) d.Remove(5); } Add(d, 30, 33); return unchecked(s + Order(d)); }
      public static int Emptied(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 8); d.Remove(4); var s = 0; foreach (var p in d) { s = s * 3 + p.Value; if (p.Key == n) d.Clear(); } return s * 10 + d.Count; }
      public static int Present(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 4); d.Remove(2); d[3] = 70; d[n] += 5; var s = d.ContainsKey(2) ? 1 : 0; if (d.Remove(n)) s += 2; if (d.Remove(n)) s += 4; if (d.TryAdd(n, 9)) s += 8; if (d.TryAdd(n, 11)) s += 16; int v; if (d.TryGetValue(n, out v)) s += v * 100; return unchecked(s * 1000 + Order(d)); }
      public static int Twice(int n) { var d = new Dictionary<int, int>(); Add(d, 1, 4); d.Remove(1); d.Add(n, 5); return Order(d); }
      public static string Names(int n) { var d = new Dictionary<string, int>(); d["b"] = 1; d["a"] = 2; d["c"] = 3; d.Remove(n == 0 ? "b" : n == 1 ? "a" : "z"); d["e"] = 4; d["f"] = 5; var s = ""; foreach (var p in d) s += p.Key + (char)('0' + p.Value); return s; }
      public static double Floats(double x) { var d = new Dictionary<double, double>(); d[double.NaN] = 1; d[0.0] = 2; d[x] = 3; d.Remove(double.NaN); d[-0.0] = 4; d[9.5] = 5; d[double.NaN] = 6; var s = 0.0; foreach (var p in d) s = s * 10 + p.Value; return s; }
      public static int Members(int n) { var h = new HashSet<long>(); for (var i = 0; i < 5; ++i) h.Add(i); h.Remove(n); h.Remove(0); h.Add(50); h.Add(60); var s = h.Contains(n) ? 1 : 0; foreach (var x in h) s = unchecked(s * 7 + (int)x); return s; }
    }
    """;

  /// <summary>Tuples in the clauses of statements.</summary>
  public const string Literals = """
    public static class Literals {
      private static (int, int) Parts(int a, int b) => (a / b, a % b);
      public static int If(int n) { var t = Parts(n, 5); if (t == (1, 2)) return 7; if (t != (0, 3) && n > 3) return 8; return t == (0, 3) ? 9 : 0; }
      public static int While(int n) { var t = Parts(n, 5); var s = 0; while (t != (0, 0)) { ++s; t = t.Item2 > 0 ? (t.Item1, t.Item2 - 1) : (t.Item1 - 1, 0); } return s; }
      public static int For(int n) { var s = 0; for (var t = (n, 0); t != (0, n); t = (t.Item1 - 1, t.Item2 + 1)) s += t.Item1 * 2 + t.Item2; return s; }
    }
    """;

  /// <summary>Loops over a copy made in their head (#4899), whose bodies change what was copied.</summary>
  public const string Copies = """
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public class Node { public int V; public List<Node> Below = new List<Node>(); public Node(int v) { this.V = v; } }
    public static class Copies {
      private static List<int> _all = new List<int>();
      private static List<int> Doubled(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(x * 2); return r; }
      private static void Drop(List<int> l, int x) { var i = l.IndexOf(x); if (i >= 0) l.RemoveAt(i); }
      private static int Text(List<int> l, int s) { foreach (var x in l) s = unchecked(s * 31 + x); return s; }
      public static int Add(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in new List<int>(l)) { l.Add(x + n); s = s * 3 + x; } return Text(l, s); }
      public static int Remove(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.ToList()) { if (x > n) Drop(l, x); s = s * 3 + x; } return Text(l, s); }
      public static int Everything(int[] a, int n) { var l = new List<int>(a); foreach (var x in new List<int>(l)) Drop(l, x); return Text(l, n); }
      public static int Clear(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.ToList()) { s = s * 3 + x; if (x == n) l.Clear(); l.Insert(0, x); } return Text(l, s); }
      public static int Overwrite(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in new List<int>(l)) { for (var i = 0; i < l.Count; ++i) l[i] = n; s = s * 3 + x; } return Text(l, s); }
      public static int Shift(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.ToList()) { l.RemoveAt(0); l.Add(n); l.Reverse(); s = s * 3 + x; } return Text(l, s); }
      public static int Array(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.ToArray()) { l[0] = n; l.Add(x); s = s * 3 + x; } return Text(l, s); }
      public static int Called(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in new List<int>(l)) { Drop(l, n); s = s * 3 + x; } return Text(l, s); }
      public static int Made(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in Doubled(l)) { l.Add(x); if (x == n) break; s = s * 3 + x; } return Text(l, s); }
      public static int Nested(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.ToList()) foreach (var y in l.ToList()) { if (x + y == n) Drop(l, y); s = unchecked(s * 3 + x - y); } return Text(l, s); }
      public static int Keys(int[] a, int n) { var d = new Dictionary<int, int>(); foreach (var x in a) d[x] = x * n; foreach (var k in new List<int>(d.Keys)) if (k % 2 == 0) d.Remove(k); else d[k + 10] = k; var s = d.Count; foreach (var x in a) s = s * 3 + (d.ContainsKey(x) ? d[x] : -1); return s; }
      public static int Members(int[] a, int n) { var h = new HashSet<int>(a); var s = 0; foreach (var x in new List<int>(h)) { h.Add(x + n); h.Remove(x - 1); s = s * 3 + x; } return s * 10 + h.Count; }
      public static int Filtered(int[] a, int n) { var l = new List<int>(a); var s = 0; foreach (var x in l.Where(v => v != n).ToList()) { l.Add(x); s = s * 3 + x; } return Text(l, s); }
      public static int Shared(int[] a, int n) { _all = new List<int>(a); var s = 0; foreach (var x in new List<int>(_all)) { _all.Add(x - n); s = s * 3 + x; } return Text(_all, s); }
      public static int Tree(int[] a, int n) { var top = new Node(n); foreach (var x in a) top.Below.Add(new Node(x)); foreach (var below in top.Below.ToList()) { if (below.V > n) { top.Below.RemoveAt(top.Below.IndexOf(below)); below.Below.Add(top); } else top.Below.Add(new Node(below.V + 1)); } var s = 0; foreach (var below in top.Below) s = s * 3 + below.V; return s; }
    }
    """;

  private static readonly int[][] _arrays = [[], [4], [1, 2, 3, 4, 5], [8, 6, 9, 6, 2]];

  /// <summary>The calls of <see cref="Changes"/>: the change at the first step, at the last, at one between and at none.</summary>
  public static IReadOnlyList<PrototypeCall> ChangeCalls { get; } = [
    .. new[] { "Steps", "Named", "Counted", "Map", "Set", "Inverse", "Counter", "Looked", "Operands", "MapParts", "RenewedMap" }.SelectMany(method => new[] { -2, 0, 4, 5, 6, 9 }.Select(number => new PrototypeCall(method, [number]))),
    .. new[] { "Break", "At", "Return", "Throw", "Deep", "Own", "Called", "Parts", "Renewed", "Helped", "Runs", "Shared" }.SelectMany(method => _arrays.SelectMany(array => new[] { 0, 1, 4, 5, 6, 8 }.Select(number => new PrototypeCall(method, [array, number]))))
  ];

  /// <summary>The calls of <see cref="Copies"/>: an empty source, one of one element and longer ones, each with a number in it and with none.</summary>
  public static IReadOnlyList<PrototypeCall> CopyCalls { get; } = [
    .. new[] { "Add", "Remove", "Everything", "Clear", "Overwrite", "Shift", "Array", "Called", "Made", "Nested", "Keys", "Members", "Filtered", "Shared", "Tree" }.SelectMany(method => _arrays.SelectMany(array => new[] { 0, 1, 4, 6 }.Select(number => new PrototypeCall(method, [array, number]))))
  ];

  /// <summary>The calls of <see cref="Slots"/>: no key taken, one and all of them; keys that are absent; one added twice.</summary>
  public static IReadOnlyList<PrototypeCall> SlotCalls { get; } = [
    .. new[] { "Reused", "Cleared", "While", "Emptied", "Twice", "Names", "Members" }.SelectMany(method => new[] { 1, 2, 3, 4, 6, 8 }.Select(number => new PrototypeCall(method, [number]))),
    .. new[] { 19, 20, 24, 25, 27 }.Select(number => new PrototypeCall("All", [number])),
    .. new[] { 1, 2, 3, 4, 9 }.Select(number => new PrototypeCall("Present", [number])),
    .. new[] { 0.0, 1.5, double.NaN, -0.0 }.Select(number => new PrototypeCall("Floats", [number]))
  ];

  /// <summary>The calls of <see cref="Literals"/>.</summary>
  public static IReadOnlyList<PrototypeCall> LiteralCalls { get; } = [.. new[] { "If", "While", "For" }.SelectMany(method => new[] { 0, 3, 5, 7, 12 }.Select(number => new PrototypeCall(method, [number])))];

}
