using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Steps of a value for the Go backend (#3901): every operator on elements, fields and variables of every width, operands
/// that are joined, operands that write the place or trap, and places outside the array.
/// </summary>
internal static class GoUpdateCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public static class Updates {
      public class Counter { public int N; public byte B; public int Next() { this.N = this.N + 3; return this.N; } }
      public static byte[] Bytes(byte[] b, int i) { b[0] = (byte)(b[0] ^ 80); b[i] = (byte)(b[i] ^ b[0] ^ 3); b[i] = (byte)(b[i] | 1); b[i] = (byte)(b[i] + 200); b[i] = (byte)(b[i] - 7); b[i] = (byte)(b[i] * 3); b[i] = (byte)(b[i] & 0x7F & b[0]); return b; }
      public static byte[] Shifted(byte[] b, int n) { b[0] = (byte)(b[0] << n); b[1] = (byte)(b[1] >> n); b[2] = (byte)(b[2] ^ (1 << n)); return b; }
      public static int Divided(int x, int y) { var a = new[] { x, x }; a[0] = a[0] / y; a[1] = a[1] % y; return a[0] * 31 + a[1]; }
      public static double Floats(double x, double y) { x = x + y + 1; x = x * (y + 1); x = x - y; x = x + 1; return x; }
      public static int Fields(int n) { var c = new Counter(); c.N = n; c.N = c.N + c.Next(); c.B = (byte)(c.B + n); c.N = c.N * 2 + c.B; return c.N; }
      private static int Step(ref int i) { i = i + 5; return i; }
      public static int Refs(int i) { i = i + Step(ref i); i = i ^ Step(ref i) ^ 9; return i; }
      private static int Write(int[] a) { a[0] = a[0] + 10; return a[0]; }
      public static int Written(int n) { var a = new[] { n, n }; a[0] = a[0] + Write(a); a[1] = a[1] ^ Write(a) ^ a[0]; return a[0] * 1000 + a[1]; }
      public static int At(int i) { var a = new[] { 1, 2, 3 }; var b = new[] { 4, 5 }; a[i] = a[i] ^ b[i] ^ 1; return a[0] * 100 + a[1] * 10 + a[2]; }
      public static uint Rotated(uint x) { for (var i = 0; i < 40; i = i + 3) { x = x ^ (x << 5) ^ (uint)i; x = x | x >> 27 | 1; } return x; }
      public static string Text(string s, int n) { for (var i = 0; i < n; ++i) s = s + i + "," ; return s; }
    }
    """;

  /// <summary>The calls: ends of the ranges, a division by zero, and indexes at and behind the end of either array.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { 0, 1, 2, 3, -1 }.Select(index => new PrototypeCall("Bytes", [new byte[] { 255, 0, 129 }, index])),
    .. new[] { 0, 1, 7 }.Select(count => new PrototypeCall("Shifted", [new byte[] { 255, 254, 129 }, count])),
    .. new[] { (7, 2), (-7, 2), (7, -1), (7, 0), (int.MaxValue, 3) }.Select(pair => new PrototypeCall("Divided", [pair.Item1, pair.Item2])),
    new("Floats", [0.1, 0.2]), new("Floats", [1e16, 1.0]), new("Floats", [double.NaN, 1.0]),
    .. new[] { "Fields", "Refs", "Written" }.SelectMany(method => new[] { 0, 1, -1, 300, int.MaxValue }.Select(number => new PrototypeCall(method, [number]))),
    .. new[] { 0, 1, 2, 3, -1 }.Select(index => new PrototypeCall("At", [index])),
    .. new[] { 0u, 1u, 0x80000001u, uint.MaxValue }.Select(word => new PrototypeCall("Rotated", [word])),
    new("Text", ["a", 0]), new("Text", ["", 3])
  ];

}
