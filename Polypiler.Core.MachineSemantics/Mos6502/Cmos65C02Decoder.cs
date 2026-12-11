using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// Decodes 65C02 machine code (#1029) with the opcode table of one variant, <see cref="OpcodeTable.For"/> of
/// <c>synertek65c02</c>, <c>rockwell65c02</c> or <c>wdc65c02</c>. Every byte value is an instruction: a reserved
/// one decodes as a <c>NOP</c> of the length its data sheet defines, marked <see cref="Mos6502Instruction.Reserved"/>,
/// after the warning <c>PLY3460</c>. Missing operand bytes are <c>PLY3411</c>, an address without a byte
/// <c>PLY3412</c>. Decoding is a pure function of the bytes, the address and the variant; addresses wrap modulo 65536.
/// </summary>
public sealed class Cmos65C02Decoder : IDisassembler {

  private readonly ImmutableArray<OpcodeInfo?> _table;

  /// <summary>Creates the decoder of a variant.</summary>
  /// <param name="variant">The variant.</param>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="variant"/> is no member of the enumeration.</exception>
  public Cmos65C02Decoder(Cpu65C02Variant variant) {
    this.Mode = variant switch {
      Cpu65C02Variant.Synertek => Synertek,
      Cpu65C02Variant.Rockwell => Rockwell,
      Cpu65C02Variant.Wdc => Wdc,
      _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "no 65C02 variant")
    };
    this.Variant = variant;
    this._table = OpcodeTable.For(this.Mode);
  }

  /// <summary>The decoding mode and CPU name of the Synertek set.</summary>
  public const string Synertek = "synertek65c02";

  /// <summary>The decoding mode and CPU name of the Rockwell set.</summary>
  public const string Rockwell = "rockwell65c02";

  /// <summary>The decoding mode and CPU name of the WDC set.</summary>
  public const string Wdc = "wdc65c02";

  /// <summary>The variant the decoder reads.</summary>
  public Cpu65C02Variant Variant { get; }

  /// <summary>The decoding mode and CPU name of <see cref="Variant"/>: <c>wdc65c02</c>, <c>rockwell65c02</c> or <c>synertek65c02</c>.</summary>
  public string Mode { get; }

  /// <inheritdoc/>
  public string Isa => "mos6502";

  /// <summary>
  /// Decodes the instruction at an address for the port: <see cref="DisassembledInstruction.Payload"/> is the
  /// <see cref="Mos6502Instruction"/>, <see cref="DisassembledInstruction.Text"/> its mnemonic and operand.
  /// </summary>
  /// <param name="source">The bytes.</param>
  /// <param name="address">The address, 0 to 0xFFFF.</param>
  /// <param name="mode">The decoding mode, <see cref="Mode"/>; another is <c>PLY3400</c>.</param>
  /// <param name="sink">Receives the diagnostics; an address beyond 0xFFFF is <c>PLY3412</c>.</param>
  /// <returns>The instruction, or <see langword="null"/> after an error.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public DisassembledInstruction? Disassemble(IMachineCodeSource source, ulong address, string mode, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(mode);
    ArgumentNullException.ThrowIfNull(sink);
    if (mode != this.Mode) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, this.Mode, $"decoding mode '{mode}' is not supported; the decoder knows '{this.Mode}'"));
      return null;
    }

    if (address > ushort.MaxValue) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.NoByte, null, address));
      return null;
    }

    if (this.Decode(source, (ushort)address, sink) is not { } instruction)
      return null;

    var (flow, targets, returns) = instruction switch {
      { Mnemonic: Mnemonic.JMP, Mode: AddressingMode.Absolute } => (FlowKind.Jump, Target(instruction.Operand), false),
      { Mnemonic: Mnemonic.JMP } => (FlowKind.IndirectJump, _none, false),
      { Mnemonic: Mnemonic.BRA } => (FlowKind.Jump, Target(instruction.BranchTarget!.Value), false),
      { Mode: AddressingMode.Relative or AddressingMode.ZeroPageRelative } => (FlowKind.ConditionalJump, Target(instruction.BranchTarget!.Value), true),
      { Mnemonic: Mnemonic.JSR } => (FlowKind.Call, Target(instruction.Operand), true),
      { Mnemonic: Mnemonic.RTS or Mnemonic.RTI } => (FlowKind.Return, _none, false),
      { Mnemonic: Mnemonic.BRK or Mnemonic.STP } => (FlowKind.Trap, _none, false),
      _ => (FlowKind.Sequential, _none, true)
    };
    return new(instruction.Address, instruction.Length, flow, targets, returns, DisassemblyFormatter.Operation(instruction), instruction);
  }

  private static readonly ImmutableArray<ulong> _none = [];

  private static ImmutableArray<ulong> Target(ushort address) => [address];

  /// <summary>Decodes the instruction at an address.</summary>
  /// <param name="source">The bytes.</param>
  /// <param name="address">The address of the opcode byte.</param>
  /// <param name="sink">Receives the warning <c>PLY3460</c> with a reserved opcode, or the error <c>PLY3411</c> or <c>PLY3412</c>.</param>
  /// <returns>The instruction, or <see langword="null"/> after an error.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public Mos6502Instruction? Decode(IMachineCodeSource source, ushort address, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    if (source.ByteAt(address) is not { } opcode) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.NoByte, null, address));
      return null;
    }

    var info = this._table[opcode]!;
    var operand = 0;
    for (var index = 1; index < info.Length; ++index) {
      if (source.ByteAt(unchecked((ushort)(address + index))) is not { } value) {
        sink.Report(Diagnostic.Create(Mos6502Diagnostics.TruncatedInstruction, null, address, info.Name, info.Length - 1, index - 1));
        return null;
      }

      operand |= value << (8 * (index - 1));
    }

    if (info.Reserved)
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.ReservedOpcode, null, address, opcode, info.Length, this.Mode));

    var (value16, target) = info.Mode switch {
      AddressingMode.Relative => ((ushort)operand, (ushort?)unchecked((ushort)(address + 2 + (sbyte)operand))),
      AddressingMode.ZeroPageRelative => ((ushort)(operand & 0xFF), unchecked((ushort)(address + 3 + (sbyte)(operand >> 8)))),
      _ => ((ushort)operand, null)
    };
    return new(address, opcode, info.Mnemonic, info.Mode, value16, info.Length, target) { BitIndex = info.BitIndex, Reserved = info.Reserved };
  }

  /// <summary>
  /// Decodes the instructions one after another from <paramref name="start"/> while they begin at or before
  /// <paramref name="endInclusive"/>; it stops after an error, and at the end of the address space. Reserved
  /// opcodes are decoded, each after its warning.
  /// </summary>
  /// <param name="source">The bytes.</param>
  /// <param name="start">The address of the first instruction.</param>
  /// <param name="endInclusive">The last address an instruction may begin at; before <paramref name="start"/> the list is empty.</param>
  /// <param name="sink">Receives the warnings and the error that ends the sweep.</param>
  /// <returns>The instructions in address order.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public IReadOnlyList<Mos6502Instruction> Sweep(IMachineCodeSource source, ushort start, ushort endInclusive, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    var instructions = new List<Mos6502Instruction>();
    for (var address = (int)start; address <= endInclusive;) {
      if (this.Decode(source, (ushort)address, sink) is not { } instruction)
        break;
      instructions.Add(instruction);
      address += instruction.Length;
    }

    return instructions;
  }

}
