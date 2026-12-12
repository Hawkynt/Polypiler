using System.Numerics;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// The bit masks of the logical immediates and the bitfield instructions: the shared pseudo-code
/// <c>DecodeBitMasks</c> of the Arm Architecture Reference Manual (DDI 0487, J1.1.3), computed for every
/// encoding rather than looked up.
/// </summary>
public static class A64BitMasks {

  /// <summary>
  /// Decodes <c>N:imms:immr</c> into the mask a logical immediate stands for (<paramref name="wmask"/>) and the
  /// mask a bitfield instruction keeps (<paramref name="tmask"/>).
  /// </summary>
  /// <param name="n">The <c>N</c> bit, 0 or 1.</param>
  /// <param name="imms">The 6-bit <c>imms</c> field.</param>
  /// <param name="immr">The 6-bit <c>immr</c> field.</param>
  /// <param name="width">The register width, 32 or 64.</param>
  /// <param name="wmask">The element pattern rotated right by <c>immr</c> and replicated across the width.</param>
  /// <param name="tmask">The run of ones of the element without rotation, replicated across the width.</param>
  /// <param name="immediate">Whether the encoding is a logical immediate, for which a run of all ones of an element is reserved.</param>
  /// <returns><see langword="false"/> for a reserved encoding: no element size, an element wider than the register, or an all-ones run of a logical immediate.</returns>
  public static bool TryDecode(int n, int imms, int immr, int width, out ulong wmask, out ulong tmask, bool immediate = true) {
    wmask = 0;
    tmask = 0;
    // len = HighestSetBit(N:NOT(imms)); the element size is 2^len.
    var combined = (n << 6) | (~imms & 0x3F);
    if (combined == 0)
      return false;
    var length = 31 - BitOperations.LeadingZeroCount((uint)combined);
    if (length < 1)
      return false;
    var size = 1 << length;
    if (size > width)
      return false;
    var levels = size - 1;
    if (immediate && (imms & levels) == levels)
      return false;
    var s = imms & levels;
    var r = immr & levels;
    var diff = (s - r) & levels;
    var elementMask = size == 64 ? ulong.MaxValue : (1UL << size) - 1;
    var welem = Ones(s + 1);
    var telem = Ones(diff + 1);
    wmask = Replicate(RotateRight(welem, r, size, elementMask), size, width);
    tmask = Replicate(telem, size, width);
    return true;
  }

  private static ulong Ones(int count) => count >= 64 ? ulong.MaxValue : (1UL << count) - 1;

  private static ulong RotateRight(ulong value, int amount, int size, ulong elementMask)
    => amount == 0 ? value : ((value >> amount) | (value << (size - amount))) & elementMask;

  private static ulong Replicate(ulong element, int size, int width) {
    var result = 0UL;
    for (var position = 0; position < width; position += size)
      result |= element << position;
    return width == 64 ? result : result & 0xFFFF_FFFFUL;
  }

}
