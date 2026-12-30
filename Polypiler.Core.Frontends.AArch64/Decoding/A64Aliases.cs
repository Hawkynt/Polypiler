namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// The alias conditions of the Arm ARM instruction pages (chapter C6): which preferred disassembly an
/// encoding has. The decoder keeps the canonical instruction; these choose only its text.
/// </summary>
internal static class A64Aliases {

  /// <summary>
  /// Whether one <c>MOVZ</c> or <c>MOVN</c> of a register of <paramref name="width"/> bits writes
  /// <paramref name="value"/>. <c>ORR</c> of a bitmask immediate with the zero register is spelled <c>MOV</c>
  /// only where it does not: that is the test <c>llvm-mc</c> applies to the value, which is stricter than the
  /// encoding test <c>MoveWidePreferred</c> of the Arm ARM (a 17-bit run of ones such as <c>0x1ffff</c> passes
  /// the Arm test and is a <c>MOVN</c> of <c>0xfffe0000</c>).
  /// </summary>
  public static bool MoveWideWrites(ulong value, int width) {
    var mask = width == 64 ? ulong.MaxValue : 0xFFFF_FFFFUL;
    return OneHalfword(value & mask, width) || OneHalfword(~value & mask, width);
  }

  // Whether a value has its nonzero bits within one aligned halfword.
  private static bool OneHalfword(ulong value, int width) {
    for (var shift = 0; shift < width; shift += 16)
      if ((value & ~(0xFFFFUL << shift)) == 0)
        return true;
    return false;
  }

  /// <summary>
  /// <c>BFXPreferred</c> (Arm ARM, shared pseudo-code): whether a bitfield move is spelled as an extract. Its first two
  /// tests (<c>imms &lt; immr</c>, and <c>imms</c> selecting the top bit) are the callers' earlier aliases, so only the
  /// sign- and zero-extensions remain to rule out.
  /// </summary>
  public static bool BfxPreferred(bool sf, bool unsigned, int imms, int immr)
    => immr != 0 || (sf ? unsigned || imms is not (7 or 15 or 31) : imms is not (7 or 15));

  /// <summary>The text of <c>SBFM</c>, <c>BFM</c> or <c>UBFM</c> (opc 0, 1, 2) by the alias table of each page.</summary>
  public static string Bitfield(int opc, bool sf, int rd, int rn, int immr, int imms) {
    var size = sf ? 64 : 32;
    var d = A64Tables.Register(rd, sf, false);
    var n = A64Tables.Register(rn, sf, false);
    var lsb = Modulo(-immr, size);
    switch (opc) {
      case 0:
        if (imms == size - 1)
          return $"asr {d}, {n}, #{immr}";
        if (imms < immr)
          return $"sbfiz {d}, {n}, #{lsb}, #{imms + 1}";
        if (BfxPreferred(sf, false, imms, immr))
          return $"sbfx {d}, {n}, #{immr}, #{imms - immr + 1}";
        // What BFXPreferred leaves is immr = 0 with imms 7, 15 or (64-bit) 31: a sign extension.
        return $"{imms switch { 7 => "sxtb", 15 => "sxth", _ => "sxtw" }} {d}, {A64Tables.Register(rn, false, false)}";
      case 1:
        if (imms < immr)
          return $"bfi {d}, {n}, #{lsb}, #{imms + 1}";
        return $"bfxil {d}, {n}, #{immr}, #{imms - immr + 1}";
      default:
        if (imms != size - 1 && imms + 1 == immr)
          return $"lsl {d}, {n}, #{size - 1 - imms}";
        if (imms == size - 1)
          return $"lsr {d}, {n}, #{immr}";
        if (imms < immr)
          return $"ubfiz {d}, {n}, #{lsb}, #{imms + 1}";
        if (BfxPreferred(sf, true, imms, immr))
          return $"ubfx {d}, {n}, #{immr}, #{imms - immr + 1}";
        // BFXPreferred excludes only immr = 0 with imms 7 or 15 in a 32-bit register.
        return $"{(imms == 7 ? "uxtb" : "uxth")} {d}, {n}";
    }
  }

  private static int Modulo(int value, int modulus) => ((value % modulus) + modulus) % modulus;

}
