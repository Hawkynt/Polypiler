using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The operations on enums for the Go backend (#3728): the text, the members, the flags, the names and the values of
/// enums over the eight integers, with gaps and without, with negative members, none, one, and overlapping flags.
/// </summary>
internal static class GoEnumCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;

    public static class Enums {
      public enum Color : byte { Red, Green = 5, Blue }
      public enum Dense { Zero, One, Two, Three }
      internal enum Signed : sbyte { Low = -128, Minus = -1, Zero = 0, High = 127 }
      private enum Around : short { Before = -1, At, Behind }
      public enum Word : ushort { Some = 1, Most = 65535 }
      public enum Wide : uint { Half = 0x80000000, Whole = 0xFFFFFFFF }
      public enum Long : long { Least = long.MinValue, None = 0, Most = long.MaxValue }
      public enum Huge : ulong { One = 1, Half = 9223372036854775808, Whole = ulong.MaxValue }
      public enum Nothing { }
      public enum Single { Seven = 7 }
      public enum Text { TextOfColor, rest, v, Größe }
      [Flags] public enum Perm : byte { None = 0, Read = 1, Write = 2, Exec = 4, ReadWrite = 3, Top = 128 }
      [Flags] public enum Gaps : sbyte { A = 1, BC = 6, C = 4, CD = 12, Sign = -128 }
      [Flags] public enum Large : ulong { Low = 1, High = 9223372036854775808 }
      [Flags] public enum Negative { All = -1, One = 1, Top = int.MinValue }
      [Flags] public enum Bare { }
      [Flags] public enum OnlyNone { None }

      private static int _trace;
      private static Perm Traced(int v, int digit) { _trace = _trace * 10 + digit; return (Perm)v; }

      public static string Colors(int v) => ((Color)v).ToString();
      public static string Denses(int v) => "<" + (Dense)v + ">";
      public static string Signeds(int v) => $"{(Signed)v}";
      public static string Arounds(int v) => ((Around)v).ToString();
      public static string Words(int v) => ((Word)v).ToString();
      public static string Wides(long v) => ((Wide)v).ToString();
      public static string Longs(long v) => ((Long)v).ToString();
      public static string Huges(ulong v) => ((Huge)v).ToString();
      public static string Nothings(int v) => ((Nothing)v).ToString();
      public static string Singles(int v) => ((Single)v).ToString();
      public static string Texts(int v) => ((Text)v).ToString();
      public static string Perms(int v) => ((Perm)v).ToString();
      public static string Gapped(int v) => ((Gaps)v).ToString();
      public static string Larges(ulong v) => ((Large)v).ToString();
      public static string Negatives(int v) => ((Negative)v).ToString();
      public static string Bares(int v) => ((Bare)v).ToString();
      public static string OnlyNones(int v) => ((OnlyNone)v).ToString();
      public static string Constant() => Color.Blue + " " + (Color)9 + " " + (Perm)13;
      public static string Thrown(int v) { try { throw new InvalidOperationException($"no {(Color)v} here"); } catch (InvalidOperationException e) { return e.Message; } }

      public static bool IsColor(int v) => Enum.IsDefined(typeof(Color), (Color)v);
      public static bool IsDense(int v) => Enum.IsDefined(typeof(Dense), v);
      public static bool IsSigned(int v) => Enum.IsDefined((Signed)v);
      public static bool IsAround(int v) => Enum.IsDefined((Around)v);
      public static bool IsLong(long v) => Enum.IsDefined((Long)v);
      public static bool IsHuge(ulong v) => Enum.IsDefined((Huge)v);
      public static bool IsNothing(int v) => Enum.IsDefined((Nothing)v);
      public static bool IsSingle(int v) => Enum.IsDefined((Single)v);
      public static bool IsPerm(int v) => Enum.IsDefined((Perm)v);

      public static bool HasWrite(int v) => ((Perm)v).HasFlag(Perm.Write);
      public static bool HasBoth(int v) => ((Perm)v).HasFlag(Perm.ReadWrite);
      public static bool HasNone(int v) => ((Perm)v).HasFlag(Perm.None);
      public static bool HasTop(int v) => ((Negative)v).HasFlag(Negative.Top);
      public static bool HasSign(int v) => ((Gaps)v).HasFlag(Gaps.Sign);
      public static bool HasHigh(ulong v) => ((Large)v).HasFlag(Large.High);
      public static bool Has(int v, int flag) => ((Perm)v).HasFlag((Perm)flag);
      public static int HasInOrder(int v, int flag) { _trace = 0; bool has = Traced(v, 1).HasFlag(Traced(flag, 2)); return has ? _trace : -_trace; }
      public static bool HasElement(int[] a, int i, int j) { var p = new Perm[a.Length]; for (int k = 0; k < a.Length; ++k) p[k] = (Perm)a[k]; return p[i].HasFlag(p[j]); }

      public static string Names() => string.Join(",", Enum.GetNames(typeof(Signed))) + ";" + string.Join(",", Enum.GetNames(typeof(Perm))) + ";" + Enum.GetNames(typeof(Nothing)).Length;
      public static string Fresh() { var names = Enum.GetNames(typeof(Color)); names[0] = "changed"; var values = Enum.GetValues<Color>(); values[0] = Color.Blue; return names[0] + Enum.GetNames(typeof(Color))[0] + values[0] + Enum.GetValues<Color>()[0]; }
      public static string Values() { string all = ""; foreach (var value in Enum.GetValues<Signed>()) all += (int)value + ";"; foreach (var value in Enum.GetValues<Huge>()) all += (ulong)value + ";"; return all + Enum.GetValues<Nothing>().Length; }
    }
    """;

  /// <summary>The calls: every method with the members, the values beside them and the ends of the underlying type.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. Of("Colors", 0, 1, 5, 6, 7, 255), .. Of("Denses", -1, 0, 1, 2, 3, 4), .. Of("Signeds", -128, -127, -1, 0, 1, 127), .. Of("Arounds", -2, -1, 0, 1, 2), .. Of("Words", 0, 1, 65535),
    .. Of("Wides", 0L, 0x80000000L, 0xFFFFFFFFL), .. Of("Longs", long.MinValue, -1L, 0L, long.MaxValue), .. Of("Huges", 0UL, 1UL, 9223372036854775808UL, 9223372036854775809UL, ulong.MaxValue),
    .. Of("Nothings", -3, 0), .. Of("Singles", 6, 7), .. Of("Texts", 0, 1, 2, 3, 4), .. Of("Perms", [.. Enumerable.Range(0, 256)]), .. Of("Gapped", [.. Enumerable.Range(-128, 256)]),
    .. Of("Larges", 0UL, 1UL, 2UL, 9223372036854775808UL, 9223372036854775809UL, ulong.MaxValue), .. Of("Negatives", -1, 0, 1, 2, int.MinValue, int.MinValue + 1, int.MinValue + 2, int.MaxValue),
    .. Of("Bares", 0, 5), .. Of("OnlyNones", 0, 5), new("Constant", []), .. Of("Thrown", 5, 8),
    .. Of("IsColor", 0, 1, 5, 6, 7), .. Of("IsDense", -1, 0, 3, 4), .. Of("IsSigned", -128, -2, -1, 0, 127), .. Of("IsAround", -2, -1, 0, 1, 2), .. Of("IsLong", long.MinValue, 1L, long.MaxValue),
    .. Of("IsHuge", 0UL, 1UL, ulong.MaxValue), .. Of("IsNothing", 0), .. Of("IsSingle", 6, 7, 8), .. Of("IsPerm", 4, 5, 128),
    .. Of("HasWrite", 0, 2, 7), .. Of("HasBoth", 1, 2, 3, 7), .. Of("HasNone", 0, 4), .. Of("HasTop", int.MinValue, -1, 1), .. Of("HasSign", -128, 5), .. Of("HasHigh", 1UL, ulong.MaxValue),
    .. new[] { (3, 1), (3, 5), (0, 0), (4, 0) }.SelectMany(pair => new[] { "Has", "HasInOrder" }.Select(method => new PrototypeCall(method, [pair.Item1, pair.Item2]))),
    new("HasElement", [new[] { 7, 5, 8 }, 0, 1]), new("HasElement", [new[] { 7, 5, 8 }, 0, 2]), new("HasElement", [new[] { 7, 5, 8 }, 3, 0]), new("HasElement", [new[] { 7, 5, 8 }, 0, 3]),
    new("Names", []), new("Fresh", []), new("Values", [])
  ];

  private static IEnumerable<PrototypeCall> Of<T>(string method, params T[] arguments) => arguments.Select(argument => new PrototypeCall(method, [argument!]));

}
