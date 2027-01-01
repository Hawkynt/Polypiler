using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

public sealed partial class ArmDecoder {

  // The data-processing opcodes of bits 24:21 (Arm ARM A5.2.1–A5.2.3).
  private static readonly ArmMnemonic[] _dataProcessing = [
    ArmMnemonic.And, ArmMnemonic.Eor, ArmMnemonic.Sub, ArmMnemonic.Rsb, ArmMnemonic.Add, ArmMnemonic.Adc, ArmMnemonic.Sbc, ArmMnemonic.Rsc,
    ArmMnemonic.Tst, ArmMnemonic.Teq, ArmMnemonic.Cmp, ArmMnemonic.Cmn, ArmMnemonic.Orr, ArmMnemonic.Mov, ArmMnemonic.Bic, ArmMnemonic.Mvn];

  // Arm ARM A5.2: op = bit 25, op1 = bits 24:20, op2 = bits 7:4.
  private static Decoded DataProcessingAndMiscellaneous(uint word, ulong address) {
    var op1 = Field(word, 24, 20);
    var op2 = Field(word, 7, 4);
    var compareSpace = (op1 & 0b11001) == 0b10000; // 10xx0: the compare opcodes without S
    if (Bit(word, 25)) {
      if (!compareSpace)
        return DataProcessingImmediate(word, address);
      return op1 switch {
        0b10000 => MoveWide(word, address, ArmMnemonic.Movw, "movw"),
        0b10100 => MoveWide(word, address, ArmMnemonic.Movt, "movt"),
        _ => HintsAndMoveToStatus(word, address)
      };
    }
    if (!compareSpace && !Bit(word, 4))
      return DataProcessingRegister(word, address);
    if (!compareSpace && (op2 & 0b1001) == 0b0001)
      return DataProcessingRegisterShifted(word, address);
    if (compareSpace && op2 < 0b1000)
      return Miscellaneous(word, address);
    if (compareSpace && (op2 & 0b1001) == 0b1000)
      return Decoded.In("dsp"); // SMLA<x><y>, SMLAW, SMULW, SMLAL<x><y>, SMUL<x><y> (A5.2.7)
    if (op2 == 0b1001)
      return op1 < 0b10000 ? Multiply(word, address) : Decoded.In("atomic"); // SWP, LDREX, STREX (A5.2.10)
    // op2 = 1011, 1101 or 1111: the extra loads and stores; P = 0 with W = 1 are the unprivileged ones (A5.2.9).
    return (op1 & 0b10010) == 0b00010 ? Decoded.In("system") : ExtraLoadStore(word, address);
  }

  private static Decoded DataProcessingRegister(uint word, ulong address) {
    var (rd, rn, rm) = (Field(word, 15, 12), Field(word, 19, 16), Field(word, 3, 0));
    var shift = ImmediateShift(R(rm), Field(word, 6, 5), Field(word, 11, 7));
    // The manual deprecates SP and PC as a shifted Rm (A5.1.3); llvm-mc refuses them as UNPREDICTABLE, and so does the decoder.
    if (rm is 13 or 15 && shift is ShiftedRegister)
      return Decoded.Unpredictable("the SP or the PC as a shifted register");
    return DataProcessing(word, address, rd, rn, shift, false);
  }

  private static Decoded DataProcessingRegisterShifted(uint word, ulong address) {
    var (rd, rn, rm, rs) = (Field(word, 15, 12), Field(word, 19, 16), Field(word, 3, 0), Field(word, 11, 8));
    var opcode = (int)Field(word, 24, 21);
    if (rd == 15 && opcode is not (>= 8 and <= 11) || rm == 15 || rs == 15 || rn == 15 && opcode is not (13 or 15))
      return Decoded.Unpredictable("the PC in a register-shifted register operand");
    var shift = new ShiftedRegister(R(rm), (ArmShift)Field(word, 6, 5), null, R(rs));
    return DataProcessing(word, address, rd, rn, shift, false);
  }

  private static Decoded DataProcessingImmediate(uint word, ulong address) {
    var imm12 = Field(word, 11, 0);
    var (rd, rn) = (Field(word, 15, 12), Field(word, 19, 16));
    return DataProcessing(word, address, rd, rn, new Immediate(A32Tables.ExpandImmediate(imm12)), true);
  }

  /// <summary>Builds a data-processing instruction from its decoded second operand, with the aliases <c>llvm-mc</c> prints.</summary>
  private static Decoded DataProcessing(uint word, ulong address, uint rd, uint rn, ArmOperand operand2, bool immediate) {
    var opcode = (int)Field(word, 24, 21);
    var mnemonic = _dataProcessing[opcode];
    var setFlags = Bit(word, 20);
    var second = immediate ? A32Tables.ModifiedImmediate(Field(word, 11, 0), mnemonic == ArmMnemonic.Mov && rd == 15) : operand2.Format();
    if (opcode is >= 8 and <= 11) {
      // TST, TEQ, CMP, CMN: S is implied, Rd is (0)(0)(0)(0).
      if (rd != 0)
        return Decoded.Unpredictable("Rd of a compare is not zero");
      return Make(word, address, mnemonic, true, Text(Name(mnemonic.ToString().ToLowerInvariant(), word), R(rn), second), [Reg(rn), operand2]);
    }
    if (rd == 15 && setFlags)
      return Decoded.In("system", FlowKind.Return); // SUBS PC, LR and related: an exception return (B9.3.20)
    var flow = rd == 15 ? WritesPc(word, mnemonic == ArmMnemonic.Mov && operand2 is Register { Name: "lr" }) : FlowKind.Sequential;
    if (mnemonic is ArmMnemonic.Mov or ArmMnemonic.Mvn) {
      if (rn != 0)
        return Decoded.Unpredictable("Rn of a move is not zero");
      // MOV with a shifted register is the shift itself: lsl r0, r1, #2; rrx r0, r1; lsl r0, r1, r2.
      if (mnemonic == ArmMnemonic.Mov && operand2 is ShiftedRegister shifted) {
        var amount = shifted.Kind == ArmShift.Rrx ? null : shifted.Rs ?? A32Tables.Decimal(shifted.Amount!.Value);
        var text = amount is null
          ? Text(Name("rrx", word, setFlags), R(rd), shifted.Rm)
          : Text(Name(A32Tables.Shift(shifted.Kind), word, setFlags), R(rd), shifted.Rm, amount);
        return Make(word, address, mnemonic, setFlags, text, [Reg(rd), operand2], flow);
      }
      return Make(word, address, mnemonic, setFlags, Text(Name(mnemonic.ToString().ToLowerInvariant(), word, setFlags), R(rd), second), [Reg(rd), operand2], flow);
    }
    return Make(word, address, mnemonic, setFlags, Text(Name(mnemonic.ToString().ToLowerInvariant(), word, setFlags), R(rd), R(rn), second),
      [Reg(rd), Reg(rn), operand2], flow);
  }

