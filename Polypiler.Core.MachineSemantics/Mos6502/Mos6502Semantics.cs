using System;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Traps;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// The meaning of the documented NMOS 6502 instructions in MachineIR (#1027), except <c>ADC</c> and
/// <c>SBC</c> (#1026, <c>PLY3415</c> here): registers and flags of the profile <c>spec/machine/mos6502.yaml</c>
/// read and written one by one, memory as byte loads and stores at computed <c>u16</c> addresses, the stack
/// as stores and loads at <c>0x0100 + SP</c>. Each flag is written on its own, and only the flags the
/// instruction defines. A fragment ends without a terminator; how control leaves is
/// <see cref="MachineFragment.Flow"/>, and where a successor is computed the fragment's last value names
/// it: the condition of a branch (taken when true), the address of <c>JMP (p)</c>, the return address of
/// <c>RTS</c> and <c>RTI</c>, the handler of <c>BRK</c>, which is followed by its trap.
/// </summary>
public sealed class Mos6502Semantics : IInstructionSemantics {

  /// <summary>The accumulator.</summary>
  public const string A = "A";

  /// <summary>The index register X.</summary>
  public const string X = "X";

  /// <summary>The index register Y.</summary>
  public const string Y = "Y";

  /// <summary>The stack pointer.</summary>
  public const string SP = "SP";

  /// <summary>The negative flag.</summary>
  public const string N = "N";

  /// <summary>The overflow flag.</summary>
  public const string V = "V";

  /// <summary>The decimal-mode flag.</summary>
  public const string D = "D";

  /// <summary>The interrupt-disable flag.</summary>
  public const string I = "I";

  /// <summary>The zero flag.</summary>
  public const string Z = "Z";

  /// <summary>The carry flag.</summary>
  public const string C = "C";

  /// <summary>The address of the vector <c>BRK</c> jumps through.</summary>
  public const ushort BreakVector = 0xFFFE;

  /// <inheritdoc/>
  public string Isa => MachineProfiles.Mos6502;

