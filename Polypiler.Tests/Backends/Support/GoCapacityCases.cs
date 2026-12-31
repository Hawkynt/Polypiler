using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Lists whose appends are counted, for the Go backend (#3900, #4437): in a row, in loops of constants and over arrays, in
/// several loops, read and handed on in between, appended to under a condition, and left by a trap in the middle; loops that count down, and zeros stored into a new array.
/// </summary>
internal static class GoCapacityCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;
    public static class Capacities {
      public static int[] Mapped(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; ++i) l.Add(a[i] * 2); return l.ToArray(); }
      public static int[] Header(int[] a) { var l = new List<int>(); var n = a.Length; l.Add(n); if (n > 3) return l.ToArray(); l.Add(7); foreach (var x in a) { l.Add(x); l.Add(x ^ l[0]); } return l.ToArray(); }
      public static int[] Table(int seed) { var l = new List<int>(); for (var i = 0; i < 4; ++i) for (var j = 0; j <= 7; ++j) l.Add(seed * i + j); return l.ToArray(); }
      public static byte[] Words(uint[] a) { var l = new List<byte>(); for (var i = 0; i < a.Length; ++i) { l.Add((byte)a[i]); l.Add((byte)(a[i] >> 8)); l.Add((byte)(a[i] >> 16)); l.Add((byte)(a[i] >> 24)); } return l.ToArray(); }
      public static int[] Pairs(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i += 2) l.Add(a[i]); return l.ToArray(); }
      public static int[] Least(int[] a, int[] b) { var l = new List<int>(); var n = Math.Min(a.Length, b.Length); for (var i = 0; i < n; ++i) l.Add(a[i] - b[i]); return l.ToArray(); }
      public static int[] Outside(int[] a, int[] b) { var l = new List<int>(); for (var i = 0; i < a.Length; ++i) l.Add(a[i] - b[i]); return l.ToArray(); }
      public static int[] Upto(int n) { var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i); return l.ToArray(); }
      public static int[] Even(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; ++i) if (a[i] % 2 == 0) l.Add(a[i]); return l.ToArray(); }
      private static List<int> Kept(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; ++i) l.Add(a[i] + 1); return l; }
      public static int Grown(int[] a) { var l = Kept(a); var k = l; for (var i = 0; i < 20; ++i) k.Add(i); return l.Count * 100 + l[l.Count - 1]; }
      private static void Fill(List<int> l, int n) { for (var i = 0; i < n; ++i) l.Add(i); }
      public static int[] Handed(int n) { var l = new List<int>(); l.Add(1); l.Add(2); Fill(l, n); return l.ToArray(); }
      public static int Rows(int[] a) { var rows = new List<List<int>>(); for (var i = 0; i < a.Length; ++i) { var row = new List<int>(); for (var j = 0; j < 3; ++j) row.Add(a[i] * j); rows.Add(row); } var s = 0; foreach (var r in rows) s = s * 7 + r[1] + r[2] + r.Count; return s; }
      public static byte[] Bits(byte[] a) { var l = new List<byte>(); for (var i = 0; i < a.Length; ++i) for (var j = 7; j >= 0; --j) l.Add((byte)(a[i] >> j & 1)); return l.ToArray(); }
      public static int[] Reversed(int[] a) { var l = new List<int>(); for (var i = a.Length - 1; i >= 0; --i) l.Add(a[i]); return l.ToArray(); }
      public static int[] Last(int[] a) { var l = new List<int>(); for (var i = 3; i > 0; i -= 2) l.Add(a[i]); return l.ToArray(); }
      public static int[] Zeros(int n) { var l = new int[n]; for (var i = 0; i < n; ++i) l[i] = 0; if (n > 1) l[1] = 5; return l; }
      public static int[] Part(int n) { var l = new int[8]; for (var i = 0; i < 6; ++i) l[i] = 0; l[n] = 1; return l; }
      public static int[] Beyond(int n) { var l = new int[8]; for (var i = 0; i < 9; ++i) l[i] = 0; l[n] = 1; return l; }
      public static int[] Added(int n) { var l = new List<int>(); for (var i = 0; i < 8; ++i) l.Add(0); l[n] = 1; return l.ToArray(); }
    }
    """;

  private static readonly int[][] _arrays = [[], [5], [4, 9], [1, 2, 3], [8, 7, 6, 5, 4]];

  /// <summary>The calls: arrays without elements, with one and with several, one shorter than the other, and none at all.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Mapped", "Header", "Pairs", "Even", "Grown", "Rows", "Reversed", "Last" }.SelectMany(method => _arrays.Select(array => new PrototypeCall(method, [array]))),
    .. new[] { "Least", "Outside" }.SelectMany(method => _arrays.SelectMany(left => _arrays.Select(right => new PrototypeCall(method, [left, right])))),
    .. new[] { "Table", "Upto", "Handed", "Zeros", "Part", "Beyond" }.SelectMany(method => new[] { -1, 0, 1, 9 }.Select(number => new PrototypeCall(method, [number]))),
    // Inside the list only: outside one the trap has the text of an index of Go.
    new("Added", [0]), new("Added", [7]),
    new("Bits", [Array.Empty<byte>()]), new("Bits", [new byte[] { 0x81, 0x3C }]), new("Words", [Array.Empty<uint>()]), new("Words", [new[] { 0x12345678u, uint.MaxValue, 1u }])
  ];

}
