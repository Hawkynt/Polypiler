using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Indexes checked to fit 32 bits in front of an element for the Go backend (#4195): appended or stored at, stepped, read,
/// with and without something the program can see between the check and the element.
/// </summary>
internal static class GoCheckedIndexCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System.Collections.Generic;
    public static class Checked {
      private static int _count;
      private static int Next(int n) { _count += n; return _count; }
      private static int Twice(int n) { return unchecked(n * 2); }
      private static int Sum(List<int> l) { var s = l.Count; foreach (var x in l) s = unchecked(s * 7 + x); return s; }
      private static List<int> Three() { var l = new List<int>(); l.Add(1); l.Add(2); l.Add(3); return l; }
      public static int Append(long n) { var l = Three(); var at = checked((int)(n + 1)); if (at == l.Count) l.Add(9); else l[at] = 5; return Sum(l); }
      public static int Behind(long n) { var l = Three(); var at = checked((int)n); var v = Twice((int)(n & 7)); if (v > 4) v -= 3; if (at == l.Count) l.Add(v); else l[at] = v; return Sum(l); }
      public static int Unsigned(ulong n) { var l = Three(); var at = checked((int)n); var v = (int)(n & 7); if (at == l.Count) l.Add(v); else l[at] = v; return Sum(l); }
      public static int Word(uint n) { var l = Three(); var at = checked((int)n); if (at == l.Count) l.Add(4); else l[at] = 6; return Sum(l); }
      public static int Step(long n) { var a = new int[4]; var at = checked((int)(n * 2)); a[at] += 3; a[at] ^= 1; return a[0] + a[2] * 10; }
      public static int Compared(long n) { var a = new int[4]; var at = checked((int)n); var v = 1; if (at < a.Length) v = 2; if (a.Length >= at) v += 4; if (at != a.Length) v += 8; return a[at] + v; }
      public static int Moved(long n) { var a = new int[4]; var at = checked((int)n); n = n + 1; a[at] = 7; return a[0] + a[1] * 10 + a[2] * 100 + a[3] * 1000 + (int)n; }
      public static int Seen(long n) { _count = 0; var a = new int[4]; try { var at = checked((int)n); _count = 5; a[at] = 1; } catch { return _count * 10; } return _count; }
      public static int Called(long n) { _count = 0; var a = new int[4]; try { var at = checked((int)n); var v = Next(3); a[at] = v; } catch { return _count * 10; } return _count + a[0]; }
      public static int Kept(long n) { var v = 1; var a = new int[4]; try { var at = checked((int)n); v = 2; a[at] = v; } catch { return v * 10; } return v; }
      public static int Path(long n) { var a = new int[4]; var at = checked((int)n); if (n < 0) a[at + 1] = 3; else if (n < 9) a[0] = 4; return a[0] + a[1]; }
    }
    """;

  /// <summary>The calls: indexes on both sides of 0, of the length and of 32 bits.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Append", "Behind", "Step", "Compared", "Moved", "Seen", "Called", "Kept", "Path" }.SelectMany(method => new long[] { -4294967296L, -2147483649L, -2, -1, 0, 1, 2, 3, 4, 2147483647L, 2147483648L, 4294967296L }.Select(value => new PrototypeCall(method, [value]))),
    .. new ulong[] { 0, 2, 3, 4, 2147483648UL, 4294967296UL, 18446744073709551615UL }.Select(value => new PrototypeCall("Unsigned", [value])),
    .. new uint[] { 0, 2u, 3u, 4u, 2147483647u, 2147483648u, 4294967295u }.Select(value => new PrototypeCall("Word", [value]))
  ];

}
