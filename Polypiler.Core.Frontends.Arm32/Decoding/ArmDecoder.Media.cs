using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

public sealed partial class ArmDecoder {

  // Arm ARM A5.4: op1 = bits 24:20, op2 = bits 7:5.
  private static Decoded Media(uint word, ulong address) {
    var op1 = Field(word, 24, 20);
    var op2 = Field(word, 7, 5);
    var (rd, rn) = (Field(word, 15, 12), Field(word, 3, 0));
    if (op1 >> 3 == 0b00)
      return Decoded.In("dsp"); // parallel add and subtract
    if (op1 >> 3 == 0b01)
      return PackingAndReversal(word, address);
    if (op1 >> 3 == 0b10)
      return op2 == 0b000 && op1 is 0b10001 or 0b10011 ? Divide(word, address) : Decoded.In("dsp"); // the signed multiplies
    if (op1 == 0b11000 && op2 == 0b000)
      return Decoded.In("dsp"); // USAD8, USADA8
    if (op1 == 0b11111 && op2 == 0b111)
      return Undefined(word, address);
    var lsb = Field(word, 11, 7);
    var high = Field(word, 20, 16); // widthminus1 or msb
    if (op1 >> 1 is 0b1101 or 0b1111 && (op2 & 0b011) == 0b010) {
      var (mnemonic, name) = op1 >> 1 == 0b1101 ? (ArmMnemonic.Sbfx, "sbfx") : (ArmMnemonic.Ubfx, "ubfx");
      if (rd == 15 || rn == 15)
        return Decoded.Unpredictable("the PC as a bit-field operand");
      if (lsb + high > 31)
        return Decoded.Unpredictable("the field ends above bit 31");
      return Make(word, address, mnemonic, false, Text(Name(name, word), R(rd), R(rn), A32Tables.Decimal(lsb), A32Tables.Decimal(high + 1)),
        [Reg(rd), Reg(rn), new Immediate(lsb), new Immediate(high + 1)]);
    }
    if (op1 >> 1 == 0b1110 && (op2 & 0b011) == 0b000) {
      if (rd == 15)
        return Decoded.Unpredictable("the PC as a bit-field operand");
      if (high < lsb)
        return Decoded.Unpredictable("the msb is below the lsb");
      var width = high - lsb + 1;
      if (rn == 15)
        return Make(word, address, ArmMnemonic.Bfc, false, Text(Name("bfc", word), R(rd), A32Tables.Decimal(lsb), A32Tables.Decimal(width)),
          [Reg(rd), new Immediate(lsb), new Immediate(width)]);
      return Make(word, address, ArmMnemonic.Bfi, false, Text(Name("bfi", word), R(rd), R(rn), A32Tables.Decimal(lsb), A32Tables.Decimal(width)),
        [Reg(rd), Reg(rn), new Immediate(lsb), new Immediate(width)]);
    }
    return Decoded.Undefined;
  }

  // UDF: condition 1110 only, imm12:imm4 (A8.8.247).
  private static Decoded Undefined(uint word, ulong address) {
    if (ConditionOf(word) != ArmCondition.Al)
      return Decoded.Undefined;
    var value = Field(word, 19, 8) << 4 | Field(word, 3, 0);
    return Make(word, address, ArmMnemonic.Udf, false, Text("udf", A32Tables.Decimal(value)), [new Immediate(value)], Polypiler.Core.MachineSemantics.Ports.FlowKind.Trap);
  }

  // SDIV and UDIV (A8.8.165, A8.8.248): bits 15:12 are (1)(1)(1)(1).
  private static Decoded Divide(uint word, ulong address) {
    var (rd, ra, rm, rn) = (Field(word, 19, 16), Field(word, 15, 12), Field(word, 11, 8), Field(word, 3, 0));
    var (mnemonic, name) = Bit(word, 21) ? (ArmMnemonic.Udiv, "udiv") : (ArmMnemonic.Sdiv, "sdiv");
    if (ra != 15)
      return Decoded.Unpredictable("bits 15:12 of a divide are not all ones");
    if (rd == 15 || rn == 15 || rm == 15)
      return Decoded.Unpredictable("the PC as a divide operand");
    return Make(word, address, mnemonic, false, Text(Name(name, word), R(rd), R(rn), R(rm)), [Reg(rd), Reg(rn), Reg(rm)]);
  }

  // Arm ARM A5.4.3: op1 = bits 22:20, op2 = bits 7:5, A = bits 19:16.
  private static Decoded PackingAndReversal(uint word, ulong address) {
    var op1 = Field(word, 22, 20);
    var op2 = Field(word, 7, 5);
    var a = Field(word, 19, 16);
    var (rd, rm) = (Field(word, 15, 12), Field(word, 3, 0));
    switch (op1, op2) {
      case (0b001, 0b001):
      case (0b011, 0b001):
      case (0b011, 0b101):
      case (0b111, 0b001):
      case (0b111, 0b101): {
        var (mnemonic, name) = (op1, op2) switch {
          (0b011, 0b001) => (ArmMnemonic.Rev, "rev"),
          (0b011, 0b101) => (ArmMnemonic.Rev16, "rev16"),
          (0b111, 0b001) => (ArmMnemonic.Rbit, "rbit"),
          (0b111, 0b101) => (ArmMnemonic.Revsh, "revsh"),
          _ => (ArmMnemonic.Opaque, "")
        };
        if (mnemonic == ArmMnemonic.Opaque)
          return Decoded.Undefined;
        if (a != 0xF || Field(word, 11, 8) != 0xF)
          return Decoded.Unpredictable("bits 19:16 and 11:8 of a reversal are not all ones");
        if (rd == 15 || rm == 15)
          return Decoded.Unpredictable("the PC as a reversal operand");
        return Make(word, address, mnemonic, false, Text(Name(name, word), R(rd), R(rm)), [Reg(rd), Reg(rm)]);
      }
      case (0b010 or 0b011 or 0b110 or 0b111, 0b011) when a == 0xF: {
        var (mnemonic, name) = op1 switch {
          0b010 => (ArmMnemonic.Sxtb, "sxtb"),
          0b011 => (ArmMnemonic.Sxth, "sxth"),
          0b110 => (ArmMnemonic.Uxtb, "uxtb"),
          _ => (ArmMnemonic.Uxth, "uxth")
        };
        if (Field(word, 9, 8) != 0)
          return Decoded.Unpredictable("bits 9:8 of an extension are not zero");
        if (rd == 15 || rm == 15)
          return Decoded.Unpredictable("the PC as an extension operand");
        var rotation = (int)Field(word, 11, 10) * 8;
        ArmOperand source = rotation == 0 ? new Register(R(rm)) : new ShiftedRegister(R(rm), ArmShift.Ror, rotation, null);
        return Make(word, address, mnemonic, false, Text(Name(name, word), R(rd), source.Format()), [Reg(rd), source]);
      }
      case (0b000, _) when (op2 & 1) == 0: // PKH
      case (0b010 or 0b011 or 0b110 or 0b111, _) when (op2 & 1) == 0: // SSAT, USAT
      case (0b000 or 0b100 or 0b010 or 0b011 or 0b110 or 0b111, 0b011): // SXTAB16, UXTB16, the extend-and-add forms
      case (0b000, 0b101): // SEL
      case (0b010 or 0b110, 0b001): // SSAT16, USAT16
        return Decoded.In("dsp");
      default:
        return Decoded.Undefined;
    }
  }

}
