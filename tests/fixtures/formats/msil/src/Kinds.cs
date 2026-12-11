using System;

namespace Fixtures;

/// <summary>One identity method per supported parameter kind, and the shapes the harness refuses.</summary>
public static class Kinds {

  public static bool Bool(bool value) => value;
  public static char Char(char value) => value;
  public static sbyte SByte(sbyte value) => value;
  public static byte Byte(byte value) => value;
  public static short Short(short value) => value;
  public static ushort UShort(ushort value) => value;
  public static int Int(int value) => value;
  public static uint UInt(uint value) => value;
  public static long Long(long value) => value;
  public static ulong ULong(ulong value) => value;
  public static nint NInt(nint value) => value;
  public static nuint NUInt(nuint value) => value;
  public static float Float(float value) => value;
  public static double Double(double value) => value;

  public static void Increment(byte[] data) {
    for (var index = 0; index < data.Length; ++index)
      unchecked { ++data[index]; }
  }

  public static int Sum(ReadOnlySpan<byte> data) {
    var sum = 0;
    foreach (var value in data)
      sum += value;
    return sum;
  }

  public static int SumSpan(Span<byte> data) {
    var sum = 0;
    foreach (var value in data)
      sum += value;
    return sum;
  }

  public static int Length(string text) => text.Length;

  public static T Generic<T>(T value) => value;

  public static void Spin() {
    while (true) { }
  }

}

/// <summary>An instance method, which the harness refuses.</summary>
public sealed class Counter {

  public int Next(int value) => value + 1;

}
