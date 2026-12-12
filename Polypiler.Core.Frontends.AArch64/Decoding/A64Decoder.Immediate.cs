using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

public sealed partial class A64Decoder {

  // Arm ARM C4.1.86: data processing - immediate, by op1 = bits 25:23.
  private static Decoded DataProcessingImmediate(uint word, ulong address) => Field(word, 25, 23) switch {
    0b000 or 0b001 => PcRelative(word, address),
    0b010 => AddSubtractImmediate(word, address),
    0b011 => Decoded.In("system"), // with tags (memory tagging)
    0b100 => LogicalImmediate(word, address),
    0b101 => MoveWide(word, address),
    0b110 => Bitfield(word, address),
    _ => Extract(word, address)
  };

  private static Decoded PcRelative(uint word, ulong address) {
    var page = Bit(word, 31);
    var offset = SignExtend((Field(word, 23, 5) << 2) | Field(word, 30, 29), 21);
    var rd = Rd(word);
    if (page) {
      var bytes = offset << 12;
      var target = (address & ~0xFFFUL) + (ulong)bytes;
      return Make(word, address, A64Mnemonic.Adrp, true, $"adrp {Name(rd, true)}, #{bytes}", [Reg(rd, true, RegisterRole.Zero), new Label(target)]);
    }

    return Make(word, address, A64Mnemonic.Adr, true, $"adr {Name(rd, true)}, #{offset}", [Reg(rd, true, RegisterRole.Zero), new Label(address + (ulong)offset)]);
  }

  private static Decoded AddSubtractImmediate(uint word, ulong address) {
    var sf = Bit(word, 31);
    var subtract = Bit(word, 30);
    var flags = Bit(word, 29);
    var shifted = Bit(word, 22);
    var imm12 = Field(word, 21, 10);
    var (rd, rn) = (Rd(word), Rn(word));
    var mnemonic = (subtract, flags) switch {
      (false, false) => A64Mnemonic.Add,
      (false, true) => A64Mnemonic.Adds,
      (true, false) => A64Mnemonic.Sub,
      _ => A64Mnemonic.Subs
    };
    var immediate = $"#{imm12}" + (shifted ? ", lsl #12" : "");
    string text;
    if (!subtract && !flags && !shifted && imm12 == 0 && (rd == 31 || rn == 31))
      text = $"mov {Name(rd, sf, true)}, {Name(rn, sf, true)}";
    else if (flags && rd == 31)
      text = $"{(subtract ? "cmp" : "cmn")} {Name(rn, sf, true)}, {immediate}";
    else
      text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf, !flags)}, {Name(rn, sf, true)}, {immediate}";
    return Make(word, address, mnemonic, sf, text,
      [Reg(rd, sf, flags ? RegisterRole.Zero : RegisterRole.StackPointer), Reg(rn, sf, RegisterRole.StackPointer), new Immediate((ulong)imm12 << (shifted ? 12 : 0))]);
  }

  private static Decoded LogicalImmediate(uint word, ulong address) {
    var sf = Bit(word, 31);
    var opc = Field(word, 30, 29);
    var n = (int)Field(word, 22, 22);
    var immr = (int)Field(word, 21, 16);
    var imms = (int)Field(word, 15, 10);
    if (!sf && n == 1 || !A64BitMasks.TryDecode(n, imms, immr, sf ? 64 : 32, out var mask, out _))
      return Decoded.Unallocated;
    var (rd, rn) = (Rd(word), Rn(word));
    var mnemonic = opc switch { 0 => A64Mnemonic.And, 1 => A64Mnemonic.Orr, 2 => A64Mnemonic.Eor, _ => A64Mnemonic.Ands };
    var setsFlags = opc == 3;
    string text;
    if (opc == 1 && rn == 31 && !A64Aliases.MoveWideWrites(mask, sf ? 64 : 32))
      text = $"mov {Name(rd, sf, true)}, {Signed(mask, sf)}";
    else if (setsFlags && rd == 31)
      text = $"tst {Name(rn, sf)}, {A64Tables.Hex(mask)}";
    else
      text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf, !setsFlags)}, {Name(rn, sf)}, {A64Tables.Hex(mask)}";
    return Make(word, address, mnemonic, sf, text,
      [Reg(rd, sf, setsFlags ? RegisterRole.Zero : RegisterRole.StackPointer), Reg(rn, sf, RegisterRole.Zero), new Immediate(mask)]);
  }

  private static Decoded MoveWide(uint word, ulong address) {
    var sf = Bit(word, 31);
    var opc = Field(word, 30, 29);
    var hw = (int)Field(word, 22, 21);
    var imm16 = Field(word, 20, 5);
    if (opc == 1 || !sf && hw >= 2)
      return Decoded.Unallocated;
    var rd = Rd(word);
    var shift = hw * 16;
    var shifted = (ulong)imm16 << shift;
    var width = sf ? ulong.MaxValue : 0xFFFF_FFFFUL;
    var mnemonic = opc switch { 0 => A64Mnemonic.Movn, 2 => A64Mnemonic.Movz, _ => A64Mnemonic.Movk };
    var plain = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf)}, #{imm16}" + (shift == 0 ? "" : $", lsl #{shift}");
    var text = mnemonic switch {
      A64Mnemonic.Movz when !(imm16 == 0 && hw != 0) => $"mov {Name(rd, sf)}, {Signed(shifted, sf)}",
      A64Mnemonic.Movn when !(imm16 == 0 && hw != 0) && !(!sf && imm16 == 0xFFFF) => $"mov {Name(rd, sf)}, {Signed(~shifted & width, sf)}",
      _ => plain
    };
    return Make(word, address, mnemonic, sf, text, [Reg(rd, sf, RegisterRole.Zero), new Immediate(shifted), new Immediate((ulong)shift)]);
  }

  private static Decoded Bitfield(uint word, ulong address) {
    var sf = Bit(word, 31);
    var opc = (int)Field(word, 30, 29);
    var n = Bit(word, 22);
    var immr = (int)Field(word, 21, 16);
    var imms = (int)Field(word, 15, 10);
    if (opc == 3 || sf != n || !sf && ((immr | imms) & 0x20) != 0)
      return Decoded.Unallocated;
    var (rd, rn) = (Rd(word), Rn(word));
    var mnemonic = opc switch { 0 => A64Mnemonic.Sbfm, 1 => A64Mnemonic.Bfm, _ => A64Mnemonic.Ubfm };
    return Make(word, address, mnemonic, sf, A64Aliases.Bitfield(opc, sf, rd, rn, immr, imms),
      [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), new Immediate((ulong)immr), new Immediate((ulong)imms)]);
  }

  private static Decoded Extract(uint word, ulong address) {
    var sf = Bit(word, 31);
    var imms = (int)Field(word, 15, 10);
    if (Field(word, 30, 29) != 0 || Bit(word, 21) || sf != Bit(word, 22) || !sf && imms >= 32)
      return Decoded.Unallocated;
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var text = rn == rm
      ? $"ror {Name(rd, sf)}, {Name(rn, sf)}, #{imms}"
      : $"extr {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}, #{imms}";
    return Make(word, address, A64Mnemonic.Extr, sf, text,
      [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero), new Immediate((ulong)imms)]);
  }

  // A MOV immediate prints the value as the signed number of the register's width.
  private static string Signed(ulong value, bool sf) => A64Tables.Decimal(sf ? (long)value : (int)(uint)value);

}
