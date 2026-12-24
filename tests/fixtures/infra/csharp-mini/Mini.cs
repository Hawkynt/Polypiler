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

/// <summary>A codec: a count and a byte for every run of equal bytes.</summary>
public static class Pairs {

  public static byte[] Encode(ReadOnlySpan<byte> data) {
    var output = new byte[2 * data.Length];
    var used = 0;
    for (var start = 0; start < data.Length;) {
      var count = 1;
      while (count < 255 && start + count < data.Length && data[start + count] == data[start])
        ++count;
      output[used] = (byte)count;
      output[used + 1] = data[start];
      used += 2;
      start += count;
    }

    return output[..used];
  }

  public static byte[] Decode(ReadOnlySpan<byte> data, int length) {
    var output = new byte[length];
    var used = 0;
    for (var pair = 0; pair < data.Length; pair += 2)
      for (var count = 0; count < data[pair]; ++count)
        output[used++] = data[pair + 1];

    if (used != length)
      throw new InvalidOperationException("the stream is shorter than its length");
    return output;
  }

  public static int Size(ReadOnlySpan<byte> data) {
    var size = 0;
    for (var pair = 0; pair < data.Length; pair += 2)
      size += data[pair];
    return size;
  }

}
