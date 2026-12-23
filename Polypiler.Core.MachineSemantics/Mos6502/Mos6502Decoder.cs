using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// Decodes NMOS 6502 machine code (#1018) with the matrix of <see cref="OpcodeTable"/>. Decoding is a pure
/// function of the bytes and the address: a documented opcode with all its operand bytes is an instruction; an
/// undocumented one is <c>PLY3410</c>, missing operand bytes <c>PLY3411</c>, an address without a byte
/// <c>PLY3412</c>. Addresses wrap modulo 65536 as the CPU's do.
/// </summary>
public sealed class Mos6502Decoder : IDisassembler {

  /// <summary>The one decoding mode, the NMOS instruction set.</summary>
  public const string Nmos = "nmos";

  /// <inheritdoc/>
  public string Isa => "mos6502";

  /// <summary>
  /// Decodes the instruction at an address for the port: <see cref="DisassembledInstruction.Payload"/> is the
  /// <see cref="Mos6502Instruction"/>, <see cref="DisassembledInstruction.Text"/> its mnemonic and operand.
  /// </summary>
  /// <param name="source">The bytes.</param>
  /// <param name="address">The address, 0 to 0xFFFF.</param>
  /// <param name="mode">The decoding mode, <see cref="Nmos"/>; another is <c>PLY3400</c>.</param>
  /// <param name="sink">Receives the diagnostic when there is no instruction; an address beyond 0xFFFF is <c>PLY3412</c>.</param>
  /// <returns>The instruction, or <see langword="null"/> after a diagnostic.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public DisassembledInstruction? Disassemble(IMachineCodeSource source, ulong address, string mode, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(mode);
    ArgumentNullException.ThrowIfNull(sink);
    if (mode != Nmos) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.InvalidProfile, null, this.Isa, $"decoding mode '{mode}' is not supported; the decoder knows '{Nmos}'"));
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
      { Mode: AddressingMode.Relative } => (FlowKind.ConditionalJump, Target(instruction.BranchTarget!.Value), true),
      { Mnemonic: Mnemonic.JSR } => (FlowKind.Call, Target(instruction.Operand), true),
      { Mnemonic: Mnemonic.RTS or Mnemonic.RTI } => (FlowKind.Return, _none, false),
      { Mnemonic: Mnemonic.BRK } => (FlowKind.Trap, _none, false),
      _ => (FlowKind.Sequential, _none, true)
    };
    return new(instruction.Address, instruction.Length, flow, targets, returns, DisassemblyFormatter.Operation(instruction), instruction);
  }

  private static readonly ImmutableArray<ulong> _none = [];

  private static ImmutableArray<ulong> Target(ushort address) => [address];

  /// <summary>Decodes the instruction at an address.</summary>
  /// <param name="source">The bytes.</param>
  /// <param name="address">The address of the opcode byte.</param>
  /// <param name="sink">Receives <c>PLY3410</c>, <c>PLY3411</c> or <c>PLY3412</c>.</param>
  /// <returns>The instruction, or <see langword="null"/> after a diagnostic.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public Mos6502Instruction? Decode(IMachineCodeSource source, ushort address, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    if (source.ByteAt(address) is not { } opcode) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.NoByte, null, address));
      return null;
    }

    if (OpcodeTable.Lookup(opcode) is not { } info) {
      sink.Report(Diagnostic.Create(Mos6502Diagnostics.UndocumentedOpcode, null, address, opcode));
      return null;
    }

    var operand = 0;
    for (var index = 1; index < info.Length; ++index) {
      if (source.ByteAt(unchecked((ushort)(address + index))) is not { } value) {
        sink.Report(Diagnostic.Create(Mos6502Diagnostics.TruncatedInstruction, null, address, info.Mnemonic, info.Length - 1, index - 1));
        return null;
      }

      operand |= value << (8 * (index - 1));
    }

    ushort? target = info.Mode == AddressingMode.Relative ? unchecked((ushort)(address + 2 + (sbyte)operand)) : null;
    return new(address, opcode, info.Mnemonic, info.Mode, (ushort)operand, info.Length, target);
  }

  /// <summary>
  /// Decodes the instructions one after another from <paramref name="start"/> while they begin at or before
  /// <paramref name="endInclusive"/>; it stops after a diagnostic, and at the end of the address space.
  /// </summary>
  /// <param name="source">The bytes.</param>
  /// <param name="start">The address of the first instruction.</param>
  /// <param name="endInclusive">The last address an instruction may begin at; before <paramref name="start"/> the list is empty.</param>
  /// <param name="sink">Receives the diagnostic that ends the sweep.</param>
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
