using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Values the statement behind them reads once, for the Go backend (#4416): beside calls that write what the value or
/// another part of the statement is read from, behind conditions, in the head of loops, and beside another trap.
/// </summary>
internal static class GoReadOnceCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System.Collections.Generic;
    public static class Once {
      public class Node { public int N = 1; public int[] Words = new int[] { 3, 1, 4, 1 }; public List<int> Items = new List<int>(); public Node Next;
        public int Step(int by) { N += by; return N; }
        public int[] Fresh(int n) { N++; return new int[] { n, N, n + N }; } }
      private static int _count;
      private static int Tick(int n) { _count = _count * 3 + n; return _count; }
      private static int Mixed(int a, int b, int c) { return a * 10007 + b * 101 + c; }
      private static int Put(int[] a, int at, int by) { a[at] += by; return a[at]; }
      private static int Sum(int[] a) { var s = 0; foreach (var x in a) s = s * 7 + x; return s; }
      private static int[] Copy(int[] a) { var c = new int[a.Length]; for (var i = 0; i < a.Length; ++i) c[i] = a[i]; return c; }
      public static int Field(int n) { var h = new Node(); return Mixed(h.N, h.Step(n), h.N) + h.Step(1) * h.N - h.N; }
      public static int Behind(int n) { var h = new Node(); return Mixed(h.Step(n), h.N, h.Step(2)) + (h.N + h.Step(n)); }
      public static int Element(int n) { var h = new Node(); var w = h.Words; return Mixed(w[n & 3], Put(w, 1, 9 + n), w[1]) + (w[1] ^ Put(w, 2, n)); }
      public static int Globals(int n) { _count = n; return Mixed(_count, Tick(1), _count) + Mixed(Tick(2), Tick(3), _count); }
      public static int Named(int n) { _count = 0; var a = new int[] { Tick(1), Tick(n), Tick(2) }; var temp = Copy(a); a[0] = 50; var held = temp; held[1] += 4; return Sum(a) * 31 + Sum(temp); }
      public static int Kept(int n) { var h = new Node(); h.Words = Copy(h.Words); var old = h.Words; h.Words = Copy(old); h.Words[n & 3] = 8; old[3] = 7; return Sum(h.Words) * 3 + Sum(old); }
      public static int Choice(int n) { _count = 0; var r = n > 1 && Tick(5) > 3 ? 1 : 2; if (n > 0 || Tick(7) == 7) r += 10; return Mixed(r, _count, n); }
      public static int Guarded(int n) { var a = new int[] { 5, 6 }; return n < 2 && a[n] > 5 ? 1 : 0; }
      public static int Heads(int n) { var h = new Node(); var s = 0; foreach (var x in h.Fresh(n)) { h.N += x; s = s * 5 + x + h.N; } switch (h.Step(n) & 3) { case 0: s += 1; break; case 1: s += 2; break; default: s += 3; break; } return s; }
      public static int First(int n) { var a = new int[2]; var h = n > 2 ? null : new Node(); try { return Mixed(a[n], 6 / (n - 1), h.N); } catch (System.IndexOutOfRangeException) { return 1; } catch (System.DivideByZeroException) { return 2; } }
      public static int Written(int n) { _count = 0; var a = new int[2]; try { return Mixed(Tick(4), a[n], Tick(5)); } catch (System.IndexOutOfRangeException) { return _count; } }
      public static int Captured(int n) { var k = n; System.Func<int> step = () => { k += 3; return k; }; return Mixed(k, step(), k) + (step() - k); }
      public static double Rounded(double x) { var p = x * x; var q = p - 0.1 * x; return q * x + p; }
      public static int Chain(int n) { var h = new Node(); h.Next = new Node(); h.Next.N = n; return Mixed(h.Next.N, h.Next.Step(2), Sum(Copy(h.Next.Fresh(n)))); }
      public static int Lists(int n) { var h = new Node(); h.Items.Add(n); h.Items.Add(h.Items[0] + h.Step(1)); var l = new List<int>(h.Items); h.Items.Add(Sum(l.ToArray())); return h.Items[2] * 10 + h.Items.Count + l.Count; }
    }
    """;

  /// <summary>The calls: every method with values on both sides of each limit.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Field", "Behind", "Element", "Globals", "Named", "Kept", "Choice", "Heads", "Captured", "Chain", "Lists" }.SelectMany(method => new[] { 0, 1, 2, 7 }.Select(value => new PrototypeCall(method, [value]))),
    .. new[] { "Guarded", "First", "Written" }.SelectMany(method => new[] { 0, 1, 2, 3 }.Select(index => new PrototypeCall(method, [index]))),
    .. new[] { 0.0, 0.1, 1.1, 1e160 }.Select(number => new PrototypeCall("Rounded", [number]))
  ];

}
