using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Floating-point numbers clamped to the range of an integer type and converted to it (#3670) in C# the C# compiler
/// builds as well, whose results are the expected ones, and the calls that ask for them.
/// </summary>
internal static class GoSaturatedClampCases {

  /// <summary>Clamps in front of, behind and on both sides of a conversion, to the limits of a type and next to them.</summary>
  public const string Source = """
    using System;

    public static class Pixels {
      public static sbyte ToI8(double x) => (sbyte)Math.Clamp(x, -128, 127);
      public static byte ToU8(double x) => (byte)Math.Clamp(x, 0, 255);
      public static short ToI16(double x) => (short)Math.Clamp(x, -32768, 32767);
      public static ushort ToU16(double x) => (ushort)Math.Clamp(x, 0, 65535);
      public static int ToI32(double x) => (int)Math.Clamp(x, int.MinValue, int.MaxValue);
      public static uint ToU32(double x) => (uint)Math.Clamp(x, 0, uint.MaxValue);
      public static long ToI64(double x) => (long)Math.Round(Math.Clamp(x, long.MinValue, long.MaxValue));
      public static ulong ToU64(double x) => (ulong)Math.Clamp(x, 0, ulong.MaxValue);
      public static int Behind(double x) => Math.Clamp((int)x, 0, 255);
      public static ushort BehindLong(double x) => (ushort)Math.Clamp((long)x, 0, 65535);
      public static byte Rounded(double x) => (byte)Math.Round(Math.Clamp(x, 0, 255));
      public static byte RoundedFirst(double x) => (byte)Math.Clamp((int)Math.Round(x), 0, 255);
      public static byte Away(double x) => (byte)Math.Round(Math.Clamp(x, 0, 255), MidpointRounding.AwayFromZero);
      public static byte Lower(double x) => (byte)Math.Floor(Math.Clamp(x, 0, 255));
      public static byte Upper(double x) => (byte)Math.Ceiling(Math.Clamp(x, 0, 255));
      public static byte Extremes(double x) => (byte)Math.Max(0, Math.Min(255, x));
      public static byte Mixed(double x) => (byte)Math.Max(0, (int)Math.Min(x, 255.0));
      public static sbyte Shifted(double x) => (sbyte)(Math.Clamp(x, 0, 255) - 128);
      public static byte Halved(double x) => (byte)(Math.Clamp(x, 0, 510) / 2);
      public static byte Almost(double x) => (byte)Math.Clamp(x, -0.75, 255.75);
      public static byte Below(double x) => (byte)Math.Clamp(x, 0, 254);
      public static byte Beyond(double x) => (byte)Math.Clamp(x, 0, 256);
      public static byte FromOne(double x) => (byte)Math.Clamp(x, 1, 255);
      public static byte Turned(double x) => (byte)(255 - Math.Clamp(x, 0, 255));
      public static byte Unit(double x) => (byte)(Math.Clamp(x, 0, 1) * 255 + 0.5);
      public static byte UnitRounded(double x) => (byte)Math.Round(Math.Clamp(x, 0, 1) * 255);
      public static byte Signed(double x) => (byte)(Math.Clamp(x, -1, 1) * 127.0 + 128.0);
      public static byte SingleUnit(float x) => (byte)(Math.Clamp(x, 0f, 1f) * 255f + 0.5f);
      public static byte SingleBehind(float x) => (byte)Math.Clamp((int)(x * 255f + 0.5f), 0, 255);
      public static ushort SingleWide(float x) => (ushort)MathF.Round(Math.Clamp(x, 0f, 1f) * 65535f);
      public static byte SingleNear(double x) => (byte)(float)Math.Clamp(x, 0, 255.999999999);
      public static byte Traps(double x) { try { return checked((byte)Math.Clamp(x, 0, 255)); } catch (OverflowException) { return 77; } }
      public static byte Crossed(double x) { try { return (byte)Math.Clamp(x, 255.0, 0.0); } catch (Exception) { return 77; } }
    }
    """;

  private static readonly string[] _singles = ["SingleUnit", "SingleBehind", "SingleWide"];

  private static readonly string[] _units = ["Unit", "UnitRounded", "Signed"];

  private static readonly string[] _numbers = [
    "ToI8", "ToU8", "ToI16", "ToU16", "ToI32", "ToU32", "ToI64", "ToU64", "Behind", "BehindLong", "Rounded", "RoundedFirst", "Away", "Lower", "Upper", "Extremes",
    "Mixed", "Shifted", "Halved", "Almost", "Below", "Beyond", "FromOne", "Turned", "SingleNear", "Traps", "Crossed"
  ];

  /// <summary>The limits of the integer types, and what halves and steps of one lie next to them.</summary>
  private static readonly double[] _edges = [
    -9223372036854775808.0, -2147483648, -32768, -128, 0, 1, 127, 128, 254, 255, 510, 32767, 65535, 2147483647, 4294967295, 9223372036854775807.0, 18446744073709551615.0
  ];

  private static readonly double[] _odd = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, double.Epsilon, double.MaxValue, double.MinValue];

  private static IEnumerable<double> Around(double edge) => [edge - 1, edge - 0.5, Math.BitDecrement(edge), edge, Math.BitIncrement(edge), edge + 0.5, edge + 1];

  /// <summary>Numbers between and next to 0 and 1, and the middles between two of 256 steps.</summary>
  private static readonly double[] _fractions = [.. Enumerable.Range(-3, 262).Select(step => (step + 0.5) / 255), .. Around(0), .. Around(1), .. Around(-1), .. _odd];

  /// <summary>The calls of <see cref="Source"/>.</summary>
  public static IEnumerable<PrototypeCall> Calls { get; } = [
    .. from method in _numbers from x in _edges.SelectMany(Around).Concat(_odd).Distinct() select new PrototypeCall(method, [x]),
    .. from method in _units from x in _fractions select new PrototypeCall(method, [x]),
    .. from method in _singles from x in _fractions.Select(x => (float)x).Distinct() select new PrototypeCall(method, [x])
  ];

}
