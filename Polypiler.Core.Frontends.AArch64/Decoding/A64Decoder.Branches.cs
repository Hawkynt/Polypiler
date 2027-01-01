using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

public sealed partial class A64Decoder {

  // Arm ARM C4.1.87: branches, exception generating and system instructions, by op0 = bits 31:29.
  private static Decoded BranchesAndSystem(uint word, ulong address) {
    var op0 = Field(word, 31, 29);
    return op0 switch {
      0b000 or 0b100 => UnconditionalImmediate(word, address),
      0b001 or 0b101 => Bit(word, 25) ? TestAndBranch(word, address) : CompareAndBranch(word, address),
      0b010 => ConditionalBranch(word, address),
      0b110 => Field(word, 25, 24) switch {
        0b00 => ExceptionGeneration(word, address),
        0b01 => Field(word, 23, 22) == 0 ? SystemInstruction(word, address) : PairMove(word),
        _ => BranchRegister(word, address)
      },
      _ => Decoded.Unallocated
    };
  }

  private static Decoded UnconditionalImmediate(uint word, ulong address) {
    var link = Bit(word, 31);
    var offset = SignExtend(Field(word, 25, 0), 26) * 4;
    var target = address + (ulong)offset;
    return Make(word, address, link ? A64Mnemonic.Bl : A64Mnemonic.B, true, $"{(link ? "bl" : "b")} #{offset}", [new Label(target)])
      with { Flow = link ? FlowKind.Call : FlowKind.Jump, Target = target };
  }

  private static Decoded CompareAndBranch(uint word, ulong address) {
    var sf = Bit(word, 31);
    var nonzero = Bit(word, 24);
    var offset = SignExtend(Field(word, 23, 5), 19) * 4;
    var target = address + (ulong)offset;
    var rt = Rd(word);
    return Make(word, address, nonzero ? A64Mnemonic.Cbnz : A64Mnemonic.Cbz, sf, $"{(nonzero ? "cbnz" : "cbz")} {Name(rt, sf)}, #{offset}",
      [Reg(rt, sf, RegisterRole.Zero), new Label(target)]) with { Flow = FlowKind.ConditionalJump, Target = target };
  }

  private static Decoded TestAndBranch(uint word, ulong address) {
    var wide = Bit(word, 31);
    var nonzero = Bit(word, 24);
    var bit = (int)((Field(word, 31, 31) << 5) | Field(word, 23, 19));
    var offset = SignExtend(Field(word, 18, 5), 14) * 4;
    var target = address + (ulong)offset;
    var rt = Rd(word);
    return Make(word, address, nonzero ? A64Mnemonic.Tbnz : A64Mnemonic.Tbz, wide, $"{(nonzero ? "tbnz" : "tbz")} {Name(rt, wide)}, #{bit}, #{offset}",
      [Reg(rt, wide, RegisterRole.Zero), new Immediate((ulong)bit), new Label(target)]) with { Flow = FlowKind.ConditionalJump, Target = target };
  }

  private static Decoded ConditionalBranch(uint word, ulong address) {
    // Bits 31:25 are 0101010; o1 (bit 24) and o0 (bit 4) are zero for B.cond. BC.cond (o0 = 1) is FEAT_HBC.
    if (Bit(word, 25) || Bit(word, 24))
      return Decoded.Unallocated;
    if (Bit(word, 4))
      return Decoded.In("system");
    var condition = (int)Field(word, 3, 0);
    var offset = SignExtend(Field(word, 23, 5), 19) * 4;
    var target = address + (ulong)offset;
    return Make(word, address, A64Mnemonic.BCond, true, $"b.{A64Tables.Condition(condition)} #{offset}", [new Label(target)])
      with { Condition = (A64Condition)condition, Flow = FlowKind.ConditionalJump, Target = target };
  }

  private static Decoded ExceptionGeneration(uint word, ulong address) {
    var opc = Field(word, 23, 21);
    var imm16 = Field(word, 20, 5);
    if (Field(word, 4, 2) != 0)
      return Decoded.Unallocated;
    return (opc, Field(word, 1, 0)) switch {
      (0, 1) => Make(word, address, A64Mnemonic.Svc, false, $"svc {A64Tables.ExceptionImmediate(imm16)}", [new Immediate(imm16)]) with { Flow = FlowKind.Trap },
      (1, 0) => Make(word, address, A64Mnemonic.Brk, false, $"brk {A64Tables.ExceptionImmediate(imm16)}", [new Immediate(imm16)]) with { Flow = FlowKind.Trap },
      (0, 2) or (0, 3) or (2, 0) or (3, 0) or (5, 1) or (5, 2) or (5, 3) => Decoded.In("system"), // HVC, SMC, HLT, TCANCEL, DCPS1-3
      _ => Decoded.Unallocated
    };
  }

  // Bits 31:22 = 1101010100: L, op0, op1, CRn, CRm, op2, Rt.
  // The 128-bit MRRS, MSRR and SYSP (bits 23:22 = 01) name an even register pair; only SYSP may name none (Rt = 31).
  private static Decoded PairMove(uint word) {
    var rt = Rd(word);
    var sysp = !Bit(word, 21) && Field(word, 20, 19) == 0b01;
    return Field(word, 23, 22) != 0b01 || rt % 2 == 0 || rt == 31 && sysp ? Decoded.In("system") : Decoded.Unallocated;
  }

  private static Decoded SystemInstruction(uint word, ulong address) {
    var rt = Rd(word);
    var hint = Field(word, 21, 12) == 0b0000110010 && rt == 31;
    if (hint) {
      var number = (int)Field(word, 11, 5);
      return Make(word, address, A64Mnemonic.Hint, false, A64Tables.Hint(number), [new Immediate((ulong)number)]);
    }

    // MRS/MSR (register) of NZCV: op0 = 11, op1 = 011, CRn = 0100, CRm = 0010, op2 = 000.
    if (Field(word, 20, 5) == 0b11_011_0100_0010_000) {
      var read = Bit(word, 21);
      return read
        ? Make(word, address, A64Mnemonic.Mrs, true, $"mrs {Name(rt, true)}, NZCV", [Reg(rt, true, RegisterRole.Zero)])
        : Make(word, address, A64Mnemonic.Msr, true, $"msr NZCV, {Name(rt, true)}", [Reg(rt, true, RegisterRole.Zero)]);
    }

    return Decoded.In("system");
  }

  // Bits 31:25 = 1101011: opc, op2, op3, Rn, op4.
  private static Decoded BranchRegister(uint word, ulong address) {
    var opc = Field(word, 24, 21);
    if (Field(word, 20, 16) != 0b11111 || Field(word, 15, 10) != 0 || Field(word, 4, 0) != 0 || opc > 2)
      return Decoded.In("system"); // ERET, DRPS, the authenticated branches, or not allocated
    var rn = Rn(word);
    var register = Reg(rn, true, RegisterRole.Zero);
    return opc switch {
      0 => Make(word, address, A64Mnemonic.Br, true, $"br {Name(rn, true)}", [register]) with { Flow = rn == 30 ? FlowKind.Return : FlowKind.IndirectJump },
      1 => Make(word, address, A64Mnemonic.Blr, true, $"blr {Name(rn, true)}", [register]) with { Flow = FlowKind.IndirectCall },
      _ => Make(word, address, A64Mnemonic.Ret, true, rn == 30 ? "ret" : $"ret {Name(rn, true)}", [register]) with { Flow = FlowKind.Return }
    };
  }

}
