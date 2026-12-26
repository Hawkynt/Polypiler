using System;
using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Pointers for the Go backend (#3696), beside those of <see cref="PointerFixtures"/>: variables that move between
/// buffers, parameters read below their start, addresses that are passed on, sources that change while they are pinned.
/// </summary>
internal static class GoPointerCases {

  /// <summary>The C# source: the C# compiler builds it as well, whose results are the expected ones of <see cref="Calls"/>.</summary>
  public const string Source = """
    using System;

    public static unsafe class Kernels {
      private static byte[] _table = { 9, 8, 7, 6 };

      public static int Sum(short[] a) { fixed (short* p = a) { return Total(p, a.Length); } }
      private static int Total(short* p, int n) { int t = 0; for (int i = 0; i < n; i++) t += p[i]; return t; }

      // Read below its start, as a filter reads the samples in front of its block.
      private static void Residue(short* a, short* x, short* y, int m, int n) {
        for (int i = 0; i < n; i++) {
          int s = x[i] * a[0];
          for (int j = 1; j <= m; j++) s += a[j] * x[i - j];
          y[i] = (short)(s >> 3);
        }
      }

      public static short[] Residues(short[] a, short[] x) {
        var y = new short[x.Length - 2];
        fixed (short* pa = a, px = &x[2], py = y) Residue(pa, px, py, 2, y.Length);
        return y;
      }

      // A buffer on the stack with a history in front, and a pointer behind it.
      public static int Buffered(short[] x) {
        short* buffer = stackalloc short[4 + 8];
        short* now = buffer + 4;
        for (int i = 0; i < 4; i++) buffer[i] = (short)(i + 1);
        for (int i = 0; i < 8 && i < x.Length; i++) now[i] = x[i];
        int t = 0;
        for (int i = 0; i < 8; i++) t = t * 3 + now[i] + now[i - 4];
        return t;
      }

      // Variables that move from one buffer to another.
      public static int Swapped(int[] a, int[] b, int rounds) {
        fixed (int* pa = a, pb = b) {
          int* from = pa;
          int* to = pb;
          for (int r = 0; r < rounds; r++) {
            for (int i = 0; i < b.Length; i++) to[i] = from[i] * 2 + 1;
            int* t = from; from = to; to = t;
          }
          return from[0] * 100 + to[b.Length - 1];
        }
      }

      public static int Later(int[] a, int n) {
        int* memory = stackalloc int[3];
        memory[1] = 50;
        int t = 0;
        fixed (int* p = a) {
          int* q;
          if (n > 1) q = p + 1; else q = memory;
          for (int i = 0; i < 2; i++) { t += *q; q++; }
          t += q == p + 3 ? 1000 : 0;
          t += q != p ? 0 : 1;
        }
        return t;
      }

      public static int Null(int[] a, bool take) {
        fixed (int* p = a) {
          int* q = null;
          if (take) q = p;
          if (q == null) return -1;
          return q[0] + (p == null ? 100 : 0) + (null != q ? 10 : 0);
        }
      }

      // Addresses of variables: read and written, passed on, kept and moved.
      private static void Split(int v, int* high, int* low) { *high = v >> 16; *low = v & 0xFFFF; }
      public static int Outs(int v) { int h, l; Split(v, &h, &l); return h * 3 + l; }
      public static int Addressed(int x, int n) { int* p = &x; for (int i = 0; i < n; i++) { *p += i; x *= 2; } return *p + x; }
      public static int PassedParameter(int x) { int y = 7; Split(x, &x, &y); x += 1; return x * 10 + y; }
      public static int OneOf(int a, int b, bool first) { int* p = &b; if (first) p = &a; *p += 1; return *p * 100 + a + b; }
      public static uint FloatBits(float f) => *(uint*)&f;
      public static float BitsFloat(uint u) { float f; *(uint*)&f = u; return f; }
      public static ulong DoubleBits(double d) => *(ulong*)&d;
      public static double BitsDouble(ulong u) => *(double*)&u;
      public static int SameWidth(uint[] a) { fixed (uint* p = a) { int* q = (int*)p; q[1] = -5; return q[0]; } }
      public static float FloatsAt(int[] a, int i) { fixed (int* p = a) { float* f = (float*)p; f[i] = f[i] * 2; return f[i]; } }

      // Bytes read and written as wider numbers, stepped by their width.
      public static ulong Words(byte[] d) {
        ulong t = 0;
        fixed (byte* p = d) {
          ulong* w = (ulong*)p;
          ulong* end = w + d.Length / 8;
          while (w < end) { t = t * 31 + *w; w++; }
          byte* rest = (byte*)w;
          while (rest < p + d.Length) { t = t * 31 + *rest; rest++; }
          return t + (ulong)(end - (ulong*)p);
        }
      }
      public static byte[] Pack(int a, short b, double c) {
        var d = new byte[16];
        fixed (byte* p = d) { *(int*)p = a; *(short*)(p + 4) = b; *(double*)(p + 7) = c; ((sbyte*)p)[15] = -1; }
        return d;
      }

      // Sources: a field, a call, an array that is assigned while it is pinned.
      public static int Table(int i) { fixed (byte* p = _table) { return p[i] + p[0]; } }
      private static int[] Made(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = i * i; return a; }
      public static int OfCall(int n) { fixed (int* p = Made(n)) { return n == 0 ? (p == null ? 1 : 0) : p[n - 1]; } }
      public static int Reassigned(int[] a) { int t; fixed (int* p = a) { a = new int[] { 70 }; t = p[0]; *p = 5; } return t + a[0]; }
      public static int NullArray(int n) { int[] a = n == 0 ? null : new int[n]; fixed (int* p = a) { return p == null ? 1 : p[0] + 2; } }
      public static bool Twice(int[] a) { fixed (int* p = a) { fixed (int* q = &a[1]) { return p + 1 == q && p < q && q - p == 1 && p != q; } } }
      public static bool TwiceNull() { fixed (int* p = new int[0]) { fixed (int* q = new int[0]) { return p == q; } } }

      public static int View(byte[] d, int at) { fixed (byte* p = d.AsSpan(at)) { p[0] = 77; return p[1] + *(ushort*)(p + 1); } }
      public static int ReadView(byte[] d, int at) { ReadOnlySpan<byte> v = d.AsSpan(at, 4); fixed (byte* p = v) { byte* q = p + 1; q += 2; return *q + (p == null ? 1 : 0) + Bytes(p, 4); } }
      private static int Bytes(byte* p, int n) => n == 0 ? 0 : *p + Bytes(p + 1, n - 1);
      public static int Element(int[] a, int i) { fixed (int* p = &a[i]) { return *p; } }
      public static int First(int[] a) { fixed (int* p = &a[0]) { return 8; } }
      public static int Memory(int n) { int* p = stackalloc int[n]; for (int i = 0; i < n; i++) p[i] = i; int* q = p; return n > 2 ? q[2] : -1; }
      public static int Inner(int n) {
        int t = 0;
        int* last = null;
        for (int i = 0; i < n; i++) { int* m = stackalloc int[2]; m[1] = i + t; last = m + 1; t += *last; }
        return last == null ? -1 : t;
      }
      public static int Offsets(int[] a, uint u, int i) { fixed (int* p = a) { int* q = p + 2; return p[u] + q[-i] + *(q - 1) + (int)(q - p); } }
      public static int Same(int[] a) { fixed (int* p = a) { int* q = p; bool less = false; while (q <= p + a.Length - 1) { less = q >= p; q += 1; } return (less ? 1 : 0) + (int)(q - p); } }
      public static int Closed(int[] a) { int n = 2; Func<int> f = () => n * 2; fixed (int* p = a) { n++; return p[1] + f(); } }

      // One name for several pointers, and for several variables with an address.
      public static int Reused(int[] a, int[] b) { int t = 0; fixed (int* p = a) { int* q = p; q++; t += *q; } fixed (int* p = b) { int* q = p + 1; t += *q * 10 + p[0]; } return t; }
      public static int Blocks(int n) { int t = 0; { int* m = stackalloc int[2]; m[0] = 1; t += m[0] + n; } { int* m = stackalloc int[3]; int k = 1; m[k + 1] = 5; t += m[2]; } return t; }
      private static int Two(int* p) { *p += 1; return *p * 2; }
      public static int Cells(int n) { int t = 0; for (int i = 0; i < n; i++) { int x = i; x++; t += Two(&x); } for (int i = 0; i < n; i++) { int x = 2 * i; t += Two(&x) + x; } return t; }
      public static int Named(int[] a, bool other) {
        int t = 0, pAt = 3, m2 = 4;
        fixed (int* p = a) { int* q = p; if (other) q = &t; q += 0; t += *q + pAt; }
        { int k = 1; int* m = stackalloc int[2]; m[k] = 6; t += m[1]; }
        { int k = 0; int* m = stackalloc int[2]; m++; *m = 5; t += m[k++] + k + m2; }
        fixed (int* p = a) { int* q = p; if (other) q = p + 1; t += *q; }
        return t;
      }

      // Views: one that is written, kept beside memory and null.
      private static void Fill(byte* p, int n) { for (int i = 0; i < n; i++) p[i] = (byte)(i + 1); }
      public static int Filled(byte[] d, int which) {
        byte* memory = stackalloc byte[3];
        memory[1] = 9;
        fixed (byte* p = d.AsSpan(1)) {
          Fill(p + 1, 3);
          byte* q = null;
          if (which == 1) q = p; else if (which == 2) q = memory;
          return q == null ? -1 : q[1] + p[2];
        }
      }

      // Steps that are known, of another type, of nothing; comparisons of every kind.
      public static int Steps(byte[] d, int i, uint u) {
        fixed (byte* p = &d[1]) {
          fixed (byte* s = d) {
            byte* q = s + 3;
            byte* r = s + 1;
            q += i;
            return p[1] + *(p + 0) + ((ushort*)s)[i] + (int)(q - r) + (q > r ? 100 : 0) + (q >= r ? 200 : 0) + (int)((ushort*)q - (ushort*)r) + s[1u + u];
          }
        }
      }
      public static int Unsigned(int[] a, uint at) { fixed (int* p = &a[at]) { return *p; } }
      public static int Fresh(int[] a, bool c) {
        int x = 3;
        int* m = stackalloc int[2];
        int* n = &x;
        int* none = null;
        void* nothing = null;
        fixed (int* p = a) {
          int* q = null;
          if (c) q = &x;
          return (m == p ? 1 : 0) + (m != p ? 2 : 0) + (n == &x ? 4 : 0) + (m == null ? 8 : 0) + (m != null ? 16 : 0) + (q == null ? 32 : 0)
            + (q + 1 > q ? 64 : 0) + (none == null ? 128 : 0) + (nothing == null ? 256 : 0) + (q == n ? 512 : 0) + (none == p ? 1024 : 0);
        }
      }
      public static int SameVariable(int v, int at) { int x = 5, y = 6; int* p = &x; Split(v, &y, &y); return p[at] * 100 + y; }
      public static bool Order(int[] a) { int* m = stackalloc int[1]; fixed (int* p = a) { return m < p; } }
      private static void Renew(ref int[] a) { a = new int[] { 8, 9 }; }
      public static int Renewed(int[] a) { fixed (int* p = a) { Renew(ref a); return p[1] * 10 + a[1]; } }
      private static int Double(int x) => x * 2;
      public static int Valued(int[] a) { Func<int, int> f = Double; fixed (int* p = a) { return f(*p); } }
      public static int Caught(int[] a, int i) {
        try { fixed (int* p = a) { return p[i]; } } catch (Exception) { return -1; }
      }
    }
    """;

  private static readonly short[] _samples = [100, -200, 300, 400, -500, 600, 32767, -32768];

  /// <summary>Calls in bounds, whose results .NET gives.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    new("Residues", [new short[] { 4096, -100, 25 }, _samples]), new("Residues", [new short[] { 1, 2, 3 }, new short[] { 5, 6 }]),
    new("Sum", [_samples]),
    new("Buffered", [_samples]), new("Buffered", [Array.Empty<short>()]),
    new("Swapped", [new[] { 1, 2, 3 }, new[] { 4, 5, 6 }, 0]), new("Swapped", [new[] { 1, 2, 3 }, new[] { 4, 5, 6 }, 3]),
    new("Later", [new[] { 1, 2, 3 }, 2]), new("Later", [new[] { 1, 2, 3 }, 1]),
    new("Null", [new[] { 3 }, true]), new("Null", [new[] { 3 }, false]), new("Null", [Array.Empty<int>(), true]),
    new("Outs", [0x12345678]), new("Outs", [-1]), new("Addressed", [3, 4]), new("Addressed", [3, 0]), new("PassedParameter", [0x30005]),
    new("OneOf", [4, 5, true]), new("OneOf", [4, 5, false]),
    new("FloatBits", [-1.5f]), new("BitsFloat", [0x40490FDBu]), new("DoubleBits", [-2.5]), new("BitsDouble", [0x3FF8000000000000ul]),
    new("SameWidth", [new uint[] { 0xFFFFFFFE, 1 }]), new("FloatsAt", [new[] { 0, 0x3FC00000 }, 1]),
    new("Words", [PointerFixtures.D]), new("Words", [new byte[] { 1, 2, 3 }]), new("Words", [Array.Empty<byte>()]),
    new("Pack", [-2, (short)0x1234, Math.PI]),
    new("Table", [3]), new("OfCall", [4]), new("OfCall", [0]), new("Reassigned", [new[] { 3 }]), new("NullArray", [0]), new("NullArray", [2]),
    new("Twice", [new[] { 1, 2 }]), new("TwiceNull", []),
    new("View", [PointerFixtures.D, 12]), new("ReadView", [PointerFixtures.D, 5]),
    new("Element", [new[] { 6, 7 }, 1]), new("Element", [new[] { 6, 7 }, 2]), new("First", [new[] { 1 }]), new("First", [Array.Empty<int>()]),
    new("Memory", [5]), new("Memory", [1]), new("Inner", [4]), new("Inner", [0]),
    new("Offsets", [new[] { 1, 20, 300 }, 2u, 1]), new("Same", [new[] { 1, 2 }]), new("Closed", [new[] { 1, 2 }]),
    new("Named", [new[] { 1, 2 }, false]), new("Named", [new[] { 1, 2 }, true]),
    new("Filled", [PointerFixtures.D, 0]), new("Filled", [PointerFixtures.D, 1]), new("Filled", [PointerFixtures.D, 2]),
    new("Steps", [PointerFixtures.D, 0, 0u]), new("Steps", [PointerFixtures.D, 2, 3u]), new("Unsigned", [new[] { 1, 2 }, 1u]),
    new("Fresh", [new[] { 1 }, true]), new("Fresh", [new[] { 1 }, false]), new("Fresh", [Array.Empty<int>(), false]), new("SameVariable", [0x20003, 0]),
    new("Renewed", [new[] { 1, 2 }]), new("Valued", [new[] { 21 }]),
    new("Reused", [new[] { 1, 2 }, new[] { 3, 4 }]), new("Blocks", [7]), new("Cells", [3]), new("Cells", [0]),
    new("Caught", [new[] { 4, 5 }, 1]), new("Caught", [Array.Empty<int>(), 0])
  ];

  /// <summary>
  /// Calls that leave their region, undefined in C#, with the outcome <c>docs/reference/pointers.md</c> gives them; the null pointer
  /// of an array without elements panics in Go as an element of the array that is absent does.
  /// </summary>
  public static IReadOnlyList<(PrototypeCall Call, string Outcome)> Traps { get; } = [
    (new("Table", [4]), "trap: index out of range"), (new("Table", [-1]), "trap: index out of range"),
    (new("FloatsAt", [new[] { 1 }, 1]), "trap: index out of range"),
    (new("Offsets", [new[] { 1, 20, 300 }, 0xFFFFFFFFu, 1]), "trap: index out of range"),
    (new("Offsets", [new[] { 1, 20, 300 }, 0u, 3]), "trap: index out of range"),
    (new("Memory", [-1]), "trap: integer overflow"),
    (new("View", [PointerFixtures.D, 15]), "trap: index out of range"),
    (new("Later", [new[] { 1, 2 }, 2]), "trap: index out of range"), (new("SameVariable", [0, 1]), "trap: index out of range"),
    (new("Order", [new[] { 1 }]), "trap: invalid operation")
  ];

  /// <summary>Sources the backend refuses, each with why.</summary>
  public static IReadOnlyList<(string Source, string Problem)> Refused { get; } = [
    ("public static unsafe int F(int[] a) { fixed (int* p = a) { byte* b = (byte*)p; return b[1]; } }", "a pointer of u8 into an array of i32"),
    ("public static unsafe long F(int[] a) { fixed (int* p = a) { long* b = (long*)p; return *(b + 1); } }", "a pointer of i64 into an array of i32"),
    ("public static unsafe long F(int[] a) { fixed (int* p = a) { long* b = (long*)p; long* c = b; return b - c; } }", "a pointer of i64 into an array of i32"),
    ("static unsafe byte G(byte* p) { return *p; } public static unsafe int F(byte[] a, int[] b) { fixed (byte* p = a) { fixed (int* q = b) { return G(p) + G((byte*)q); } } }", "a pointer into an array of u8 and one of i32"),
    ("public static unsafe bool F(byte[] a, int[] b) { fixed (byte* p = a) { fixed (int* q = b) { return p == (byte*)q; } } }", "a pointer into an array of u8 and one of i32"),
    ("public static unsafe bool F(byte[] a) { fixed (byte* p = a.AsSpan(1)) { fixed (byte* q = a) { return p == q; } } }", "a comparison of pointers into two views"),
    ("public static unsafe void F(byte[] a) { ReadOnlySpan<byte> v = a; fixed (byte* p = v) { *p = 1; } }", "a store through a pointer into a read-only view"),
    ("static unsafe int G(byte* p) { return *p; } public static unsafe int F(byte[] a) { fixed (byte* p = a.AsSpan(1)) { fixed (byte* q = a) { return G(p) + G(q); } } }", "a pointer into a view and into an array that may be null")
  ];

  /// <summary>Calls of a function with a clause that tells an index outside from the null pointer, with the outcome for an array of two elements, its index 2 and an empty array.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Outcome)> Caught { get; } = [(new("F", [new[] { 5, 6 }, 1]), "6 | [5,6]"), (new("F", [new[] { 5, 6 }, 2]), "-1 | [5,6]"), (new("F", [Array.Empty<int>(), 0]), "-1 | []")];

  /// <summary>The source of <see cref="Caught"/>.</summary>
  public const string Clauses = "using System; public static class S { public static unsafe int F(int[] a, int i) { try { fixed (int* p = &a[0]) { return p[i]; } } catch (IndexOutOfRangeException) { return -1; } } }";

  /// <summary>A module of one function that takes a pointer from outside, which no C# source gives.</summary>
  public static IrModule Exported() {
    var pointer = new IrLocal("p", IrType.Pointer(IrType.I32));
    return new("M", [new("F", true, IrType.I32, [pointer], [], new([new IrReturn(new IrIntrinsic(IrIntrinsicOp.PointerLoad, IrType.I32, [new IrLocalRef(pointer)]))]))]);
  }

  /// <summary>A module that gives a pointer to a function of a native library.</summary>
  public static IrModule ForeignCall() {
    var (array, pointer) = (new IrLocal("a", IrType.Array(IrType.I32)), new IrLocal("p", IrType.Pointer(IrType.I32)));
    return new("M", [new("f", true, IrType.Void, [array], [pointer], new([
      new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.Pin, pointer.Type, [new IrLocalRef(array)])),
      new IrExprStmt(new IrForeignCall("take", IrType.Void, [new IrLocalRef(pointer)]))
    ]))]) { ForeignFunctions = [new("take", false, "native", IrType.Void, [new("p", pointer.Type, IrMarshal.Blittable)])] };
  }

}
