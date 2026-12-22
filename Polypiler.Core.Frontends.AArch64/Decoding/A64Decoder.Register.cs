using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

public sealed partial class A64Decoder {

  // Arm ARM C4.1.89: data processing - register, by op0 = bit 30, op1 = bit 28, op2 = bits 24:21, op3 = bits 15:10.
  private static Decoded DataProcessingRegister(uint word, ulong address) {
    var op2 = Field(word, 24, 21);
    if (!Bit(word, 28)) {
      if ((op2 & 0b1000) == 0)
        return LogicalShifted(word, address);
      return (op2 & 1) == 0 ? AddSubtractShifted(word, address) : AddSubtractExtended(word, address);
    }

    return op2 switch {
      0b0000 => Field(word, 15, 10) == 0 ? WithCarry(word, address) : Decoded.In("system"), // RMIF, SETF8, SETF16
      0b0010 => ConditionalCompare(word, address),
      0b0100 => ConditionalSelect(word, address),
      0b0110 => Bit(word, 30) ? OneSource(word, address) : TwoSource(word, address),
      >= 0b1000 => ThreeSource(word, address),
      _ => Decoded.In("system")
    };
  }

  private static Decoded LogicalShifted(uint word, ulong address) {
    var sf = Bit(word, 31);
    var amount = (int)Field(word, 15, 10);
    if (!sf && amount >= 32)
      return Decoded.Unallocated;
    var opc = Field(word, 30, 29);
    var invert = Bit(word, 21);
    var shift = (A64Shift)Field(word, 23, 22);
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var mnemonic = (opc, invert) switch {
      (0, false) => A64Mnemonic.And,
      (0, true) => A64Mnemonic.Bic,
      (1, false) => A64Mnemonic.Orr,
      (1, true) => A64Mnemonic.Orn,
      (2, false) => A64Mnemonic.Eor,
      (2, true) => A64Mnemonic.Eon,
      (_, false) => A64Mnemonic.Ands,
      _ => A64Mnemonic.Bics
    };
    var operand = Name(rm, sf) + ShiftText(shift, amount);
    string text;
    if (mnemonic == A64Mnemonic.Orr && rn == 31 && shift == A64Shift.Lsl && amount == 0)
      text = $"mov {Name(rd, sf)}, {Name(rm, sf)}";
    else if (mnemonic == A64Mnemonic.Orn && rn == 31)
      text = $"mvn {Name(rd, sf)}, {operand}";
    else if (mnemonic == A64Mnemonic.Ands && rd == 31)
      text = $"tst {Name(rn, sf)}, {operand}";
    else
      text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf)}, {Name(rn, sf)}, {operand}";
    return Make(word, address, mnemonic, sf, text,
      [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), new Shifted(rm, shift, amount) { Bits = sf ? 64 : 32 }]);
  }

  private static Decoded AddSubtractShifted(uint word, ulong address) {
    var sf = Bit(word, 31);
    var amount = (int)Field(word, 15, 10);
    var kind = Field(word, 23, 22);
    if (kind == 3 || !sf && amount >= 32)
      return Decoded.Unallocated;
    var subtract = Bit(word, 30);
    var flags = Bit(word, 29);
    var shift = (A64Shift)kind;
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var mnemonic = Arithmetic(subtract, flags);
    var operand = Name(rm, sf) + ShiftText(shift, amount);
    string text;
    if (flags && rd == 31)
      text = $"{(subtract ? "cmp" : "cmn")} {Name(rn, sf)}, {operand}";
    else if (subtract && rn == 31)
      text = $"{(flags ? "negs" : "neg")} {Name(rd, sf)}, {operand}";
    else
      text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf)}, {Name(rn, sf)}, {operand}";
    return Make(word, address, mnemonic, sf, text,
      [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), new Shifted(rm, shift, amount) { Bits = sf ? 64 : 32 }]);
  }

  private static Decoded AddSubtractExtended(uint word, ulong address) {
    var sf = Bit(word, 31);
    var amount = (int)Field(word, 12, 10);
    if (Field(word, 23, 22) != 0 || amount > 4)
      return Decoded.Unallocated;
    var subtract = Bit(word, 30);
    var flags = Bit(word, 29);
    var option = (int)Field(word, 15, 13);
    var extend = (A64Extend)option;
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var wideIndex = sf && (option & 0b011) == 0b011;
    var mnemonic = Arithmetic(subtract, flags);
    // LSL is the preferred spelling of UXTW (32-bit) or UXTX (64-bit) where Rd or Rn is the stack pointer.
    var preferLsl = (rd == 31 && !flags || rn == 31) && option == (sf ? 0b011 : 0b010);
    var suffix = preferLsl
      ? amount == 0 ? "" : $", lsl #{amount}"
      : $", {A64Tables.Extend(extend)}" + (amount == 0 ? "" : $" #{amount}");
    var operand = Name(rm, wideIndex) + suffix;
    var text = flags && rd == 31
      ? $"{(subtract ? "cmp" : "cmn")} {Name(rn, sf, true)}, {operand}"
      : $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf, !flags)}, {Name(rn, sf, true)}, {operand}";
    return Make(word, address, mnemonic, sf, text,
      [Reg(rd, sf, flags ? RegisterRole.Zero : RegisterRole.StackPointer), Reg(rn, sf, RegisterRole.StackPointer), new Extended(rm, extend, amount) { Bits = wideIndex ? 64 : 32 }]);
  }

  private static Decoded WithCarry(uint word, ulong address) {
    var sf = Bit(word, 31);
    var subtract = Bit(word, 30);
    var flags = Bit(word, 29);
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var mnemonic = (subtract, flags) switch {
      (false, false) => A64Mnemonic.Adc,
      (false, true) => A64Mnemonic.Adcs,
      (true, false) => A64Mnemonic.Sbc,
      _ => A64Mnemonic.Sbcs
    };
    var text = subtract && rn == 31
      ? $"{(flags ? "ngcs" : "ngc")} {Name(rd, sf)}, {Name(rm, sf)}"
      : $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}";
    return Make(word, address, mnemonic, sf, text, [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero)]);
  }

  private static Decoded ConditionalCompare(uint word, ulong address) {
    if (!Bit(word, 29) || Bit(word, 10) || Bit(word, 4))
      return Decoded.Unallocated;
    var sf = Bit(word, 31);
    var negative = !Bit(word, 30);
    var immediate = Bit(word, 11);
    var condition = (int)Field(word, 15, 12);
    var nzcv = (int)Field(word, 3, 0);
    var rn = Rn(word);
    var second = (int)Field(word, 20, 16);
    A64Operand operand = immediate ? new Immediate((ulong)second) : Reg(second, sf, RegisterRole.Zero);
    var operandText = immediate ? $"#{second}" : Name(second, sf);
    var mnemonic = negative ? A64Mnemonic.Ccmn : A64Mnemonic.Ccmp;
    return Make(word, address, mnemonic, sf, $"{(negative ? "ccmn" : "ccmp")} {Name(rn, sf)}, {operandText}, #{nzcv}, {A64Tables.Condition(condition)}",
      [Reg(rn, sf, RegisterRole.Zero), operand, new NzcvImmediate(nzcv)]) with { Condition = (A64Condition)condition };
  }

  private static Decoded ConditionalSelect(uint word, ulong address) {
    var op2 = Field(word, 11, 10);
    if (Bit(word, 29) || op2 > 1)
      return Decoded.Unallocated;
    var sf = Bit(word, 31);
    var invert = Bit(word, 30);
    var condition = (int)Field(word, 15, 12);
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    var mnemonic = (invert, op2) switch {
      (false, 0) => A64Mnemonic.Csel,
      (false, _) => A64Mnemonic.Csinc,
      (true, 0) => A64Mnemonic.Csinv,
      _ => A64Mnemonic.Csneg
    };
    // CSET, CSETM, CINC, CINV and CNEG: both sources the same register and a condition other than AL and NV, printed inverted.
    var aliased = mnemonic != A64Mnemonic.Csel && rn == rm && condition < 14;
    var inverted = A64Tables.Condition(condition ^ 1);
    string text;
    if (aliased && rn == 31 && mnemonic != A64Mnemonic.Csneg)
      text = $"{(mnemonic == A64Mnemonic.Csinc ? "cset" : "csetm")} {Name(rd, sf)}, {inverted}";
    else if (aliased)
      text = $"{mnemonic switch { A64Mnemonic.Csinc => "cinc", A64Mnemonic.Csinv => "cinv", _ => "cneg" }} {Name(rd, sf)}, {Name(rn, sf)}, {inverted}";
    else
      text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}, {A64Tables.Condition(condition)}";
    return Make(word, address, mnemonic, sf, text, [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero)])
      with { Condition = (A64Condition)condition };
  }

  private static Decoded TwoSource(uint word, ulong address) {
    var sf = Bit(word, 31);
    var opcode = Field(word, 15, 10);
    if (Bit(word, 29))
      return Decoded.In("system"); // SUBPS (memory tagging)
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    A64Mnemonic mnemonic;
    string name;
    switch (opcode) {
      case 0b000010: (mnemonic, name) = (A64Mnemonic.Udiv, "udiv"); break;
      case 0b000011: (mnemonic, name) = (A64Mnemonic.Sdiv, "sdiv"); break;
      case 0b001000: (mnemonic, name) = (A64Mnemonic.Lslv, "lsl"); break;
      case 0b001001: (mnemonic, name) = (A64Mnemonic.Lsrv, "lsr"); break;
      case 0b001010: (mnemonic, name) = (A64Mnemonic.Asrv, "asr"); break;
      case 0b001011: (mnemonic, name) = (A64Mnemonic.Rorv, "ror"); break;
      case >= 0b010000 and <= 0b010111:
        return Crc(word, address, sf, opcode);
      default:
        return Decoded.In("system"); // PACGA, IRG, GMI, SUBP and the CSSC minimum and maximum
    }

    return Make(word, address, mnemonic, sf, $"{name} {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}",
      [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero)]);
  }

  // CRC32{C}{B,H,W,X}: sz = opcode<1:0>, C = opcode<2>; only the doubleword form has sf = 1.
  private static Decoded Crc(uint word, ulong address, bool sf, uint opcode) {
    var size = (int)(opcode & 3);
    if (sf != (size == 3))
      return Decoded.Unallocated;
    var castagnoli = (opcode & 0b100) != 0;
    var name = "crc32" + (castagnoli ? "c" : "") + "bhwx"[size];
    var (rd, rn, rm) = (Rd(word), Rn(word), Rm(word));
    return Make(word, address, System.Enum.Parse<A64Mnemonic>(name, true), false, $"{name} {Name(rd, false)}, {Name(rn, false)}, {Name(rm, sf)}",
      [Reg(rd, false, RegisterRole.Zero), Reg(rn, false, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero)]);
  }

  private static Decoded OneSource(uint word, ulong address) {
    var sf = Bit(word, 31);
    var opcode = Field(word, 15, 10);
    if (Bit(word, 29))
      return Decoded.Unallocated;
    if (Field(word, 20, 16) != 0)
      return Decoded.In("system"); // pointer authentication
    var (mnemonic, name) = (opcode, sf) switch {
      (0, _) => (A64Mnemonic.Rbit, "rbit"),
      (1, _) => (A64Mnemonic.Rev16, "rev16"),
      (2, false) => (A64Mnemonic.Rev, "rev"),
      (2, true) => (A64Mnemonic.Rev32, "rev32"),
      (3, true) => (A64Mnemonic.Rev, "rev"),
      (4, _) => (A64Mnemonic.Clz, "clz"),
      (5, _) => (A64Mnemonic.Cls, "cls"),
      _ => (A64Mnemonic.Opaque, "")
    };
    if (mnemonic == A64Mnemonic.Opaque)
      return opcode == 3 ? Decoded.Unallocated : Decoded.In("system"); // CTZ, CNT, ABS of CSSC
    var (rd, rn) = (Rd(word), Rn(word));
    return Make(word, address, mnemonic, sf, $"{name} {Name(rd, sf)}, {Name(rn, sf)}", [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero)]);
  }

  private static Decoded ThreeSource(uint word, ulong address) {
    var sf = Bit(word, 31);
    var op31 = Field(word, 23, 21);
    var subtract = Bit(word, 15);
    if (Field(word, 30, 29) != 0)
      return Decoded.Unallocated;
    var (rd, rn, rm, ra) = (Rd(word), Rn(word), Rm(word), (int)Field(word, 14, 10));
    if (op31 == 0) {
      var plain = subtract ? A64Mnemonic.Msub : A64Mnemonic.Madd;
      var text = ra == 31
        ? $"{(subtract ? "mneg" : "mul")} {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}"
        : $"{(subtract ? "msub" : "madd")} {Name(rd, sf)}, {Name(rn, sf)}, {Name(rm, sf)}, {Name(ra, sf)}";
      return Make(word, address, plain, sf, text,
        [Reg(rd, sf, RegisterRole.Zero), Reg(rn, sf, RegisterRole.Zero), Reg(rm, sf, RegisterRole.Zero), Reg(ra, sf, RegisterRole.Zero)]);
    }

    if (!sf)
      return Decoded.Unallocated;
    if (op31 is 0b010 or 0b110) {
      if (subtract || ra != 31)
        return Decoded.Unallocated;
      var high = op31 == 0b010 ? A64Mnemonic.Smulh : A64Mnemonic.Umulh;
      return Make(word, address, high, true, $"{(op31 == 0b010 ? "smulh" : "umulh")} {Name(rd, true)}, {Name(rn, true)}, {Name(rm, true)}",
        [Reg(rd, true, RegisterRole.Zero), Reg(rn, true, RegisterRole.Zero), Reg(rm, true, RegisterRole.Zero)]);
    }

    if (op31 is not (0b001 or 0b101))
      return Decoded.Unallocated;
    var signed = op31 == 0b001;
    var mnemonic = (signed, subtract) switch {
      (true, false) => A64Mnemonic.Smaddl,
      (true, true) => A64Mnemonic.Smsubl,
      (false, false) => A64Mnemonic.Umaddl,
      _ => A64Mnemonic.Umsubl
    };
    var prefix = signed ? "s" : "u";
    var longText = ra == 31
      ? $"{prefix}{(subtract ? "mnegl" : "mull")} {Name(rd, true)}, {Name(rn, false)}, {Name(rm, false)}"
      : $"{mnemonic.ToString().ToLowerInvariant()} {Name(rd, true)}, {Name(rn, false)}, {Name(rm, false)}, {Name(ra, true)}";
    return Make(word, address, mnemonic, true, longText,
      [Reg(rd, true, RegisterRole.Zero), Reg(rn, false, RegisterRole.Zero), Reg(rm, false, RegisterRole.Zero), Reg(ra, true, RegisterRole.Zero)]);
  }

  private static A64Mnemonic Arithmetic(bool subtract, bool flags) => (subtract, flags) switch {
    (false, false) => A64Mnemonic.Add,
    (false, true) => A64Mnemonic.Adds,
    (true, false) => A64Mnemonic.Sub,
    _ => A64Mnemonic.Subs
  };

  private static string ShiftText(A64Shift shift, int amount) => shift == A64Shift.Lsl && amount == 0 ? "" : $", {A64Tables.Shift(shift)} #{amount}";

}
