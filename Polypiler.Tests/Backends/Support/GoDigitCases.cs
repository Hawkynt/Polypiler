using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Integers in the digits of a radix and numbers with fixed digits (#3073), in JavaScript and in C#: the ends
/// of every width, ties and the numbers next to them, where ECMA-262 and .NET round apart.
/// </summary>
internal static class GoDigitCases {

  /// <summary>The JavaScript source.</summary>
  public const string Script = """
    /** @param {number} x @returns {string} */
    export function signed(x) { const n = x | 0; return n.toString(16) + " " + n.toString(2) + " " + n.toString(36) + " " + n.toString(7); }

    /** @param {number} x @returns {string} */
    export function unsigned(x) { const n = x >>> 0; return n.toString(16).toUpperCase() + " " + n.toString(8) + " " + n.toString(36); }

    /** @param {number} x @returns {string} */
    export function hex(x) {
      const b = new Uint8Array([x >>> 24, x >>> 16, x >>> 8, x]);
      let r = "";
      for (let i = 0; i < b.length; i++) r += b[i].toString(16).padStart(2, "0");
      return r;
    }

    /** @param {number} x @returns {string} */
    export function whole(x) { return x.toFixed(0); }

    /** @param {number} x @returns {string} */
    export function tenths(x) { return x.toFixed(1); }

    /** @param {number} x @returns {string} */
    export function cents(x) { return x.toFixed(2); }

    /** @param {number} x @returns {string} */
    export function every(x) { return x.toFixed(100); }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("signed", [0.0]), "0 0 0 0"), (new("signed", [1.0]), "1 1 1 1"), (new("signed", [-1.0]), "-1 -1 -1 -1"),
    (new("signed", [7.0]), "7 111 7 10"), (new("signed", [-7.0]), "-7 -111 -7 -10"), (new("signed", [255.0]), "ff 11111111 73 513"),
    (new("signed", [-255.0]), "-ff -11111111 -73 -513"), (new("signed", [2147483647.0]), "7fffffff 1111111111111111111111111111111 zik0zj 104134211161"), (new("signed", [-2147483648.0]), "-80000000 -10000000000000000000000000000000 -zik0zk -104134211162"),
    (new("signed", [123456789.0]), "75bcd15 111010110111100110100010101 21i3v9 3026236221"), (new("unsigned", [0.0]), "0 0 0"), (new("unsigned", [1.0]), "1 1 1"),
    (new("unsigned", [-1.0]), "FFFFFFFF 37777777777 1z141z3"), (new("unsigned", [171.0]), "AB 253 4r"), (new("unsigned", [4294967295.0]), "FFFFFFFF 37777777777 1z141z3"),
    (new("unsigned", [2147483648.0]), "80000000 20000000000 zik0zk"), (new("unsigned", [3735928559.0]), "DEADBEEF 33653337357 1ps9wxb"), (new("hex", [0.0]), "00000000"),
    (new("hex", [15.0]), "0000000f"), (new("hex", [1048831.0]), "001000ff"), (new("hex", [3735928559.0]), "deadbeef"),
    (new("whole", [0.0]), "0"), (new("whole", [-0.0]), "0"), (new("whole", [0.5]), "1"),
    (new("whole", [-0.5]), "-1"), (new("whole", [1.5]), "2"), (new("whole", [2.5]), "3"),
    (new("whole", [-2.5]), "-3"), (new("whole", [0.49999999999999994]), "0"), (new("whole", [9.5]), "10"),
    (new("whole", [99.5]), "100"), (new("whole", [0.125]), "0"), (new("whole", [0.375]), "0"),
    (new("whole", [-0.125]), "-0"), (new("whole", [0.25]), "0"), (new("whole", [0.75]), "1"),
    (new("whole", [0.05]), "0"), (new("whole", [1.005]), "1"), (new("whole", [1.45]), "1"),
    (new("whole", [8.345]), "8"), (new("whole", [0.045]), "0"), (new("whole", [-0.001]), "-0"),
    (new("whole", [0.995]), "1"), (new("whole", [9.995]), "10"), (new("whole", [99.995]), "100"),
    (new("whole", [999.995]), "1000"), (new("whole", [123.456]), "123"), (new("whole", [0.3333333333333333]), "0"),
    (new("whole", [562949953421312.1]), "562949953421312"), (new("whole", [-562949953421312.1]), "-562949953421312"), (new("whole", [562949953421312.4]), "562949953421312"),
    (new("whole", [4503599627370495.5]), "4503599627370496"), (new("whole", [4503599627370496.0]), "4503599627370496"), (new("whole", [9007199254740992.0]), "9007199254740992"),
    (new("whole", [100000000000000000000.0]), "100000000000000000000"), (new("whole", [999999999999999900000.0]), "999999999999999868928"), (new("whole", [1e+21]), "1e+21"),
    (new("whole", [-1e+21]), "-1e+21"), (new("whole", [1.7976931348623157e+308]), "1.7976931348623157e+308"), (new("whole", [5e-324]), "0"),
    (new("whole", [double.NaN]), "NaN"), (new("whole", [double.PositiveInfinity]), "Infinity"), (new("whole", [double.NegativeInfinity]), "-Infinity"),
    (new("tenths", [0.0]), "0.0"), (new("tenths", [-0.0]), "0.0"), (new("tenths", [0.5]), "0.5"),
    (new("tenths", [-0.5]), "-0.5"), (new("tenths", [1.5]), "1.5"), (new("tenths", [2.5]), "2.5"),
    (new("tenths", [-2.5]), "-2.5"), (new("tenths", [0.49999999999999994]), "0.5"), (new("tenths", [9.5]), "9.5"),
    (new("tenths", [99.5]), "99.5"), (new("tenths", [0.125]), "0.1"), (new("tenths", [0.375]), "0.4"),
    (new("tenths", [-0.125]), "-0.1"), (new("tenths", [0.25]), "0.3"), (new("tenths", [0.75]), "0.8"),
    (new("tenths", [0.05]), "0.1"), (new("tenths", [1.005]), "1.0"), (new("tenths", [1.45]), "1.4"),
    (new("tenths", [8.345]), "8.3"), (new("tenths", [0.045]), "0.0"), (new("tenths", [-0.001]), "-0.0"),
    (new("tenths", [0.995]), "1.0"), (new("tenths", [9.995]), "10.0"), (new("tenths", [99.995]), "100.0"),
    (new("tenths", [999.995]), "1000.0"), (new("tenths", [123.456]), "123.5"), (new("tenths", [0.3333333333333333]), "0.3"),
    (new("tenths", [562949953421312.1]), "562949953421312.1"), (new("tenths", [-562949953421312.1]), "-562949953421312.1"), (new("tenths", [562949953421312.4]), "562949953421312.4"),
    (new("tenths", [4503599627370495.5]), "4503599627370495.5"), (new("tenths", [4503599627370496.0]), "4503599627370496.0"), (new("tenths", [9007199254740992.0]), "9007199254740992.0"),
    (new("tenths", [100000000000000000000.0]), "100000000000000000000.0"), (new("tenths", [999999999999999900000.0]), "999999999999999868928.0"), (new("tenths", [1e+21]), "1e+21"),
    (new("tenths", [-1e+21]), "-1e+21"), (new("tenths", [1.7976931348623157e+308]), "1.7976931348623157e+308"), (new("tenths", [5e-324]), "0.0"),
    (new("tenths", [double.NaN]), "NaN"), (new("tenths", [double.PositiveInfinity]), "Infinity"), (new("tenths", [double.NegativeInfinity]), "-Infinity"),
    (new("cents", [0.0]), "0.00"), (new("cents", [-0.0]), "0.00"), (new("cents", [0.5]), "0.50"),
    (new("cents", [-0.5]), "-0.50"), (new("cents", [1.5]), "1.50"), (new("cents", [2.5]), "2.50"),
    (new("cents", [-2.5]), "-2.50"), (new("cents", [0.49999999999999994]), "0.50"), (new("cents", [9.5]), "9.50"),
    (new("cents", [99.5]), "99.50"), (new("cents", [0.125]), "0.13"), (new("cents", [0.375]), "0.38"),
    (new("cents", [-0.125]), "-0.13"), (new("cents", [0.25]), "0.25"), (new("cents", [0.75]), "0.75"),
    (new("cents", [0.05]), "0.05"), (new("cents", [1.005]), "1.00"), (new("cents", [1.45]), "1.45"),
    (new("cents", [8.345]), "8.35"), (new("cents", [0.045]), "0.04"), (new("cents", [-0.001]), "-0.00"),
    (new("cents", [0.995]), "0.99"), (new("cents", [9.995]), "9.99"), (new("cents", [99.995]), "100.00"),
    (new("cents", [999.995]), "1000.00"), (new("cents", [123.456]), "123.46"), (new("cents", [0.3333333333333333]), "0.33"),
    (new("cents", [562949953421312.1]), "562949953421312.13"), (new("cents", [-562949953421312.1]), "-562949953421312.13"), (new("cents", [562949953421312.4]), "562949953421312.38"),
    (new("cents", [4503599627370495.5]), "4503599627370495.50"), (new("cents", [4503599627370496.0]), "4503599627370496.00"), (new("cents", [9007199254740992.0]), "9007199254740992.00"),
    (new("cents", [100000000000000000000.0]), "100000000000000000000.00"), (new("cents", [999999999999999900000.0]), "999999999999999868928.00"), (new("cents", [1e+21]), "1e+21"),
    (new("cents", [-1e+21]), "-1e+21"), (new("cents", [1.7976931348623157e+308]), "1.7976931348623157e+308"), (new("cents", [5e-324]), "0.00"),
    (new("cents", [double.NaN]), "NaN"), (new("cents", [double.PositiveInfinity]), "Infinity"), (new("cents", [double.NegativeInfinity]), "-Infinity"),
    (new("every", [0.1]), "0.1000000000000000055511151231257827021181583404541015625000000000000000000000000000000000000000000000"), (new("every", [-0.5]), "-0.5000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"), (new("every", [5e-324]), "0.0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
    (new("every", [0.3333333333333333]), "0.3333333333333333148296162562473909929394721984863281250000000000000000000000000000000000000000000000"), (new("every", [999999999999999900000.0]), "999999999999999868928.0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"), (new("every", [3.944304526105059e-31]), "0.0000000000000000000000000000003944304526105059027058642826413931148366032175545115023851394653320313"),
    (new("every", [1.1832913578315177e-30]), "0.0000000000000000000000000000011832913578315177081175928479241793445098096526635345071554183959960938"), (new("every", [7.888609052210118e-31]), "0.0000000000000000000000000000007888609052210118054117285652827862296732064351090230047702789306640625")
  ];

  /// <summary>The C# source; <c>D</c> takes a sign and a padding, <c>x</c> and <c>Convert.ToString</c> write the bits.</summary>
  public const string Source = """
    using System;
    using System.Globalization;

    public static class S {
      public static string SByte(sbyte x) => x.ToString("x2") + " " + x.ToString("D3") + " " + x.ToString("X");
      public static string Byte(byte x) => x.ToString("x2") + " " + x.ToString("D3") + " " + Convert.ToString(x, 2);
      public static string Int16(short x) => x.ToString("X4") + " " + x.ToString("D1") + " " + Convert.ToString(x, 8);
      public static string UInt16(ushort x) => x.ToString("X1") + " " + x.ToString("D5");
      public static string Int32(int x) => x.ToString("x8") + " " + x.ToString("D12") + " " + Convert.ToString(x, 2) + " " + Convert.ToString(x, 10);
      public static string UInt32(uint x) => x.ToString("x") + " " + x.ToString("D99");
      public static string Int64(long x) => x.ToString("X16") + " " + x.ToString("D20") + " " + Convert.ToString(x, 8);
      public static string UInt64(ulong x) => x.ToString("x17") + " " + x.ToString("D");
      public static string Fixed(double x) => x.ToString("F0", CultureInfo.InvariantCulture) + " " + x.ToString("F1", CultureInfo.InvariantCulture) + " " + x.ToString("F2", CultureInfo.InvariantCulture) + " " + x.ToString("F15", CultureInfo.InvariantCulture);
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { 0L, 1, -1, 7, -7, 9, 10, 15, 16, 99, 100, 255, -128, 127, -32768, 32767, 65535, int.MinValue, int.MaxValue, uint.MaxValue, long.MinValue, long.MaxValue }.SelectMany(x => new PrototypeCall[] {
      new("SByte", [(sbyte)x]), new("Byte", [(byte)x]), new("Int16", [(short)x]), new("UInt16", [(ushort)x]),
      new("Int32", [(int)x]), new("UInt32", [(uint)x]), new("Int64", [x]), new("UInt64", [(ulong)x])
    }),
    .. ScriptCalls.Where(entry => entry.Call.Method == "cents").Select(entry => new PrototypeCall("Fixed", entry.Call.Arguments))
  ];

}
