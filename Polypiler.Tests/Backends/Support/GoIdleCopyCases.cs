using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Arrays and lists handed from one to the other, for the Go backend (#3906): made by the function that is called, kept
/// by a field, an element or another variable, written behind the copy, only read, and given back.
/// </summary>
internal static class GoIdleCopyCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;
    public sealed class Holder { public List<int> Kept = new List<int>(); public int[] Row = new int[2]; }
    public static class Copies {
      private static List<int> _last = new List<int>();
      private static int[] _table = new int[] { 3, 1, 4 };
      private static List<int> Made(int n) { var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i * 3); return l; }
      private static List<int> Remembered(int n) { var l = Made(n); _last = l; return l; }
      private static int[] Joined(int[] a, int[] b) { var r = new int[a.Length + b.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i]; for (var i = 0; i < b.Length; ++i) r[a.Length + i] = b[i]; return r; }
      private static int[] Table() { return _table; }
      private static List<int> With(List<int> l, int x) { l.Add(x); return l; }
      private static List<int> Twice(int n) { if (n > 4) return Twice(n / 2); return With(Made(n), n); }
      private static int[] Raised(int[] a) { for (var i = 0; i < a.Length; ++i) a[i] += 100; return a; }
      private static int Sum(int[] a) { var s = 0; for (var i = 0; i < a.Length; ++i) s = s * 5 + a[i]; return s; }
      private static int Digest(List<int> l) { var s = l.Count; for (var i = 0; i < l.Count; ++i) s = s * 7 + l[i]; return s; }
      private static int Counted(int[] a) { _last.Add(a.Length); _table[0] = _last.Count; return Sum(a); }

      public static int[] Fresh(int n) { var a = Made(n).ToArray(); if (a.Length > 0) a[0] = 9; return a; }
      public static int[] Chain(int n) { var a = Twice(n).ToArray(); return a; }
      public static int Known(int n) { var a = Remembered(n).ToArray(); if (a.Length > 0) a[0] = 77; return Digest(_last) + Sum(a); }
      public static int Listed(int[] a, int[] b) { var l = new List<int>(Joined(a, b)); l.Add(5); return Digest(l) + Sum(a); }
      public static int Shared(int n) { var l = new List<int>(Table()); l[0] = n; l.Add(n); return Digest(l) * 3 + Table()[0]; }
      public static int Given(int[] a) { var l = new List<int>(Raised(a)); l.Add(1); if (l.Count > 1) l[0] = 0; return Digest(l) + Sum(a); }
      public static int Passed(int n) { var l = Made(n); var a = With(l, 4).ToArray(); a[0] = 50; return Digest(l) * 3 + Sum(a); }
      public static int Block(int[] a) { var t = new int[4]; for (var i = 0; i < a.Length && i < 4; ++i) t[i] = a[i]; var l = new List<int>(t); l.Add(6); return Digest(l); }
      public static int BlockTwice(int[] a) { var t = new int[4]; for (var i = 0; i < a.Length && i < 4; ++i) t[i] = a[i]; var l = new List<int>(t); l[1] = 6; return Digest(l) + Sum(t); }
      public static int Rows(int n) { var t = new int[2]; var h = new List<List<int>>(); for (var i = 0; i < n; ++i) { t[0] = i; h.Add(new List<int>(t)); } var s = 0; foreach (var r in h) s = s * 3 + Digest(r); return s; }
      public static int Held(int n) { var h = new Holder(); h.Kept = Made(n); h.Row = h.Kept.ToArray(); if (n > 0) h.Row[0] = 8; return Digest(h.Kept) + Sum(h.Row); }
      public static int Reads(int[] a, int n) { var l = Made(n); var r = Joined(l.ToArray(), a); r[r.Length - 1] = 2; return Digest(l) + Sum(r); }
      public static int Wrapped(int[] a, int n) { var l = Made(n); for (var i = 0; i < 3; ++i) { var x = l.ToArray(); var y = new List<int>(Joined(x, a)); y.Add(i); l = y; } return Digest(l); }
      public static int Later(int n) { var l = Made(n); var x = l.ToArray(); if (l.Count > 0) l[0] = 40; return Sum(x) + Digest(l); }
      public static int Effect(int n) { var l = Made(n); _table[0] = 3; _last = l; var s = Counted(_last.ToArray()); return s * 3 + Digest(l) + _table[0]; }
      public static int Writes(int n) { var l = Made(n); var r = Raised(l.ToArray()); return Digest(l) + Sum(r); }
      public static int Appended(int n) { var l = Made(n); var x = l.ToArray(); l.AddRange(x); return Digest(l); }
      public static int Caught(int[] a, int n) { try { return Sum(Joined(Made(n).ToArray(), new List<int>(a).ToArray())); } catch (Exception) { return -1; } }
    }
    """;

  private static readonly int[][] _arrays = [[], [5], [4, 9, 2], [8, 7, 6, 5, 4]];

  private static readonly int[] _numbers = [0, 1, 2, 5, 9];

  /// <summary>The calls: arrays without elements, with one and with several, and the numbers that make such.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Fresh", "Chain", "Known", "Shared", "Passed", "Rows", "Held", "Later", "Effect", "Writes", "Appended" }.SelectMany(method => _numbers.Select(number => new PrototypeCall(method, [number]))),
    .. new[] { "Given", "Block", "BlockTwice" }.SelectMany(method => _arrays.Select(array => new PrototypeCall(method, [array.ToArray()]))),
    .. new[] { "Reads", "Wrapped", "Caught" }.SelectMany(method => _arrays.SelectMany(array => _numbers.Select(number => new PrototypeCall(method, [array, number])))),
    .. _arrays.SelectMany(left => _arrays.Select(right => new PrototypeCall("Listed", [left, right])))
  ];

}
