using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Indexes computed on 64 bits and checked to be an <c>int</c> (#3461): inside, at both ends, one outside, and outside
/// an <c>int</c>, where they would be inside once cut to 32 bits; made a <c>double</c> on the way (#3507); with values to store that write, panic or only read.
/// </summary>
internal static class GoIndexCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;

    public static class S {
      static int _count;

      static int Next(int k) { _count = _count + 1; return k + 1; }

      static int Same(int k) => k ^ 3;

      static int Read(int[] a, List<int> l, long at) => a[checked((int)at)] * 100 + l[checked((int)at)];

      static int Unsigned(int[] a, long at) => a[checked((int)(uint)at)] + a[checked((int)(ulong)at)];

      static int Float(int[] a, List<int> l, long at) => a[checked((int)(double)at)] * 10 + l[checked((int)(double)at)] + checked((byte)(double)at);

      static int Write(int[] a, List<int> l, long at, int k) {
        a[checked((int)at)] = Same(k);
        l[checked((int)at)] = Same(k) + 1;
        a[checked((int)at)] ^= k;
        a[checked((int)at)]++;
        return a[0] * 1000 + a[1] * 100 + a[3] * 10 + l[1];
      }

      static int Called(int[] a, long at, int k) { a[checked((int)at)] = Next(k); return a[1]; }

      static int Listed(List<int> l, long at, int k) { l[checked((int)at)] = Next(k); return l[1]; }

      static int Divided(int[] a, long at, int k) { a[checked((int)at)] = Next(k) / k; return a[1]; }

      static int Ends(int[] a, List<int> l) => a[a.Length - 1] * 10 + l[l.Count - 2];

      public static int Run(int way, int high, int low) {
        var a = new[] { 3, 5, 7, 9 };
        var l = new List<int> { 2, 4, 6, 8 };
        var at = high * 2147483648L + low;
        var got = 0;
        _count = 0;
        try {
          switch (way) {
            case 0: got = Read(a, l, at); break;
            case 1: got = Unsigned(a, at); break;
            case 2: got = Write(a, l, at, 5); break;
            case 3: got = Called(a, at, 5); break;
            case 4: got = Listed(l, at, 5); break;
            case 5: got = Divided(a, at, low); break;
            case 6: got = Float(a, l, at); break;
            default: got = Ends(a, l); break;
          }
        } catch (Exception) {
          got = -1;
        }

        return got * 10 + _count;
      }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's: every way with every index.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from way in Enumerable.Range(0, 8) from high in new[] { -2, -1, 0, 1, 2 } from low in new[] { -1, 0, 1, 3, 4 } select new PrototypeCall("Run", [way, high, low]),
    // 2^53 and the number behind it, which a double does not hold.
    .. from low in new[] { -1, 0, 1 } select new PrototypeCall("Run", [6, 4194304, low])
  ];

}
