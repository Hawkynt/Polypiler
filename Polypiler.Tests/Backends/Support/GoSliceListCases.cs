using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Lists of one variable for the Go backend (#3853): built and returned, copied from an array, passed on, stored, captured,
/// made in every pass of a loop, given up for another list, and read by a handler behind the <c>return</c>; and lists private
/// functions hand each other (#4142): made, written, given another name, grown and replaced by the function they are passed to.
/// </summary>
internal static class GoSliceListCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System.Collections.Generic;
    public static class Slices {
      public class Holder { public List<int> Items; public int Sum() { var s = 0; foreach (var x in this.Items) s += x; return s; } }
      public static int[] Squares(int n) { var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i * i); return l.ToArray(); }
      private static List<int> Kept(int n) { var l = new List<int>(); for (var i = 0; i < n; ++i) l.Add(i + 1); return l; }
      public static int Use(int n) { var l = Kept(n); l.Add(9); return l.Count * 100 + l[l.Count - 1]; }
      public static int[] Copied(int[] a) { var l = new List<int>(a); l.Add(5); l[0] = 99; var r = l.ToArray(); return new[] { a[0], r[0], r.Length }; }
      public static int[] Elements(int x) { var l = new List<int> { 1, x, 3 }; l.Insert(1, 8); l.RemoveAt(0); l.RemoveAt(l.Count - 1); return l.ToArray(); }
      private static void Fill(List<int> l, int n) { for (var i = 0; i < n; ++i) l.Add(i); }
      public static int Passed(int n) { var l = new List<int>(); l.Add(7); Fill(l, n); return l.Count * 10 + l[l.Count - 1]; }
      public static int Stored(int n) { var l = new List<int>(); var h = new Holder(); h.Items = l; l.Add(n); h.Items.Add(2); return h.Sum() * 10 + l.Count; }
      public static int Closed(int n) { var l = new List<int>(); System.Action<int> add = x => l.Add(x); for (var i = 0; i < n; ++i) add(i * 2); return l.Count * 100 + (l.Contains(4) ? 1 : 0) + l.IndexOf(2) * 10; }
      public static int Rows(int n) { var rows = new List<List<int>>(); for (var i = 0; i < n; ++i) { var row = new List<int>(); row.Add(i); rows.Add(row); row.Add(i * 3); } var s = 0; foreach (var r in rows) s = s * 10 + r[0] + r[1] + r.Count; return s; }
      public static int Again(int n) { var l = new List<int>(); var k = l; if (n > 0) l = new List<int>(); l.Add(n); return k.Count * 10 + l.Count; }
      public static int Outside(int i) { var l = new List<int>(); l.Add(3); l.Add(4); l.Clear(); l.Add(6); return l[i]; }
      public static int[] Finally(int n) { var l = new List<int>(); try { l.Add(n); return l.ToArray(); } finally { l[0] = 100; } }
      public static int Order(int n) { var l = new List<int>(); System.Func<int> grow = () => { l.Add(1); return l.Count; }; l.Add(n); l.Add(grow()); return l.Count * 100 + l[l.Count - 1] * 10 + (l.Count + grow()); }
      public static byte[] Bytes(uint x) { var l = new List<byte>(); for (var i = 0; i < 4; ++i) l.Add((byte)(x >> (24 - 8 * i))); l.Add((byte)(x >> 24)); l.Add((byte)(x >> 16)); l.Add((byte)(x >> 8)); l.Add((byte)x); return l.ToArray(); }
      private static List<int> Turned(List<int> l) { var r = new List<int>(); for (var i = l.Count - 1; i >= 0; --i) r.Add(l[i] * 3 + i); return r; }
      private static int Digest(List<int> l) { var s = l.Count; foreach (var x in l) s = s * 7 + x; return s; }
      private static void Raise(List<int> l) { for (var i = 0; i < l.Count; ++i) l[i] += 10; }
      private static List<int> Deeper(List<int> l, int n) { if (n <= 0) return Turned(l); return Deeper(Turned(l), n - 1); }
      private static void Replace(ref List<int> l, int n) { l[0] = 50; if (n > 1) l = new List<int> { n, n }; l.Add(4); }
      public static int Rounds(int n) { var l = Kept(n); for (var i = 0; i < 4; ++i) l = Turned(l); Raise(l); return Digest(l); }
      public static int Recursed(int n) { var l = Kept(3); var r = Deeper(l, n); return Digest(r) * 3 + Digest(l); }
      public static int Named(int n) { var l = Kept(n); var k = l; Raise(k); k.Add(1); return Digest(l) + l.Count; }
      public static int Written(int n) { var l = Kept(n + 1); var k = l; k[0] = 8; Raise(l); return Digest(k) * 5 + Digest(l); }
      public static int Replaced(int n) { var l = Kept(2); var k = l; Replace(ref l, n); return Digest(l) * 5 + Digest(k); }
      public static int HeldOn(int n) { var h = new Holder(); h.Items = Kept(n); var l = h.Items; l.Add(6); return Digest(h.Items) + h.Sum(); }
    }
    """;

  /// <summary>The calls: every method without elements, with one and with several.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Squares", "Use", "Elements", "Passed", "Stored", "Closed", "Rows", "Again", "Finally", "Order", "Rounds", "Recursed", "Named", "Written", "Replaced", "HeldOn" }.SelectMany(method => new[] { 0, 1, 2, 5 }.Select(count => new PrototypeCall(method, [count]))),
    new("Outside", [0]),
    .. new[] { 0u, 0x12345678u, uint.MaxValue }.Select(word => new PrototypeCall("Bytes", [word])),
    new("Copied", [new[] { 1 }]), new("Copied", [new[] { 4, 5, 6 }]), new("Copied", [System.Array.Empty<int>()])
  ];

  /// <summary>Indexes outside the list, the second inside the capacity of its slice: Go's own panic, where .NET names the argument.</summary>
  public static IReadOnlyList<PrototypeCall> Outside { get; } = [new("Outside", [-1]), new("Outside", [1])];

}
