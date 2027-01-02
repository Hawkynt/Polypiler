using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Values with one store behind them for the Go backend (#4176): stores whose value, index or array a call changes, stores
/// that trap behind a call that writes, and assignments that are values themselves.
/// </summary>
internal static class GoStoredValueCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System.Collections.Generic;
    public static class Stored {
      public class Holder { public uint[] Words = new uint[4]; public List<int> Items = new List<int>(); public int At; public uint Last; }
      private static int _count;
      private static Holder _shared = new Holder();
      private static int Next(int n) { _count += n; return _count; }
      private static uint Replace(Holder h) { h.Words = new uint[] { 9, 8, 7, 6 }; h.At = 2; return 5; }
      private static int Swap(int n) { _shared = new Holder(); _shared.At = 7; _count = 2; return n; }
      public static uint Steps(uint x) { var w = new uint[4]; var z = x; for (var r = 0; r < 9; ++r) { var p = r & 3; z = w[p] = w[p] + (z >> 5 ^ x << 2); w[(p + 1) & 3] ^= z; } return w[0] ^ w[1] * 3 ^ w[2] * 5 ^ w[3] * 7; }
      public static uint Fields(uint x) { var h = new Holder(); h.Words[1] = h.Last = x * 3; h.Words[h.At] = h.Words[1] + 1; h.At = 3; h.Words[h.At] = h.Last ^ 1; return h.Words[0] * 3 + h.Words[3] + h.Last; }
      public static uint Moved(int n) { var h = new Holder(); var old = h.Words; h.Words[h.At] = Replace(h); if (n > 0) h.Words[h.At] = Replace(h) + 1; return old[0] * 1000 + h.Words[0] * 100 + h.Words[2] * 10 + (uint)h.At; }
      public static int Globals(int n) { _count = 0; _shared = new Holder(); var old = _shared; _shared.At = Swap(n); _shared.Items.Add(1); _shared.Words[_count] = (uint)Swap(n + 1); return old.At * 100 + _shared.At * 10 + (int)_shared.Words[2] + _shared.Items.Count; }
      public static int Indexed(int n) { _count = 0; var a = new int[8]; a[Next(1)] = Next(n); a[Next(1)] = a[1] + Next(1); var s = 0; for (var i = 0; i < 8; ++i) s = s * 3 + a[i]; return s; }
      public static int Behind(int n) { _count = 0; var a = new int[2]; try { a[n] = Next(5); } catch (System.IndexOutOfRangeException) { return _count * 100 + a[0]; } return _count * 10 + a[n]; }
      public static int First(int n) { _count = 0; var a = new int[2]; var b = new int[1]; try { a[n] = b[n - 1] / (n - 2); } catch (System.IndexOutOfRangeException) { return 1; } catch (System.DivideByZeroException) { return 2; } return 3 + a[n]; }
      public static int Lists(int n) { var h = new Holder(); for (var i = 0; i < 4; ++i) h.Items.Add(i * n); h.Items[1] = h.Items[2] + n; h.Items[h.Items.Count - 1] = h.At = h.Items[1] * 2; var s = h.At; foreach (var x in h.Items) s = s * 5 + x; return s; }
      public static int Narrow(int n) { var b = new byte[3]; b[0] = (byte)(1 << (n & 15)); b[1] = (byte)(b[0] + 255); int v = b[2] = (byte)(n * 77); return b[0] + b[1] * 256 + b[2] * 65536 + v; }
      public static int Captured(int n) { var k = 0; var a = new int[4]; System.Func<int> step = () => { k++; return k + n; }; a[k] = step(); a[k] = step() * 2; return a[0] + a[1] * 10 + a[2] * 100 + k * 1000; }
      private static int Mixed(int a, int b, int c) { return a * 10007 + b * 101 + c; }
      private static int Moves(Holder h, int n) { h.At += n; return h.At; }
      public static int Between(int n) { var h = new Holder(); _count = n; return Mixed(Moves(h, n), h.At, Moves(h, 2)) * 3 + Mixed(Next(3), _count, Next(n)); }
      public static int Trapped(int n) { _count = 0; var a = new int[2]; try { return Mixed(Next(4), a[n], Next(5)); } catch (System.IndexOutOfRangeException) { return _count; } }
    }
    """;

  /// <summary>The calls: every method with values on both sides of each limit.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Moved", "Globals", "Indexed", "Lists", "Narrow", "Captured", "Between" }.SelectMany(method => new[] { 0, 1, 7 }.Select(value => new PrototypeCall(method, [value]))),
    .. new[] { "Behind", "First", "Trapped" }.SelectMany(method => new[] { 0, 1, 2 }.Select(index => new PrototypeCall(method, [index]))),
    .. new[] { "Steps", "Fields" }.SelectMany(method => new[] { 0u, 1u, 0x9E3779B9u }.Select(word => new PrototypeCall(method, [word])))
  ];

}
