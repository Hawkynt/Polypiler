// Elements of spans passed by ref, out and in (#3873, ADR 0013): the reference names the element of the
// memory behind the span, so two spans over one array, and the array itself, see each other's writes.
// Written for this repository.
using System;

namespace Polypiler.Fixtures.Prototype.References;

public static class SpanElements {

  private static int _asked;

  private static void Mix(ref uint x, ref uint y) {
    x += y;
    y ^= x << 3;
  }

  private static void AddBoth(ref int a, ref int b) {
    a += 1;
    b += 10;
  }

  private static void MixTwice(ref uint x, ref uint y) {
    Mix(ref x, ref y);
    Mix(ref y, ref x);
  }

  // The adaptive bit of a range coder: the probability is an element of the model.
  private static int Bit(ref ushort probability, int bit) {
    if (bit == 0)
      probability += (ushort)((2048 - probability) >> 5);
    else
      probability -= (ushort)(probability >> 5);

    return probability;
  }

  private static void Low(int value, out byte low) => low = (byte)value;

  private static double Twice(in double value) => value * 2;

  private static int Asked(int index) {
    ++_asked;
    return index;
  }

  // Two elements of memory of the stack, by ref and passed on.
  public static uint Words(uint seed) {
    Span<uint> s = stackalloc uint[4];
    s[0] = seed;
    s[1] = 3;
    s[2] = seed * 5;
    Mix(ref s[0], ref s[1]);
    MixTwice(ref s[2], ref s[3]);
    return s[0] ^ s[1] ^ s[2] ^ (s[3] << 1);
  }

  // Two references to one element: each sees the other's write, start + 11.
  public static int Same(int start) {
    Span<int> s = new int[3];
    s[1] = start;
    AddBoth(ref s[1], ref s[1]);
    return s[1];
  }

  // A part of an array and the array: s[0] is a[2].
  public static int Part(int start) {
    var a = new int[6];
    var s = a.AsSpan(2, 3);
    AddBoth(ref s[0], ref s[2]);
    AddBoth(ref a[2], ref s[0]);
    return a[2] * 1000 + a[4] * 10 + start;
  }

  // The element of a span that is made where it is passed.
  public static int Sliced(int at) {
    var a = new int[6];
    var s = a.AsSpan(1);
    AddBoth(ref s.Slice(at)[0], ref s.Slice(at, 2)[1]);
    return a[1] + a[2] * 100 + a[3] * 10000;
  }

  // An index that is computed in a loop.
  public static int Model(int bits) {
    Span<ushort> model = new ushort[8];
    for (var i = 0; i < model.Length; ++i)
      model[i] = 1024;

    var sum = 0;
    var at = 1;
    for (var i = 0; i < 3; ++i) {
      var bit = (bits >> i) & 1;
      sum += Bit(ref model[at], bit);
      at = (at << 1) | bit;
    }

    return sum * 10 + at;
  }

  // out and in.
  public static double OutAndIn(int value) {
    Span<byte> b = stackalloc byte[2];
    Low(value, out b[1]);
    Span<double> d = new double[2];
    d[1] = b[1] + 0.5;
    return Twice(in d[1]);
  }

  // An index outside traps where the reference is bound, before the call and before the next argument.
  public static int Outside(int index) {
    Span<int> s = new int[2];
    _asked = 0;
    try {
      AddBoth(ref s[Asked(index)], ref s[Asked(1)]);
    } catch (IndexOutOfRangeException) {
      return -100 - _asked;
    }

    return s[0] * 100 + s[1];
  }

}
