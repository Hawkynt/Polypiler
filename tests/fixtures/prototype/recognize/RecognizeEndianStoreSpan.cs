// O0141 through a view: consecutive byte stores into a Span<byte>, whose bound is the length of the
// view and not that of the array behind it. Written for this repository.
using System;

namespace Polypiler.Fixtures.Prototype;

public static class RecognizeEndianStoreSpan {

  // expect: O0141
  public static byte[] Little16(byte[] b, int i, uint v) {
    Span<byte> d = b;
    d[i] = (byte)v;
    d[i + 1] = (byte)(v >> 8);
    return b;
  }

  // expect: O0141
  public static byte[] Big32(byte[] b, int i, uint v) {
    Span<byte> d = b;
    d[i] = (byte)(v >> 24);
    d[i + 1] = (byte)(v >> 16);
    d[i + 2] = (byte)(v >> 8);
    d[i + 3] = (byte)v;
    return b;
  }

  // expect: O0141
  public static byte[] Little64(byte[] b, int i, ulong v) {
    Span<byte> d = b;
    d[i] = (byte)v;
    d[i + 1] = (byte)(v >> 8);
    d[i + 2] = (byte)(v >> 16);
    d[i + 3] = (byte)(v >> 24);
    d[i + 4] = (byte)(v >> 32);
    d[i + 5] = (byte)(v >> 40);
    d[i + 6] = (byte)(v >> 48);
    d[i + 7] = (byte)(v >> 56);
    return b;
  }

  // expect: O0141
  public static byte[] Constant32(byte[] b, uint v) {
    Span<byte> d = b;
    d[0] = (byte)v;
    d[1] = (byte)(v >> 8);
    d[2] = (byte)(v >> 16);
    d[3] = (byte)(v >> 24);
    return b;
  }

  // expect: O0141
  public static byte[] Inside(byte[] b, int i, uint v) {
    if (b.Length < 2)
      return b;

    var d = b.AsSpan(1, b.Length - 2);
    d[i] = (byte)(v >> 24);
    d[i + 1] = (byte)(v >> 16);
    d[i + 2] = (byte)(v >> 8);
    d[i + 3] = (byte)v;
    return b;
  }

  // expect: O0141
  public static byte[] Address3(byte[] b, uint v) {
    Span<byte> d = b;
    d[0] = (byte)(v >> 16);
    d[1] = (byte)v;
    d[2] = (byte)(v >> 8);
    return b;
  }

  // expect: -
  public static byte[] TwoViews(byte[] b, int i, uint v) {
    Span<byte> d = b;
    Span<byte> e = b;
    d[i] = (byte)v;
    e[i + 1] = (byte)(v >> 8);
    return b;
  }

  // expect: -
  public static byte[] WrongByte(byte[] b, int i, uint v) {
    Span<byte> d = b;
    d[i] = (byte)v;
    d[i + 1] = (byte)(v >> 16);
    return b;
  }

}
