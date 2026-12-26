using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Iterators and loops over them for the Go backend (#3686), beside those of <see cref="SequenceFixtures"/>: every way
/// out of a loop, parameters an iterator writes, sources of every kind, and what a consumer changes while an iterator
/// waits; and generator objects of JavaScript that more than one loop goes on with.
/// </summary>
internal static class GoSequenceCases {

  /// <summary>The C# source: the C# compiler builds it as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;
    using System.Linq;

    public struct Pair { public int A; public int B; }

    public class Node {
      public int Value;
      public int[] Items;
      public Node Left;
      public Node Right;
      public Node(int value) { this.Value = value; this.Items = new int[value]; }
      public virtual IEnumerable<int> Walk() {
        if (this.Left != null) foreach (var v in this.Left.Walk()) yield return v;
        yield return this.Value;
        if (this.Right != null) foreach (var v in this.Right.Walk()) yield return v;
      }
      public IEnumerable<int> Values() { for (int i = 0; i < this.Items.Length; ++i) yield return this.Items[i]; }
      public IEnumerable<int> Lengths() {
        if (this.Items == null) yield break;
        yield return this.Items.Length;
        yield return this.Items == null ? -1 : this.Items.Length;
      }
    }

    public sealed class Twice : Node {
      public Twice(int value) : base(value) { }
      public override IEnumerable<int> Walk() { yield return this.Value; yield return this.Value; }
    }

    public static class Lazy {
      private static int _trace;
      private static int _limit;

      private static IEnumerable<int> Up(int n) { for (int i = 1; i <= n; ++i) yield return i; }
      private static IEnumerable<int> Traced(int n) { try { foreach (var v in Up(n)) yield return v; } finally { _trace = _trace * 10 + 9; } _trace = _trace * 10 + 8; }
      private static IEnumerable<int> Down(int n) { while (n > 0) yield return n--; }
      private static IEnumerable<int> Halved(int n, int by) { do { n /= by; yield return n; } while (n > 1); by = 0; }
      private static IEnumerable<int> Fields(Pair p) { for (; p.A < p.B; p.A++) yield return p.A; }
      private static IEnumerable<int> Closed(int n) { Func<int> next = () => { n = n - 1; return n; }; while (n > 1) yield return next(); }
      private static IEnumerable<int> Bounded() { for (int i = 0; i < _limit; ++i) yield return i; }
      private static IEnumerable<int> Counted(List<short> list) { for (int i = 0; i < list.Count; ++i) yield return list[i]; }
      private static IEnumerable<int> Doubled(int[] a) { for (int i = 0; i < a.Length; ++i) { yield return a[i]; yield return a[i] * 2; } }
      private static IEnumerable<string> Names(int n) { for (int i = 0; i < n; ++i) yield return i == 1 ? "one" : "more"; }
      private static IEnumerable<Pair> Pairs(int n) { var p = new Pair(); for (int i = 0; i < n; ++i) { p.A = i; p.B = i * i; yield return p; } }
      private static IEnumerable<byte[]> Blocks(byte[] data, int size) {
        for (int at = 0; at < data.Length; at += size) { var block = new byte[Math.Min(size, data.Length - at)]; Array.Copy(data, at, block, 0, block.Length); yield return block; }
      }
      private static IEnumerable<int> Chosen(int n) { switch (n) { case 0: yield break; case 1: yield return 7; break; default: foreach (var v in Up(n)) { if (v == 2) continue; if (v == 5) break; yield return v; } break; } yield return 99; }
      private static IEnumerable<int> Kept(IEnumerable<int> s, int skip) { foreach (var v in s) if (skip > 0) --skip; else yield return v; }
      private static IEnumerable<int> Failing(int n) { yield return 10 / n; yield return 10 / (n - 1); }

      private static int Out(int n, int k) {
        foreach (var v in Traced(n)) {
          if (v == k) return v * 100;
          foreach (var w in Up(v)) {
            if (w == 3) break;
            if (w == 2) continue;
            if (w + v == k + 4) return -w;
            _trace = _trace * 10 + w;
          }
          switch (v) { case 1: continue; case 4: break; default: _trace += 1; break; }
          _trace += 2;
        }
        return 1;
      }

      private static void Stop(int n, int k) { foreach (var v in Traced(n)) { if (v == k) return; _trace = _trace * 10 + v; } _trace = _trace * 10 + 7; }

      public static int Outs(int n, int k) { _trace = 0; int r = Out(n, k); return _trace % 1000000 * 1000 + r; }
      public static int Stops(int n, int k) { _trace = 0; Stop(n, k); return _trace; }

      public static int Tried(int n, int k) {
        _trace = 0;
        int sum = 0;
        foreach (var v in Traced(n)) {
          try { if (v == k) break; if (v == k + 1) continue; if (v == k + 2) return sum; sum += 12 / (v - 3); } catch (DivideByZeroException) { sum += 100; } finally { sum += 1000; }
          sum += 10000;
        }
        return sum * 100 + _trace % 100;
      }

      public static int Fails(int n) {
        int sum = 0;
        try { foreach (var v in Failing(n)) sum += v; } catch (DivideByZeroException) { sum += 1000; }
        return sum;
      }

      public static int Again(int n) {
        int sum = 0;
        var p = new Pair { A = 1, B = n };
        foreach (var s in new[] { 0, 1 }) {
          var all = s == 0 ? Down(n) : Closed(n);
          foreach (var v in all) sum = sum * 3 + v;
          foreach (var v in all) sum = sum * 5 + v;
        }
        var halves = Halved(n * 8, 2);
        var fields = Fields(p);
        var kept = Kept(Up(n), 2);
        foreach (var v in halves) sum += v;
        foreach (var v in halves) sum = sum * 2 + v;
        foreach (var v in fields) sum += v;
        foreach (var v in fields) sum = sum * 2 + v;
        foreach (var v in kept) sum += v;
        foreach (var v in kept) sum = sum * 2 + v;
        return sum * 10 + p.A;
      }

      // What the consumer changes while the iterator waits is seen behind the yield.
      public static int Changed(int n) {
        int sum = 0;
        _limit = n;
        foreach (var v in Bounded()) { sum += v; if (v == 1) _limit = 3; }
        var list = new List<short> { 1, 2, 3 };
        foreach (var v in Counted(list)) { sum = sum * 10 + v; if (list.Count > 1) list.RemoveAt(list.Count - 1); }
        var items = new[] { 1, 2, n };
        int at = 0;
        foreach (var v in Doubled(items)) { sum = sum * 3 + v; items[at / 2] += 5; ++at; }
        var node = new Node(n);
        foreach (var v in node.Values()) { sum = sum * 10 + v; node.Items = new int[1]; }
        node.Items = new int[3];
        foreach (var v in node.Lengths()) { sum = sum * 10 + v; node.Items = null; }
        return sum;
      }

      public static int Walked(int n) {
        var root = new Node(5);
        root.Left = new Node(2);
        root.Left.Right = new Twice(3);
        root.Right = new Node(8);
        root.Right.Left = new Node(6);
        int sum = 0;
        foreach (var v in root.Walk()) { if (v == n) break; sum = sum * 10 + v; }
        return sum;
      }

      public static int Kinds(int n) {
        int sum = 0;
        foreach (var name in Names(n)) sum = sum * 2 + name.Length;
        var pairs = new Pair[4];
        int at = 0;
        foreach (var p in Pairs(Math.Min(n, 4))) pairs[at++] = p;
        for (int i = 0; i < at; ++i) sum += pairs[i].A * 7 + pairs[i].B;
        foreach (var block in Blocks(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, n + 1)) sum = sum * 3 + block.Length * block[0];
        foreach (var v in Chosen(n)) sum = sum * 5 + v;
        IEnumerable<int> values = new[] { n, 2, 3 };
        foreach (var v in values) sum += v;
        foreach (var v in values) sum = sum * 2 + v;
        foreach (var v in Up(n)) sum++;
        return sum;
      }

      public static int Closures(int n) {
        var all = new Func<int>[3];
        int at = 0;
        foreach (var v in Up(3)) { int w = v * n; all[at++] = () => v * 10 + w; }
        int sum = 0;
        foreach (var f in all) sum = sum * 7 + f();
        return sum;
      }

      public static int Chains(int n) {
        var q = Up(n).Where(x => x % 2 == 1).Select(x => x * n);
        int sum = q.Sum() + q.Count();
        foreach (var v in q.Skip(1)) sum = sum * 3 + v;
        foreach (var v in q.Take(2)) sum = sum * 3 + v;
        return sum;
      }

      public static IEnumerable<int> Public(int n) { yield return n; }
    }
    """;

  /// <summary>Checked loops over lists that yield, in a module where no consumer may change such a list.</summary>
  public const string ListSource = """
    using System.Collections.Generic;

    public static class Lists {
      private static IEnumerable<int> Listed(List<int> list) { foreach (var x in list) if (x != 3) yield return x; }
      private static IEnumerable<int> Twice(IEnumerable<int> s) { foreach (var v in s) { yield return v; yield return v; } }

      public static int Sum(int n) {
        var list = new List<int> { 4, n };
        for (int i = 0; i < n; ++i) list.Add(i);
        int sum = 0;
        foreach (var v in Listed(list)) { var own = new List<int>(); own.Add(v); sum = sum * 3 + own[0] + own.Count; }
        foreach (var v in Twice(Listed(list))) { if (v == 5) break; sum = sum * 3 + v; }
        list.Add(sum % 100);
        foreach (var v in Listed(list)) sum = sum * 3 + v;
        return sum;
      }
    }
    """;

  /// <summary>The calls of <see cref="ListSource"/>.</summary>
  public static readonly IReadOnlyList<PrototypeCall> ListCalls = [.. new[] { 0, 1, 3, 7 }.Select(n => new PrototypeCall("Sum", [n]))];

  /// <summary>The calls compared with .NET.</summary>
  public static readonly IReadOnlyList<PrototypeCall> Calls = [
    .. new[] { (0, 1), (1, 9), (2, 1), (3, 2), (5, 9), (5, 1), (5, 4), (6, 5), (6, 0) }.SelectMany(each => new[] { "Outs", "Stops", "Tried" }.Select(method => new PrototypeCall(method, [each.Item1, each.Item2]))),
    .. new[] { 0, 1, 2 }.Select(n => new PrototypeCall("Fails", [n])),
    .. new[] { 1, 2, 5 }.Select(n => new PrototypeCall("Again", [n])),
    .. new[] { 0, 1, 2, 5, 9 }.SelectMany(n => new[] { "Changed", "Walked", "Kinds", "Closures", "Chains" }.Select(method => new PrototypeCall(method, [n])))
  ];

  /// <summary>Generator objects more than one loop goes on with; node is the oracle.</summary>
  public const string Script = """
    let trace = 0;

    function* up(n) {
      try {
        for (let i = 1; i <= n; i++)
          yield i;
      } finally {
        trace = trace * 10 + 9;
      }
    }

    function sum(g) {
      let s = 0;
      for (const v of g)
        s = s * 10 + v;
      return s;
    }

    function* both(g) {
      yield* g;
      yield 8;
      yield* g;
    }

    /** The second loop finds nothing, and the finally block ran once. */
    export function left(n) {
      trace = 0;
      const g = up(n);
      let s = 0;
      for (const v of g) {
        s = s * 10 + v;
        if (v === 2)
          break;
      }
      return (s * 10 + sum(g)) * 100 + trace;
    }

    /** The inner loop takes the values the outer one has not seen. */
    export function nested(n) {
      trace = 0;
      const g = up(n);
      let s = 0;
      for (const v of g) {
        s = s * 10 + v;
        for (const w of g)
          s = s * 10 + w;
      }
      return s * 100 + trace;
    }

    export function passed(n) {
      trace = 0;
      const g = up(n);
      return (sum(both(g)) * 10 + sum(g)) * 100 + trace;
    }

    /** Made and never looped over: nothing runs. */
    export function idle(n) {
      trace = 0;
      const g = up(n);
      return n > 2 ? sum(g) * 100 + trace : trace;
    }
    """;

  /// <summary>The calls compared with node.</summary>
  public static readonly IReadOnlyList<PrototypeCall> ScriptCalls = [.. new[] { 0.0, 1, 2, 4 }.SelectMany(n => new[] { "left", "nested", "passed", "idle" }.Select(method => new PrototypeCall(method, [n])))];

}