  /// <summary>
  /// Expands an instruction of <see cref="Mos6502Decoder.Disassemble"/>. An instruction without semantics
  /// here gives <c>PLY3415</c> and an empty fragment of <see cref="FlowKind.Invalid"/>.
  /// </summary>
  /// <param name="instruction">The decoded instruction; its payload is a <see cref="Mos6502Instruction"/>.</param>
  /// <param name="state">The profile <c>mos6502</c>.</param>
  /// <param name="sink">Receives <c>PLY3415</c>.</param>
  /// <returns>The fragment.</returns>
  /// <exception cref="ArgumentException">The payload is no 6502 instruction, the profile is not <c>mos6502</c>, or the mode does not fit the mnemonic.</exception>
  public MachineFragment Expand(DisassembledInstruction instruction, IMachineStateModel state, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(instruction);
    ArgumentNullException.ThrowIfNull(state);
    ArgumentNullException.ThrowIfNull(sink);
    if (instruction.Payload is not Mos6502Instruction decoded)
      throw new ArgumentException("the payload is no 6502 instruction", nameof(instruction));
    if (state.Isa != this.Isa)
      throw new ArgumentException($"the state model is for '{state.Isa}', not '{this.Isa}'", nameof(state));

    if (decoded.Mnemonic is Mnemonic.ADC or Mnemonic.SBC) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.NoSemantics, null, decoded.Address, decoded.Mnemonic));
      return new([], FlowKind.Invalid, []);
    }

    byte[] bytes = [decoded.Opcode, (byte)decoded.Operand, (byte)(decoded.Operand >> 8)];
    var code = new FragmentBuilder(new(this.Isa, Mos6502Decoder.Nmos, decoded.Address, [.. bytes.AsSpan(0, decoded.Length)], instruction.Text));
    Emit(code, decoded);
    return new(code.Instructions, instruction.Flow, instruction.Targets);
  }

  private static MachineOperand Operand(FragmentBuilder code, Mos6502Instruction instruction) => instruction.Mode switch {
    AddressingMode.Immediate => FragmentBuilder.Constant(instruction.Operand),
    _ => code.Load(EffectiveAddress.Of(code, instruction), MachineType.U8)
  };

  private static void Emit(FragmentBuilder code, Mos6502Instruction instruction) {
    switch (instruction.Mnemonic) {
      case Mnemonic.LDA or Mnemonic.LDX or Mnemonic.LDY:
        var loaded = Operand(code, instruction);
        code.Write(Target(instruction.Mnemonic), loaded);
        code.NegativeZero(loaded);
        break;
      case Mnemonic.STA or Mnemonic.STX or Mnemonic.STY:
        var stored = code.Read(Target(instruction.Mnemonic));
        code.Store(EffectiveAddress.Of(code, instruction), stored);
        break;
      case Mnemonic.TAX or Mnemonic.TAY or Mnemonic.TXA or Mnemonic.TYA or Mnemonic.TSX or Mnemonic.TXS:
        Transfer(code, instruction.Mnemonic);
        break;
      case Mnemonic.AND or Mnemonic.ORA or Mnemonic.EOR:
        Logic(code, instruction);
        break;
      case Mnemonic.BIT:
        var tested = Operand(code, instruction);
        var masked = code.Op(MachineOpcode.And, MachineType.U8, code.Read(A), tested);
        code.SetFlag(Z, code.Op(MachineOpcode.Eq, MachineType.U8, masked, FragmentBuilder.Constant(0)));
        code.SetFlag(N, code.Bit(tested, 7));
        code.SetFlag(V, code.Bit(tested, 6));
        break;
      case Mnemonic.ASL or Mnemonic.LSR or Mnemonic.ROL or Mnemonic.ROR:
        Shift(code, instruction);
        break;
      case Mnemonic.INC or Mnemonic.DEC:
        var address = EffectiveAddress.Of(code, instruction);
        var counted = code.Op(instruction.Mnemonic == Mnemonic.INC ? MachineOpcode.Add : MachineOpcode.Sub, MachineType.U8, code.Load(address, MachineType.U8), FragmentBuilder.Constant(1));
        code.Store(address, counted);
        code.NegativeZero(counted);
        break;
      case Mnemonic.INX or Mnemonic.INY or Mnemonic.DEX or Mnemonic.DEY:
        var register = instruction.Mnemonic is Mnemonic.INX or Mnemonic.DEX ? X : Y;
        var step = code.Op(instruction.Mnemonic is Mnemonic.INX or Mnemonic.INY ? MachineOpcode.Add : MachineOpcode.Sub, MachineType.U8, code.Read(register), FragmentBuilder.Constant(1));
        code.Write(register, step);
        code.NegativeZero(step);
        break;
      case Mnemonic.CMP or Mnemonic.CPX or Mnemonic.CPY:
        var left = code.Read(instruction.Mnemonic switch { Mnemonic.CMP => A, Mnemonic.CPX => X, _ => Y });
        var right = Operand(code, instruction);
        code.SetFlag(C, code.Op(MachineOpcode.ULe, MachineType.U8, right, left));
        code.SetFlag(Z, code.Op(MachineOpcode.Eq, MachineType.U8, left, right));
        code.SetFlag(N, code.Op(MachineOpcode.ULe, MachineType.U8, FragmentBuilder.Constant(0x80), code.Op(MachineOpcode.Sub, MachineType.U8, left, right)));
        break;
      case Mnemonic.CLC or Mnemonic.SEC or Mnemonic.CLI or Mnemonic.SEI or Mnemonic.CLV or Mnemonic.CLD or Mnemonic.SED:
        var (flag, value) = instruction.Mnemonic switch {
          Mnemonic.CLC => (C, 0UL),
          Mnemonic.SEC => (C, 1UL),
          Mnemonic.CLI => (I, 0UL),
          Mnemonic.SEI => (I, 1UL),
          Mnemonic.CLV => (V, 0UL),
          Mnemonic.CLD => (D, 0UL),
          _ => (D, 1UL)
        };
        code.SetFlag(flag, FragmentBuilder.Constant(value));
        break;
      case Mnemonic.PHA:
        code.Push(code.Read(A));
        break;
      case Mnemonic.PHP:
        code.Push(code.PackStatus());
        break;
      case Mnemonic.PLA:
        var pulled = code.Pull();
        code.Write(A, pulled);
        code.NegativeZero(pulled);
        break;
      case Mnemonic.PLP:
        code.UnpackStatus(code.Pull());
        break;
      case Mnemonic.BPL or Mnemonic.BMI or Mnemonic.BVC or Mnemonic.BVS or Mnemonic.BCC or Mnemonic.BCS or Mnemonic.BNE or Mnemonic.BEQ:
        Branch(code, instruction.Mnemonic);
        break;
      case Mnemonic.JMP when instruction.Mode == AddressingMode.Indirect:
        EffectiveAddress.Of(code, instruction);
        break;
      case Mnemonic.JSR:
        var returnAddress = (ushort)(instruction.Address + 2);
        code.Push(FragmentBuilder.Constant((ulong)(returnAddress >> 8)));
        code.Push(FragmentBuilder.Constant(returnAddress & 0xFFUL));
        break;
      case Mnemonic.RTS:
        var returnLow = code.Pull();
        code.Op(MachineOpcode.Add, MachineType.U16, code.Word(returnLow, code.Pull()), FragmentBuilder.Constant(1));
        break;
      case Mnemonic.RTI:
        code.UnpackStatus(code.Pull());
        var resumeLow = code.Pull();
        code.Word(resumeLow, code.Pull());
        break;
      case Mnemonic.BRK:
        var pushed = (ushort)(instruction.Address + 2);
        code.Push(FragmentBuilder.Constant((ulong)(pushed >> 8)));
        code.Push(FragmentBuilder.Constant(pushed & 0xFFUL));
        code.Push(code.PackStatus());
        code.SetFlag(I, FragmentBuilder.Constant(1));
        code.Load(FragmentBuilder.Constant(BreakVector), MachineType.U16);
        code.Trap(new(MachineTrapKind.Breakpoint, null, false, null));
        break;
      default: // JMP abs and NOP change nothing but the program counter.
        break;
    }
  }

  private static string Target(Mnemonic mnemonic) => mnemonic switch {
    Mnemonic.LDA or Mnemonic.STA => A,
    Mnemonic.LDX or Mnemonic.STX => X,
    _ => Y
  };

  private static void Transfer(FragmentBuilder code, Mnemonic mnemonic) {
    var (from, to) = mnemonic switch {
      Mnemonic.TAX => (A, X),
      Mnemonic.TAY => (A, Y),
      Mnemonic.TXA => (X, A),
      Mnemonic.TYA => (Y, A),
      Mnemonic.TSX => (SP, X),
      _ => (X, SP)
    };
    var value = code.Read(from);
    code.Write(to, value);
    if (mnemonic != Mnemonic.TXS)
      code.NegativeZero(value);
  }

  private static void Logic(FragmentBuilder code, Mos6502Instruction instruction) {
    var accumulator = code.Read(A);
    var operand = Operand(code, instruction);
    var opcode = instruction.Mnemonic switch { Mnemonic.AND => MachineOpcode.And, Mnemonic.ORA => MachineOpcode.Or, _ => MachineOpcode.Xor };
    var result = code.Op(opcode, MachineType.U8, accumulator, operand);
    code.Write(A, result);
    code.NegativeZero(result);
  }

  private static void Shift(FragmentBuilder code, Mos6502Instruction instruction) {
    var inMemory = instruction.Mode != AddressingMode.Accumulator;
    var address = inMemory ? EffectiveAddress.Of(code, instruction) : null;
    var value = inMemory ? code.Load(address!, MachineType.U8) : code.Read(A);
    var left = instruction.Mnemonic is Mnemonic.ASL or Mnemonic.ROL;
    var carryOut = left ? code.Op(MachineOpcode.ULe, MachineType.U8, FragmentBuilder.Constant(0x80), value) : code.Bit(value, 0);
    MachineOperand result = code.Op(left ? MachineOpcode.Shl : MachineOpcode.LShr, MachineType.U8, value, FragmentBuilder.Constant(1));
    if (instruction.Mnemonic is Mnemonic.ROL or Mnemonic.ROR) {
      var carryIn = code.Op(MachineOpcode.ZeroExtend, MachineType.U8, code.Flag(C));
      result = code.Op(MachineOpcode.Or, MachineType.U8, result, left ? carryIn : code.Op(MachineOpcode.Shl, MachineType.U8, carryIn, FragmentBuilder.Constant(7)));
    }

    if (inMemory)
      code.Store(address!, result);
    else
      code.Write(A, result);
    code.SetFlag(C, carryOut);
    code.NegativeZero(result);
  }

  private static void Branch(FragmentBuilder code, Mnemonic mnemonic) {
    var (flag, whenSet) = mnemonic switch {
      Mnemonic.BPL => (N, false),
      Mnemonic.BMI => (N, true),
      Mnemonic.BVC => (V, false),
      Mnemonic.BVS => (V, true),
      Mnemonic.BCC => (C, false),
      Mnemonic.BCS => (C, true),
      Mnemonic.BNE => (Z, false),
      _ => (Z, true)
    };
    code.Op(MachineOpcode.Eq, MachineType.Bool, code.Flag(flag), FragmentBuilder.Constant(whenSet ? 1UL : 0));
  }

}
