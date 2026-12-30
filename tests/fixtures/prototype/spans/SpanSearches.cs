// Searches of spans: the first and the last place of a value or of a run, and the length of a common prefix.
// Written for this repository.
using System;

namespace Polypiler.Fixtures.Prototype;

public static class SpanSearches {

  // The length of the match of the data at two places, no longer than the rest behind the second.
  public static int MatchLength(byte[] data, int candidate, int position) {
    ReadOnlySpan<byte> all = data;
    return all[candidate..].CommonPrefixLength(all[position..]);
  }

  // The length of a name that zeros fill up.
  public static int NameLength(byte[] field) {
    var end = field.AsSpan().IndexOf((byte)0);
    return end < 0 ? field.Length : end;
  }

  // Where the padding at the end begins, and -1 for a field of padding alone.
  public static int LastUsed(byte[] field) => field.AsSpan().Contains((byte)1) ? field.AsSpan().LastIndexOf((byte)1) : -1;

  // The first opcode of a call or a jump.
  public static int Branch(byte[] code, int from) => code.AsSpan(from).IndexOfAny((byte)0xE8, (byte)0xE9);

  // Whether anything but zeros is there.
  public static bool IsBlank(byte[] sector) => sector.AsSpan().IndexOfAnyExcept((byte)0) < 0;

}
