using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>
/// Decodes Z80 machine code (#1052) with the table of <see cref="Z80OpcodeTable"/>. Decoding is a pure function of the
/// bytes and the address: a documented encoding with all its bytes is an instruction; an undocumented one is
/// <c>PLY3501</c>, bytes that end inside an instruction <c>PLY3502</c>, a <c>DD</c> or <c>FD</c> prefix without
/// documented effect on the next byte <c>PLY3503</c>, and an address without a byte <c>PLY3412</c>. Addresses wrap
/// modulo 65536 as the CPU's do; the displacement of <c>DD CB d op</c> precedes its last opcode byte.
/// </summary>
public sealed class Z80Decoder : IDisassembler {

  /// <summary>The one decoding mode.</summary>
  public const string Nmos = "nmos";

  /// <inheritdoc/>
  public string Isa => "z80";

  private static readonly ImmutableArray<ulong> _none = [];

  /// <summary>
  /// Decodes the instruction at an address for the port: <see cref="DisassembledInstruction.Payload"/> is the
  /// <see cref="Z80Instruction"/>, <see cref="DisassembledInstruction.Text"/> the text of <see cref="Z80Formatter"/>.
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

    var (flow, targets, returns) = Flow(instruction);
    return new(instruction.Address, instruction.Length, flow, targets, returns, Z80Formatter.Format(instruction), instruction);
  }

  /// <summary>How control leaves an instruction, its known targets, and whether it may come back to the next one.</summary>
  private static (FlowKind, ImmutableArray<ulong>, bool) Flow(Z80Instruction instruction) => instruction switch {
    { Mnemonic: Z80Mnemonic.JP, Op1: Z80Operand.MemReg16 } => (FlowKind.IndirectJump, _none, false),
    { Mnemonic: Z80Mnemonic.JP, Op1: Z80Operand.Condition, Op2: Z80Operand.Imm16 target } => (FlowKind.ConditionalJump, [target.Value], true),
    { Mnemonic: Z80Mnemonic.JP, Op1: Z80Operand.Imm16 target } => (FlowKind.Jump, [target.Value], false),
    { Mnemonic: Z80Mnemonic.JR, Op1: Z80Operand.Condition } => (FlowKind.ConditionalJump, [instruction.BranchTarget!.Value], true),
    { Mnemonic: Z80Mnemonic.DJNZ } => (FlowKind.ConditionalJump, [instruction.BranchTarget!.Value], true),
    { Mnemonic: Z80Mnemonic.JR } => (FlowKind.Jump, [instruction.BranchTarget!.Value], false),
    { Mnemonic: Z80Mnemonic.CALL, Op2: Z80Operand.Imm16 target } => (FlowKind.Call, [target.Value], true),
    { Mnemonic: Z80Mnemonic.CALL, Op1: Z80Operand.Imm16 target } => (FlowKind.Call, [target.Value], true),
    { Mnemonic: Z80Mnemonic.RST, Op1: Z80Operand.RstVector vector } => (FlowKind.Call, [vector.Address], true),
    { Mnemonic: Z80Mnemonic.RET, Op1: Z80Operand.Condition } => (FlowKind.Return, _none, true),
    { Mnemonic: Z80Mnemonic.RET or Z80Mnemonic.RETI or Z80Mnemonic.RETN } => (FlowKind.Return, _none, false),
    // HALT waits for an interrupt, whose handler returns to the next instruction.
    { Mnemonic: Z80Mnemonic.HALT } => (FlowKind.Trap, _none, true),
    _ => (FlowKind.Sequential, _none, true)
  };

  /// <summary>Decodes the instruction at an address.</summary>
  /// <param name="source">The bytes.</param>
  /// <param name="address">The address of its first byte.</param>
  /// <param name="sink">Receives <c>PLY3501</c>, <c>PLY3502</c>, <c>PLY3503</c> or <c>PLY3412</c>.</param>
  /// <returns>The instruction, or <see langword="null"/> after a diagnostic.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public Z80Instruction? Decode(IMachineCodeSource source, ushort address, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    var bytes = new List<byte>(4);
    bool Next() {
      if (source.ByteAt(unchecked((ushort)(address + bytes.Count))) is not { } value)
        return false;
      bytes.Add(value);
      return true;
    }

    Z80Instruction? Report(DiagnosticDescriptor descriptor, params object[] arguments) {
      sink.Report(Diagnostic.Create(descriptor, null, [address, .. arguments]));
      return null;
    }

    Z80Instruction? Truncated() => Report(Z80Diagnostics.Truncated, bytes.Count);
    Z80Instruction? Undocumented() => Report(Z80Diagnostics.Undocumented, string.Join(' ', bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture))));

    if (!Next())
      return Report(Mos6502Diagnostics.NoByte);

    var first = bytes[0];
    if (first is 0xCB or 0xED or 0xDD or 0xFD && !Next())
      return Truncated();

    Z80OpcodeInfo? info;
    if (first is 0xDD or 0xFD) {
      var second = bytes[1];
      if (second is 0xDD or 0xFD or 0xED)
        return Report(Z80Diagnostics.IneffectivePrefix, first, second);
      if (second == 0xCB) {
        if (!Next() || !Next())
          return Truncated();
        info = Z80OpcodeTable.Lookup(first, 0xCB, bytes[3]);
        return info is { Documented: true } ? Build(address, info, bytes, (sbyte)bytes[2], []) : Undocumented();
      }

      info = Z80OpcodeTable.Lookup(first, second);
      if (info is null)
        return Report(Z80Diagnostics.IneffectivePrefix, first, second);
    } else {
      info = Z80OpcodeTable.Lookup([.. bytes]);
    }

    // Every unprefixed byte has a row; a CB or ED byte without one is undocumented.
    if (info is not { Documented: true })
      return Undocumented();

    while (bytes.Count < info.Length)
      if (!Next())
        return Truncated();

    var data = bytes.Skip(info.Opcode.Length).ToArray();
    var indexed = info.Mode is "indexed" or "indexedImmediate";
    return Build(address, info, bytes, indexed ? (sbyte)data[0] : (sbyte)0, indexed ? data[1..] : data);
  }

  /// <summary>The instruction of a documented row from its bytes, its displacement and the bytes after the displacement.</summary>
  private static Z80Instruction Build(ushort address, Z80OpcodeInfo info, List<byte> bytes, sbyte displacement, byte[] data) {
    ushort? target = info.Mode == "relative" ? unchecked((ushort)(address + info.Length + (sbyte)data[0])) : null;
    var operands = info.Slots.Select(slot => slot.Kind switch {
      Z80SlotKind.Fixed => slot.Fixed!,
      Z80SlotKind.Immediate8 => new Z80Operand.Imm8(data[0]),
      Z80SlotKind.Immediate16 => new Z80Operand.Imm16((ushort)(data[0] | data[1] << 8)),
      Z80SlotKind.Absolute => new Z80Operand.MemAbs((ushort)(data[0] | data[1] << 8)),
      Z80SlotKind.Port => new Z80Operand.Port8(data[0]),
      Z80SlotKind.Relative => new Z80Operand.Imm16(target!.Value),
      _ => (Z80Operand)new Z80Operand.MemIndexed(slot.Index, displacement)
    }).ToList();
    return new(address, bytes.ToArray(), info.Decoded, operands.ElementAtOrDefault(0), operands.ElementAtOrDefault(1), target);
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
  public IReadOnlyList<Z80Instruction> Sweep(IMachineCodeSource source, ushort start, ushort endInclusive, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    var instructions = new List<Z80Instruction>();
    for (var address = (int)start; address <= endInclusive;) {
      if (this.Decode(source, (ushort)address, sink) is not { } instruction)
        break;
      instructions.Add(instruction);
      address += instruction.Length;
    }

    return instructions;
  }

}