  /// <summary>
  /// A register shifted by a constant (DecodeImmShift, Arm ARM A8.4.3): <c>LSL #0</c> is the register itself, an
  /// encoded <c>LSR</c>/<c>ASR</c> of 0 is 32, an encoded <c>ROR</c> of 0 is <c>RRX</c>.
  /// </summary>
  private static ArmOperand ImmediateShift(string rm, uint type, uint amount) => (type, amount) switch {
    (0, 0) => new Register(rm),
    (1 or 2, 0) => new ShiftedRegister(rm, (ArmShift)type, 32, null),
    (3, 0) => new ShiftedRegister(rm, ArmShift.Rrx, null, null),
    _ => new ShiftedRegister(rm, (ArmShift)type, (int)amount, null)
  };

  private static Decoded MoveWide(uint word, ulong address, ArmMnemonic mnemonic, string name) {
    var rd = Field(word, 15, 12);
    var value = Field(word, 19, 16) << 12 | Field(word, 11, 0);
    if (rd == 15)
      return Decoded.Unpredictable($"{name} to the PC");
    return Make(word, address, mnemonic, false, Text(Name(name, word), R(rd), A32Tables.Decimal(value)), [Reg(rd), new Immediate(value)]);
  }

  // Arm ARM A5.2.11: MSR (immediate) and the hints; only NOP is lifted.
  private static Decoded HintsAndMoveToStatus(uint word, ulong address) {
    if (Bit(word, 22) || Field(word, 19, 16) != 0)
      return Decoded.In("system"); // MSR (immediate)
    if (Field(word, 15, 8) != 0b11110000)
      return Decoded.Undefined;
    if (Field(word, 7, 0) == 0)
      return Make(word, address, ArmMnemonic.Nop, false, Name("nop", word), []);
    return Decoded.In("system"); // YIELD, WFE, WFI, SEV, DBG and the unallocated hints
  }

  // Arm ARM A5.2.5: op = bits 23:20 (bits 7:4 are 1001).
  private static Decoded Multiply(uint word, ulong address) {
    var (high, low, rm, rn) = (Field(word, 19, 16), Field(word, 15, 12), Field(word, 11, 8), Field(word, 3, 0));
    var setFlags = Bit(word, 20);
    switch (Field(word, 23, 21)) {
      case 0b000:
        if (low != 0)
          return Decoded.Unpredictable("Ra of MUL is not zero");
        if (high == 15 || rn == 15 || rm == 15)
          return Decoded.Unpredictable("the PC as a multiply operand");
        return Make(word, address, ArmMnemonic.Mul, setFlags, Text(Name("mul", word, setFlags), R(high), R(rn), R(rm)), [Reg(high), Reg(rn), Reg(rm)]);
      case 0b001:
      case 0b011 when !setFlags:
        var (mnemonic, name) = Field(word, 22, 21) == 0b01 ? (ArmMnemonic.Mla, "mla") : (ArmMnemonic.Mls, "mls");
        if (high == 15 || rn == 15 || rm == 15 || low == 15)
          return Decoded.Unpredictable("the PC as a multiply operand");
        return Make(word, address, mnemonic, setFlags, Text(Name(name, word, setFlags), R(high), R(rn), R(rm), R(low)), [Reg(high), Reg(rn), Reg(rm), Reg(low)]);
      case 0b010 when !setFlags:
        return Decoded.In("dsp"); // UMAAL
      case 0b100 or 0b101 or 0b110 or 0b111:
        var (longMnemonic, longName) = Field(word, 22, 21) switch {
          0b00 => (ArmMnemonic.Umull, "umull"),
          0b01 => (ArmMnemonic.Umlal, "umlal"),
          0b10 => (ArmMnemonic.Smull, "smull"),
          _ => (ArmMnemonic.Smlal, "smlal")
        };
        if (high == 15 || low == 15 || rn == 15 || rm == 15)
          return Decoded.Unpredictable("the PC as a multiply operand");
        if (high == low)
          return Decoded.Unpredictable("RdHi and RdLo are the same register");
        return Make(word, address, longMnemonic, setFlags, Text(Name(longName, word, setFlags), R(low), R(high), R(rn), R(rm)),
          [Reg(low), Reg(high), Reg(rn), Reg(rm)]);
      default:
        return Decoded.Undefined;
    }
  }

}
