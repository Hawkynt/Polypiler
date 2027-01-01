using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

public sealed partial class ArmDecoder {

  // Arm ARM A5.5: B and BL, target = address + 8 + imm24:'00' sign-extended.
  private static Decoded Branch(uint word, ulong address) {
    var offset = SignExtend(Field(word, 23, 0) << 2, 26);
    var target = Target(address, offset);
    var link = Bit(word, 24);
    var conditional = ConditionOf(word) != ArmCondition.Al;
    var flow = link ? FlowKind.Call : conditional ? FlowKind.ConditionalJump : FlowKind.Jump;
    return Make(word, address, link ? ArmMnemonic.Bl : ArmMnemonic.B, false, Text(Name(link ? "bl" : "b", word), A32Tables.Decimal(offset)),
      [new Label(target)], flow, target);
  }

  // Arm ARM A5.2.12: op = bits 22:21, op2 = bits 6:4 (bit 7 clear), B = bit 9.
  private static Decoded Miscellaneous(uint word, ulong address) {
    var op = Field(word, 22, 21);
    var rm = Field(word, 3, 0);
    switch (Field(word, 6, 4)) {
      case 0b000:
        return Decoded.In("system"); // MRS, MSR and their banked-register forms
      case 0b001 when op == 0b01:
        if (Field(word, 19, 8) != 0xFFF)
          return Decoded.Unpredictable("bits 19:8 of BX are not all ones");
        return Make(word, address, ArmMnemonic.Bx, false, Text(Name("bx", word), R(rm)), [Reg(rm)], WritesPc(word, rm == 14));
      case 0b001 when op == 0b11: {
        var rd = Field(word, 15, 12);
        if (Field(word, 19, 16) != 0xF || Field(word, 11, 8) != 0xF)
          return Decoded.Unpredictable("bits 19:16 and 11:8 of CLZ are not all ones");
        if (rd == 15 || rm == 15)
          return Decoded.Unpredictable("the PC as a CLZ operand");
        return Make(word, address, ArmMnemonic.Clz, false, Text(Name("clz", word), R(rd), R(rm)), [Reg(rd), Reg(rm)]);
      }
      case 0b010 when op == 0b01:
        return Decoded.In("system"); // BXJ
      case 0b011 when op == 0b01:
        if (Field(word, 19, 8) != 0xFFF)
          return Decoded.Unpredictable("bits 19:8 of BLX are not all ones");
        if (rm == 15)
          return Decoded.Unpredictable("BLX to the PC");
        return Make(word, address, ArmMnemonic.Blx, false, Text(Name("blx", word), R(rm)), [Reg(rm)], FlowKind.IndirectCall);
      case 0b101:
        return Decoded.In("dsp"); // QADD, QSUB, QDADD, QDSUB
      case 0b110 when op == 0b11:
        return Decoded.In("system", FlowKind.Return); // ERET
      case 0b111 when op == 0b01: {
        if (ConditionOf(word) != ArmCondition.Al)
          return Decoded.Unpredictable("a conditional BKPT");
        var value = Field(word, 19, 8) << 4 | rm;
        return Make(word, address, ArmMnemonic.Bkpt, false, Text("bkpt", A32Tables.Decimal(value)), [new Immediate(value)], FlowKind.Trap);
      }
      case 0b111 when op != 0b00:
        return Decoded.In("system", FlowKind.Trap); // HVC, SMC
      default:
        return Decoded.Undefined;
    }
  }

  // Arm ARM A5.6: the coprocessor instructions and SVC.
  private static Decoded CoprocessorAndSupervisorCall(uint word, ulong address) {
    var op1 = Field(word, 25, 20);
    if ((op1 & 0b111110) == 0)
      return Decoded.Undefined;
    if ((op1 & 0b110000) == 0b110000) {
      var value = Field(word, 23, 0);
      return Make(word, address, ArmMnemonic.Svc, false, Text(Name("svc", word), A32Tables.Decimal(value)), [new Immediate(value)], FlowKind.Trap);
    }
    return Decoded.In("float-simd");
  }

  // Arm ARM A5.7: the unconditional instructions of condition 1111; op1 = bits 27:20.
  private static Decoded Unconditional(uint word, ulong address) {
    var op1 = Field(word, 27, 20);
    if (op1 >> 5 == 0b101) {
      // BLX (immediate): the target is in Thumb state, address + 8 + imm24:H:'0'.
      var offset = SignExtend(Field(word, 23, 0) << 2 | Field(word, 24, 24) << 1, 26);
      var target = Target(address, offset);
      return Make(word, address, ArmMnemonic.Blx, false, Text("blx", A32Tables.Decimal(offset)), [new Label(target)], FlowKind.Call, target);
    }
    if (op1 >> 7 == 0)
      return MemoryHintsAndAdvancedSimd(word);
    if ((op1 & 0b11100101) == 0b10000100 || (op1 & 0b11100101) == 0b10000001)
      return Decoded.In("system", (op1 & 0b101) == 0b001 ? FlowKind.Return : FlowKind.Sequential); // SRS, RFE
    if (op1 >> 5 == 0b110 && (op1 & 0b11111010) != 0b11000000 || op1 >> 4 == 0b1110 || op1 is 0b11000100 or 0b11000101)
      return Decoded.In("float-simd"); // STC2, LDC2, MCRR2, MRRC2, CDP2, MCR2, MRC2
    return Decoded.Undefined;
  }

  // Arm ARM A5.7.1: CPS, SETEND, Advanced SIMD, the preload hints and the barriers.
  private static Decoded MemoryHintsAndAdvancedSimd(uint word) {
    var op1 = Field(word, 26, 20);
    if (op1 >> 5 == 0b01 || (op1 & 0b1110001) == 0b1000000)
      return Decoded.In("float-simd"); // Advanced SIMD data processing, element and structure loads and stores
    if (op1 == 0b0010000)
      return Decoded.In("system"); // CPS, SETEND
    if (op1 == 0b1010111)
      return Field(word, 7, 4) == 0b0001 ? Decoded.In("atomic") : Decoded.In("system"); // CLREX; DSB, DMB, ISB
    if (op1 >> 4 is 0b100 or 0b101 or 0b110 or 0b111)
      return Decoded.In("system"); // PLD, PLDW, PLI
    return Decoded.Undefined;
  }

  private static long SignExtend(uint value, int bits) => (long)((ulong)value << (64 - bits)) >> (64 - bits);

  // The target of a branch in the 32-bit address space: address + 8 + offset, wrapping as the PC does.
  private static ulong Target(ulong address, long offset) => (address + 8 + (ulong)offset) & 0xFFFF_FFFF;

}
