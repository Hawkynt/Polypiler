using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

public sealed partial class ArmDecoder {

  // Arm ARM A5.3: LDR, STR, LDRB, STRB with an immediate (A = 0) or a shifted register (A = 1) offset; P = 0 with
  // W = 1 are the unprivileged LDRT, STRT, LDRBT and STRBT.
  private static Decoded LoadStoreWord(uint word, ulong address) {
    var (pre, add, isByte, writeBack, load) = (Bit(word, 24), Bit(word, 23), Bit(word, 22), Bit(word, 21), Bit(word, 20));
    if (!pre && writeBack)
      return Decoded.In("system");
    var (rn, rt) = (Field(word, 19, 16), Field(word, 15, 12));
    var registerOffset = Bit(word, 25);
    var wback = !pre || writeBack;
    var (mnemonic, name) = (load, isByte) switch {
      (true, false) => (ArmMnemonic.Ldr, "ldr"),
      (false, false) => (ArmMnemonic.Str, "str"),
      (true, true) => (ArmMnemonic.Ldrb, "ldrb"),
      _ => (ArmMnemonic.Strb, "strb")
    };
    ArmOperand offset;
    if (registerOffset) {
      var rm = Field(word, 3, 0);
      if (rm == 15)
        return Decoded.Unpredictable("the PC as the offset register");
      if (wback && rn == 15)
        return Decoded.Unpredictable("writeback to the PC");
      offset = ImmediateShift(R(rm), Field(word, 6, 5), Field(word, 11, 7));
    } else {
      offset = new Immediate(Field(word, 11, 0));
      if (wback && rn == 15)
        return Decoded.Unpredictable("writeback to the PC");
    }
    if (isByte && rt == 15)
      return Decoded.Unpredictable("the PC as a byte transfer register");
    if (wback && rn == rt)
      return Decoded.Unpredictable("writeback to the transfer register");
    var memory = new Memory(R(rn), offset, add, pre, writeBack);
    var flow = load && rt == 15 ? WritesPc(word, rn == 13 && !pre && add && offset is Immediate { Value: 4 }) : FlowKind.Sequential;
    return Make(word, address, mnemonic, false, Text(Name(name, word), R(rt), memory.Format()), [Reg(rt), memory], flow);
  }

  // Arm ARM A5.2.8: STRH, LDRH, LDRD, LDRSB, STRD, LDRSH with an immediate (bit 22 set) or a register offset.
  private static Decoded ExtraLoadStore(uint word, ulong address) {
    var (pre, add, immediate, writeBack, load) = (Bit(word, 24), Bit(word, 23), Bit(word, 22), Bit(word, 21), Bit(word, 20));
    var (rn, rt, rm) = (Field(word, 19, 16), Field(word, 15, 12), Field(word, 3, 0));
    var wback = !pre || writeBack;
    var (mnemonic, name) = (Field(word, 6, 5), load) switch {
      (0b01, false) => (ArmMnemonic.Strh, "strh"),
      (0b01, true) => (ArmMnemonic.Ldrh, "ldrh"),
      (0b10, false) => (ArmMnemonic.Ldrd, "ldrd"),
      (0b10, true) => (ArmMnemonic.Ldrsb, "ldrsb"),
      (_, false) => (ArmMnemonic.Strd, "strd"),
      _ => (ArmMnemonic.Ldrsh, "ldrsh")
    };
    ArmOperand offset;
    if (immediate)
      offset = new Immediate(Field(word, 11, 8) << 4 | rm);
    else {
      if (Field(word, 11, 8) != 0)
        return Decoded.Unpredictable("bits 11:8 of a register offset are not zero");
      if (rm == 15)
        return Decoded.Unpredictable("the PC as the offset register");
      offset = new Register(R(rm));
    }
    var memory = new Memory(R(rn), offset, add, pre, writeBack);
    if (mnemonic is ArmMnemonic.Ldrd or ArmMnemonic.Strd) {
      if (rt % 2 != 0)
        return Decoded.Unpredictable("Rt of a dual transfer is odd");
      if (rt == 14)
        return Decoded.Unpredictable("the PC as the second transfer register");
      if (wback && (rn == 15 || rn == rt || rn == rt + 1))
        return Decoded.Unpredictable("writeback to a transfer register or the PC");
      if (mnemonic == ArmMnemonic.Ldrd && !immediate && (rm == rt || rm == rt + 1))
        return Decoded.Unpredictable("the offset register is loaded");
      return Make(word, address, mnemonic, false, Text(Name(name, word), R(rt), R(rt + 1), memory.Format()), [Reg(rt), Reg(rt + 1), memory]);
    }
    if (rt == 15)
      return Decoded.Unpredictable("the PC as a halfword or byte transfer register");
    if (wback && (rn == 15 || rn == rt))
      return Decoded.Unpredictable("writeback to the transfer register or the PC");
    return Make(word, address, mnemonic, false, Text(Name(name, word), R(rt), memory.Format()), [Reg(rt), memory]);
  }

  // Arm ARM A5.5: LDM and STM in the four modes of bits 24:23; bit 22 (S) selects the user registers or an
  // exception return.
  private static Decoded BlockTransfer(uint word, ulong address) {
    var (writeBack, load) = (Bit(word, 21), Bit(word, 20));
    var rn = Field(word, 19, 16);
    var list = Field(word, 15, 0);
    if (Bit(word, 22))
      return Decoded.In("system", load && Bit(word, 15) ? FlowKind.Return : FlowKind.Sequential);
    if (list == 0)
      return Decoded.Unpredictable("an empty register list");
    if (rn == 15)
      return Decoded.Unpredictable("the PC as the base register");
    if (load && writeBack && Bit(word, (int)rn))
      return Decoded.Unpredictable("a loaded base register with writeback");
    var (mnemonic, name) = (Field(word, 24, 23), load) switch {
      (0b00, true) => (ArmMnemonic.Ldmda, "ldmda"),
      (0b01, true) => (ArmMnemonic.Ldm, "ldm"),
      (0b10, true) => (ArmMnemonic.Ldmdb, "ldmdb"),
      (_, true) => (ArmMnemonic.Ldmib, "ldmib"),
      (0b00, false) => (ArmMnemonic.Stmda, "stmda"),
      (0b01, false) => (ArmMnemonic.Stm, "stm"),
      (0b10, false) => (ArmMnemonic.Stmdb, "stmdb"),
      _ => (ArmMnemonic.Stmib, "stmib")
    };
    var registers = new RegisterList([.. Enumerable.Range(0, 16).Where(bit => Bit(list, bit)).Select(bit => R((uint)bit))]);
    var flow = load && Bit(list, 15) ? WritesPc(word, rn == 13 && writeBack && mnemonic == ArmMnemonic.Ldm) : FlowKind.Sequential;
    var operands = ImmutableArray.Create<ArmOperand>(Reg(rn), registers);
    // PUSH and POP are STMDB SP! and LDM SP! with two registers or more; a single one prints as the multiple form.
    if (rn == 13 && writeBack && BitOperations.PopCount(list) > 1 && mnemonic is ArmMnemonic.Stmdb or ArmMnemonic.Ldm)
      return Make(word, address, mnemonic, false, Name(load ? "pop" : "push", word) + " " + registers.Format(), operands, flow);
    return Make(word, address, mnemonic, false, Text(Name(name, word), R(rn) + (writeBack ? "!" : ""), registers.Format()), operands, flow);
  }

}
