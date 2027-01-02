using System.Collections.Generic;

namespace Polypiler.Backends.Testing;

/// <summary>The programs of #4935, whose text the emit tests read and whose values the acceptance tests compare.</summary>
internal static class RustConstantTableCases {

  /// <summary>C#: tables only read, in every way that reads one.</summary>
  public const string Read = """
    using System;
    public static class T {
      private static ReadOnlySpan<byte> Magic => "SZDD"u8;
      private static readonly int[] Steps = { 7, 16, 23 };
      private static readonly uint[] Keys = { 1, 2, 4000000000 };
      private static readonly bool[] Flags = { true, false };
      private static readonly double[] Halves = { 0.5, 1.5 };
      private static readonly int[] One = { 41 };
      private static readonly int[] Squares = { 1 * 1, 2 * 2 };
      private static readonly byte[] A = { 1, 2 };
      private static readonly byte[] B = { 3, 4 };
      private static int Sum(ReadOnlySpan<byte> s) { var r = 0; foreach (var x in s) r += x; return r; }
      private static int Mix(byte[] t, int n) => t[0] * n + t[1];
      public static int Viewed() => Sum(Magic);
      public static int Named(int i) { var s = Steps; return s[i] + s.Length + Steps[0]; }
      public static int Nested(int i) { var r = 0; for (var k = 0; k < 2; k++) { if (k < i) { var s = Steps; r += s[k] * s[k + 1]; } } return r; }
      private static int Two(int[] t) => t[0] + t[1];
      public static int Stepped(int i) { var c = new int[2]; c[i & 1]++; c[0]++; var s = Steps; return s[i] + Two(s) + c[0] * 10 + c[1]; }
      public static int Bound(int i) { int j; var r = Steps[j = i] + Two(Steps); return r + j; }
      public static uint Copied(int i) { var k = new uint[4]; Array.Copy(Keys, 0, k, 1, 3); k[2] = 9; return k[i] + Keys[1]; }
      public static bool Flag(int i) => Flags[i];
      public static double Half(int i) => Halves[i];
      public static int Single(int i) => One[i];
      public static int Square(int i) => Squares[i];
      public static int Chosen(bool first, int n) => Mix(first ? A : B, n);
      public static int Element(bool first, int i) => (first ? A : B)[i];
      public static int Made(bool first, int n) => Mix(first ? A : new byte[] { 8, 9 }, n);
    }
    """;

  /// <summary>C#: tables something writes or keeps.</summary>
  public const string Written = """
    public static class T {
      private static readonly int[] Counts = { 1, 2 };
      private static readonly int[] Stored = { 1, 2 };
      private static readonly int[] Through = { 1, 2 };
      private static readonly int[] Blank = new int[4];
      public static int Step(int i) { Counts[0] = 1; Counts[1] = 2; Counts[i]++; return Counts[i]; }
      public static int Store(int i) { Stored[0] = 1; Stored[1] = 2; Stored[i] = 7; return Stored[0] * 10 + Stored[1]; }
      public static int Name(int i) { var t = Through; t[0] = 1; t[1] = 2; t[i] = 5; return Through[0] * 10 + Through[1]; }
      public static int Zero(int i) => Blank[i];
    }
    """;

  /// <summary>C#: a table a closure reads through a variable it captures.</summary>
  public const string Captured = """
    using System;
    public static class T {
      private static readonly int[] Steps = { 7, 16, 23 };
      private static int Two(int[] t) => t[0] + t[1];
      private static int Call(Func<int, int> g, int n) { var r = 0; for (var k = 0; k < n; k++) r += g(k); return r; }
      public static int Sum(int i) { var s = Steps; return Call(n => s[n] + i, 3) + Two(Steps); }
    }
    """;

  /// <summary>C#: choices whose value is dropped (#2964).</summary>
  public const string Dropped = """
    public static class D {
      private static int _at;
      private static int Next(int by) => _at += by;
      public static int First(int i) { _at = 0; _ = i > 2 ? Next(8) : 0; return _at; }
      public static int Second(int i) { _at = 0; _ = i > 2 ? 0 : Next(3); return _at; }
      public static int Both(int i) { _at = 0; _ = i > 2 ? Next(8) : Next(3); return _at; }
      public static int Neither(int i) { _at = 1; _ = i > 2 ? 4 : 5; return _at; }
    }
    """;

  /// <summary>JavaScript: a table a function of the module reads beside a start that fills another one.</summary>
  public const string Started = """
    const MASK = [1, 3, 7, 15];
    const FILLED = new Uint8Array(4);
    for (let i = 0; i < 4; i++) FILLED[i] = i * MASK[i];
    /** @param {int32} i @returns {number} */
    export function mask(i) { const m = MASK; return m[i & 3]; }
    /** @param {int32} i @returns {number} */
    export function filled(i) { return FILLED[i & 3] + MASK[0]; }
    """;

  /// <summary>The calls of <see cref="Read"/>, the index just outside a table among them.</summary>
  public static IReadOnlyList<(string Name, object[] Arguments)> ReadCalls { get; } = [
    ("Viewed", []), ("Named", [0]), ("Named", [2]), ("Named", [3]), ("Named", [-1]), ("Stepped", [0]), ("Stepped", [1]), ("Bound", [1]), ("Nested", [0]), ("Nested", [2]), ("Copied", [1]), ("Copied", [2]), ("Copied", [3]), ("Flag", [0]), ("Flag", [1]), ("Flag", [2]),
    ("Half", [1]), ("Single", [0]), ("Single", [1]), ("Square", [1]), ("Chosen", [true, 5]), ("Chosen", [false, 5]), ("Element", [true, 1]), ("Element", [false, 1]), ("Made", [true, 2]), ("Made", [false, 2])
  ];

}
