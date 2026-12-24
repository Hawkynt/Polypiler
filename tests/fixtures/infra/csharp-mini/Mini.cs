using System.Threading;

namespace Mini.Corpus;

/// <summary>One method per kind of parameter and result the harness calls.</summary>
public static class Mixer {

  private const uint Bias = 0;

  /// <summary>Adds up the bytes.</summary>
  public static uint Sum(ReadOnlySpan<byte> data) {
    var sum = Bias;
    foreach (var value in data)
      sum = sum + value;
    return sum;
  }

  public static ulong Invert(byte value) => ~(ulong)value;

  public static long Blend(ReadOnlySpan<byte> data, int seed, ulong key) {
    long hash = seed;
    foreach (var value in data)
      hash = unchecked(hash * 31 + value);
    return hash ^ unchecked((long)key);
  }

}

/// <summary>Methods a driver cannot call.</summary>
public static class Uncallable {

  public static uint Twice(uint value) => value << 1;

  public static uint Twice(ushort value) => (uint)value << 1;

  public static string Text(byte value) => value.ToString();

  public static int Count(byte[] data) => data.Length;

  public static int Swap(ref int value) => value;

  internal static int Hidden(int value) => value;

}

/// <summary>State of a thread, which the C# frontend has no meaning for.</summary>
public static class Refused {

  [ThreadStatic]
  private static uint _count;

  public static uint Next(byte step) => _count += step;

}

public static class Fails {

  public static int Divide(byte value) => 1 / value;

}
