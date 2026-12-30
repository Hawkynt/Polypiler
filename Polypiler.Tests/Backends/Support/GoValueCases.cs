using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Clamps of floating-point numbers (#3663) and the equality and the order of values of each type (#3664) in C#
/// the C# compiler builds as well, whose results are the expected ones, and the calls that ask for them.
/// </summary>
internal static class GoValueCases {

  /// <summary>Clamps between constants and between parameters; the reciprocal tells the two zeros apart.</summary>
  public const string Clamps = """
    using System;

    public static class Clamps {
      public static double Unit(double x) => Math.Clamp(x, -1.0, 1.0);
      public static double Zeroed(double x) => 1.0 / Math.Clamp(x, 0.0, 255.0);
      public static double Negative(double x) => 1.0 / Math.Clamp(x, -255.0, -0.0);
      public static double Open(double x) => Math.Clamp(x, double.NegativeInfinity, 2.5);
      public static double Unknown(double x) => Math.Clamp(x, double.NaN, 1.0);
      public static double Between(double x, double low, double high) => Math.Clamp(x, low, high);
      public static float UnitSingle(float x) => Math.Clamp(x, -0.1f, 0.1f);
      public static float BetweenSingle(float x, float low, float high) => Math.Clamp(x, low, high);
      public static double Crossed(double x) { try { return Math.Clamp(x, 2.0, 1.0); } catch (Exception) { return 7.0; } }
      public static double CrossedLater(double x, double low, double high) { try { return Math.Clamp(x, low, high); } catch (Exception) { return 7.0; } }
      private static int _steps;
      private static double Step(double x) { _steps = _steps * 10 + (int)x; return x; }
      public static double Ordered() { _steps = 0; var value = Math.Clamp(Step(3), Step(1), Step(2)); return value * 1000 + _steps; }
    }
    """;

  /// <summary>The equality and the order of every type that has one.</summary>
  public const string Orders = """
    using System.Collections.Generic;

    public sealed class Node { public int N; public Node(int n) { this.N = n; } }
    public sealed record Size(int Width, double Weight);

    public static class Orders {
      public static int I8(sbyte a, sbyte b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int U8(byte a, byte b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int I16(short a, short b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int U16(ushort a, ushort b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int I32(int a, int b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int U32(uint a, uint b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int I64(long a, long b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int U64(ulong a, ulong b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int F32(float a, float b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int F64(double a, double b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int Truth(bool a, bool b) => a.CompareTo(b) * 2 + (a.Equals(b) ? 1 : 0);
      public static int Signs(int a, int b) => (a.CompareTo(b) < 0 ? 1 : 0) + (a.CompareTo(b) <= 0 ? 2 : 0) + (a.CompareTo(b) > 0 ? 4 : 0) + (a.CompareTo(b) >= 0 ? 8 : 0) + (a.CompareTo(b) == 0 ? 16 : 0) + (a.CompareTo(b) != 0 ? 32 : 0) + (0 < a.CompareTo(b) ? 64 : 0) + (a.CompareTo(b) == 1 ? 128 : 0);
      public static int NarrowSigns(byte a, byte b) => (a.CompareTo(b) < 0 ? 1 : 0) + (0 >= a.CompareTo(b) ? 2 : 0) + (a.CompareTo(b) == 1 ? 4 : 0) + (a.CompareTo(b) < 2 ? 8 : 0);
      public static int FloatSigns(double a, double b) => (a.CompareTo(b) < 0 ? 1 : 0) + (a.CompareTo(b) <= 0 ? 2 : 0) + (0 < a.CompareTo(b) ? 4 : 0) + (a.CompareTo(b) == 0 ? 8 : 0);
      public static int TruthSigns(bool a, bool b) => (a.CompareTo(b) < 0 ? 1 : 0) + (a.CompareTo(b) >= 0 ? 2 : 0);
      public static int Constants(double a, int b) => (a.Equals(1.5) ? 1 : 0) + (a.Equals(double.NaN) ? 2 : 0) + (1.5.Equals(a) ? 4 : 0) + (b.Equals(3) ? 8 : 0) + a.CompareTo(1.5) * 16 + b.CompareTo(3) * 64;
      public static int Objects(int k) {
        var first = new Node(1);
        var second = k == 0 ? first : k == 1 ? new Node(1) : null;
        return (EqualityComparer<Node>.Default.Equals(first, second) ? 1 : 0) + (EqualityComparer<Node>.Default.Equals(second, null) ? 2 : 0);
      }
      public static int Records(int k, double weight) {
        var first = new Size(1, weight);
        var second = k < 0 ? null : new Size(k, weight);
        return (EqualityComparer<Size>.Default.Equals(first, second) ? 1 : 0) + (EqualityComparer<Size>.Default.Equals(second, null) ? 2 : 0);
      }
      private static int _steps;
      private static double Step(double x) { _steps = _steps * 10 + (int)x; return x; }
      public static int Ordered() { _steps = 0; var value = Step(1).CompareTo(Step(2)); var same = Step(3).Equals(Step(4)); return _steps * 10 + value + (same ? 5 : 0); }
    }
    """;

  /// <summary>Numbers below, on, between and above the bounds, the zeros, the infinities and a NaN.</summary>
  private static readonly double[] _numbers = [-300.5, -1.5, -1, -0.25, -0.0, 0.0, 0.25, 1, 1.5, 255, 256, double.NaN, double.PositiveInfinity, double.NegativeInfinity];

  /// <summary>The pairs of bounds: in order, alike, zeros, crossed, with a NaN.</summary>
  private static readonly (double Low, double High)[] _bounds = [(-1, 1), (1, 1), (0.0, 1), (-0.0, 1), (-1, 0.0), (-1, -0.0), (0.0, -0.0), (-0.0, 0.0), (double.NaN, 1), (-1, double.NaN), (double.NaN, double.NaN), (double.NegativeInfinity, double.PositiveInfinity)];

  private static object F64(double value) => value;

  private static object F32(double value) => (float)value;

  /// <summary>The calls of <see cref="Clamps"/>.</summary>
  public static IEnumerable<PrototypeCall> ClampCalls { get; } = [
    .. from method in new[] { "Unit", "Zeroed", "Negative", "Open", "Unknown", "Crossed" } from x in _numbers select new PrototypeCall(method, [F64(x)]),
    .. from x in _numbers select new PrototypeCall("UnitSingle", [F32(x)]),
    .. from bounds in _bounds from x in _numbers select new PrototypeCall("Between", [F64(x), F64(bounds.Low), F64(bounds.High)]),
    .. from bounds in _bounds from x in _numbers select new PrototypeCall("BetweenSingle", [F32(x), F32(bounds.Low), F32(bounds.High)]),
    .. from bounds in _bounds.Append((2.0, 1.0)) from x in _numbers select new PrototypeCall("CrossedLater", [F64(x), F64(bounds.Item1), F64(bounds.Item2)]),
    new PrototypeCall("Ordered", [])
  ];

  private static IEnumerable<PrototypeCall> Pairs<T>(string method, params T[] values) => from a in values from b in values select new PrototypeCall(method, [a!, b!]);

  /// <summary>The calls of <see cref="Orders"/>.</summary>
  public static IEnumerable<PrototypeCall> OrderCalls { get; } = [
    .. Pairs<sbyte>("I8", sbyte.MinValue, -1, 0, 5, sbyte.MaxValue),
    .. Pairs<byte>("U8", 0, 1, 127, 128, 255),
    .. Pairs<short>("I16", short.MinValue, -1, 0, short.MaxValue),
    .. Pairs<ushort>("U16", 0, 1, 32768, ushort.MaxValue),
    .. Pairs("I32", int.MinValue, -1, 0, 1, int.MaxValue),
    .. Pairs("U32", 0u, 1u, 0x80000000u, uint.MaxValue),
    .. Pairs("I64", long.MinValue, -1L, 0L, long.MaxValue),
    .. Pairs("U64", 0ul, 1ul, 1ul << 63, ulong.MaxValue),
    .. Pairs("F64", double.NaN, double.NegativeInfinity, -0.0, 0.0, 1.5, double.PositiveInfinity),
    .. Pairs("F32", float.NaN, float.NegativeInfinity, -0.0f, 0.0f, 1.5f, float.PositiveInfinity),
    .. Pairs("Truth", false, true),
    .. Pairs("Signs", int.MinValue, 0, 1, int.MaxValue),
    .. Pairs<byte>("NarrowSigns", 0, 1, 2, 255),
    .. Pairs("FloatSigns", double.NaN, -0.0, 0.0, 1.5),
    .. Pairs("TruthSigns", false, true),
    .. from a in new[] { double.NaN, 1.5, 0.0, 2.0 } from b in new[] { 2, 3, 4 } select new PrototypeCall("Constants", [a, b]),
    .. from k in new[] { 0, 1, 2 } select new PrototypeCall("Objects", [k]),
    .. from k in new[] { -1, 1, 2 } from weight in new[] { 0.5, double.NaN } select new PrototypeCall("Records", [k, weight]),
    new PrototypeCall("Ordered", [])
  ];

}
