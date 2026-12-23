using System.Collections.Immutable;
using System.Globalization;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// Collects the MachineIR of one 6502 instruction. Every instruction carries the instruction's origin;
/// every value is named after the instruction's address (<c>%mC000_0</c>, <c>%mC000_1</c>, …), so the
/// fragments of different instructions never define the same name.
/// </summary>
internal sealed class FragmentBuilder(MachineOrigin origin) {

  private readonly ImmutableArray<MachineInstruction>.Builder _instructions = ImmutableArray.CreateBuilder<MachineInstruction>();
  private readonly string _prefix = "m" + origin.Address.ToString("X4", CultureInfo.InvariantCulture) + "_";

  /// <summary>The instructions so far.</summary>
  public ImmutableArray<MachineInstruction> Instructions => this._instructions.ToImmutable();

  /// <summary>An immediate operand.</summary>
  public static MachineImmediate Constant(ulong value) => new(value);

  private void Add(MachineOpcode opcode, MachineType type, string? result, params MachineOperand[] operands)
    => this._instructions.Add(MachineInstruction.Create(opcode, type, result, operands) with { Origin = origin });

  private MachineValue Define(MachineOpcode opcode, MachineType type, params MachineOperand[] operands) {
    var value = new MachineValue(this._prefix + this._instructions.Count.ToString(CultureInfo.InvariantCulture));
    this.Add(opcode, type, value.Name, operands);
    return value;
  }

  /// <summary><c>%x = op.T a, b</c> and the other value-defining operations.</summary>
  public MachineValue Op(MachineOpcode opcode, MachineType type, params MachineOperand[] operands) => this.Define(opcode, type, operands);

  /// <summary>Reads an 8-bit register.</summary>
  public MachineValue Read(string register) => this.Define(MachineOpcode.RegRead, MachineType.U8, new MachineStorage(register));

  /// <summary>Writes an 8-bit register.</summary>
  public void Write(string register, MachineOperand value) => this.Add(MachineOpcode.RegWrite, MachineType.U8, null, new MachineStorage(register), value);

  /// <summary>Reads a flag.</summary>
  public MachineValue Flag(string flag) => this.Define(MachineOpcode.FlagRead, MachineType.Bool, new MachineStorage(flag));

  /// <summary>Writes a flag.</summary>
  public void SetFlag(string flag, MachineOperand value) => this.Add(MachineOpcode.FlagWrite, MachineType.Void, null, new MachineStorage(flag), value);

  /// <summary>Loads a byte, or a little-endian word with <paramref name="type"/> <c>u16</c>.</summary>
  public MachineValue Load(MachineOperand address, MachineType type) => this.Define(MachineOpcode.Load, type, address);

  /// <summary>Stores a byte.</summary>
  public void Store(MachineOperand address, MachineOperand value) => this.Add(MachineOpcode.Store, MachineType.U8, null, address, value);

  /// <summary>Appends a trap.</summary>
  public void Trap(Traps.TrapDescriptor trap) => this._instructions.Add(MachineInstruction.Create(MachineOpcode.MachineTrap, MachineType.Void, null) with { Origin = origin, Trap = trap });

  /// <summary>A byte widened to an address.</summary>
  public MachineValue Widen(MachineOperand value) => this.Op(MachineOpcode.ZeroExtend, MachineType.U16, value);

  /// <summary>The address <c>hi:lo</c> of two bytes.</summary>
  public MachineValue Word(MachineOperand low, MachineOperand high) {
    var wideLow = this.Widen(low);
    var shifted = this.Op(MachineOpcode.Shl, MachineType.U16, this.Widen(high), Constant(8));
    return this.Op(MachineOpcode.Or, MachineType.U16, shifted, wideLow);
  }

  /// <summary>Sets <c>N</c> from bit 7 and <c>Z</c> from zero of a byte.</summary>
  public void NegativeZero(MachineOperand value) {
    this.SetFlag(Mos6502Semantics.N, this.Op(MachineOpcode.ULe, MachineType.U8, Constant(0x80), value));
    this.SetFlag(Mos6502Semantics.Z, this.Op(MachineOpcode.Eq, MachineType.U8, value, Constant(0)));
  }

  /// <summary>Whether a bit of a byte is set.</summary>
  public MachineValue Bit(MachineOperand value, int bit)
    => this.Op(MachineOpcode.Ne, MachineType.U8, this.Op(MachineOpcode.And, MachineType.U8, value, Constant(1UL << bit)), Constant(0));

  /// <summary>Stores a byte at <c>0x0100 + SP</c>, then decrements <c>SP</c> modulo 256.</summary>
  public void Push(MachineOperand value) {
    var stack = this.Read(Mos6502Semantics.SP);
    this.Store(this.Op(MachineOpcode.Or, MachineType.U16, this.Widen(stack), Constant(0x0100)), value);
    this.Write(Mos6502Semantics.SP, this.Op(MachineOpcode.Sub, MachineType.U8, stack, Constant(1)));
  }

  /// <summary>Increments <c>SP</c> modulo 256, then loads the byte at <c>0x0100 + SP</c>.</summary>
  public MachineValue Pull() {
    var stack = this.Op(MachineOpcode.Add, MachineType.U8, this.Read(Mos6502Semantics.SP), Constant(1));
    this.Write(Mos6502Semantics.SP, stack);
    return this.Load(this.Op(MachineOpcode.Or, MachineType.U16, this.Widen(stack), Constant(0x0100)), MachineType.U8);
  }

  /// <summary>The flags as the status byte <c>N V 1 B D I Z C</c> that PHP and BRK push: bits 5 and 4 (B) set.</summary>
  public MachineValue PackStatus() {
    MachineOperand packed = Constant(0x30);
    foreach (var (flag, bit) in StatusByte.Bits) {
      var shifted = this.Op(MachineOpcode.Shl, MachineType.U8, this.Op(MachineOpcode.ZeroExtend, MachineType.U8, this.Flag(flag)), Constant((ulong)bit));
      packed = this.Op(MachineOpcode.Or, MachineType.U8, packed, shifted);
    }

    return (MachineValue)packed;
  }

  /// <summary>Sets the six flags from a status byte; bits 4 and 5 are ignored.</summary>
  public void UnpackStatus(MachineOperand status) {
    foreach (var (flag, bit) in StatusByte.Bits)
      this.SetFlag(flag, this.Bit(status, bit));
  }

}
