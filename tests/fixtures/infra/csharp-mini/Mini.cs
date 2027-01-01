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

/// <summary>A codec with a parameter of its own: a run is the marker, its length and the byte, and the marker is always one.</summary>
public static class Marked {

  public static byte[] Pack(ReadOnlySpan<byte> data, byte marker) {
    var output = new byte[3 * data.Length];
    var used = 0;
    for (var start = 0; start < data.Length;) {
      var count = Runs.Length(data, start);
      if (count > 3 || data[start] == marker) {
        output[used] = marker;
        output[used + 1] = (byte)count;
        output[used + 2] = data[start];
        used += 3;
        start += count;
      } else {
        output[used++] = data[start++];
      }
    }

    return output[..used];
  }

  public static byte[] Unpack(ReadOnlySpan<byte> data, byte marker, int length) {
    var output = new byte[length];
    var used = 0;
    for (var at = 0; at < data.Length; ++at) {
      if (data[at] != marker) {
        output[used++] = data[at];
        continue;
      }

      for (var count = 0; count < data[at + 1]; ++count)
        output[used++] = data[at + 2];
      at += 2;
    }

    if (used != length)
      throw new InvalidOperationException("the stream is shorter than its length");
    return output;
  }

}

/// <summary>What <see cref="Marked"/> uses.</summary>
internal static class Runs {

  private const int Longest = 255;

  public static int Length(ReadOnlySpan<byte> data, int start) {
    var count = 1;
    while (count < Longest && start + count < data.Length && data[start + count] == data[start])
      ++count;
    return count;
  }

}

/// <summary>An object that writes to a stream (#4042): each byte as the step from the one before, and their sum at the end.</summary>
public sealed class StepWriter(Stream output) {

  private byte _last;
  private byte _sum;

  public void Write(byte value) {
    output.WriteByte((byte)(value - this._last));
    this._last = value;
    this._sum += value;
  }

  public void Write(ReadOnlySpan<byte> values) {
    foreach (var value in values)
      this.Write(value);
  }

  public void Finish() => output.WriteByte(this._sum);

}

/// <summary>What <see cref="StepWriter"/> wrote, from a stream or from bytes.</summary>
public static class StepReader {

  public static byte[] Read(Stream input) {
    using var output = new MemoryStream();
    byte last = 0;
    byte sum = 0;
    var step = input.ReadByte();
    while (step >= 0) {
      var next = input.ReadByte();
      if (next < 0) {
        if (step != sum)
          throw new InvalidDataException("the sum is another");
        return output.ToArray();
      }

      last += (byte)step;
      sum += last;
      output.WriteByte(last);
      step = next;
    }

    throw new InvalidDataException("the stream has no sum");
  }

  public static byte[] Read(ReadOnlySpan<byte> data) => Read(new MemoryStream(data.ToArray()));

}
