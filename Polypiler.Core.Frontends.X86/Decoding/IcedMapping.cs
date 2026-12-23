using System;
using System.Collections.Immutable;
using Iced.Intel;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Frontends.X86;

internal static class IcedMapping {

  internal static ImmutableArray<X86Operand> Operands(in Instruction instruction, int addressBits) {
    var operands = ImmutableArray.CreateBuilder<X86Operand>(instruction.OpCount);
    for (var index = 0; index < instruction.OpCount; ++index)
      operands.Add(Operand(instruction, index, addressBits));
    return operands.MoveToImmutable();
  }

  private static X86Operand Operand(in Instruction instruction, int index, int addressBits) => instruction.GetOpKind(index) switch {
    OpKind.Register => new X86Operand.Register(Name(instruction.GetOpRegister(index))!, instruction.GetOpRegister(index).GetSize() * 8),
    OpKind.NearBranch16 or OpKind.NearBranch32 => new X86Operand.Relative(instruction.NearBranchTarget),
    OpKind.FarBranch16 => new X86Operand.FarPointer(instruction.FarBranchSelector, instruction.FarBranch16, 16),
    OpKind.FarBranch32 => new X86Operand.FarPointer(instruction.FarBranchSelector, instruction.FarBranch32, 32),
    OpKind.Immediate8 => new X86Operand.Immediate(instruction.Immediate8, 8),
    OpKind.Immediate8_2nd => new X86Operand.Immediate(instruction.Immediate8_2nd, 8),
    OpKind.Immediate16 => new X86Operand.Immediate(instruction.Immediate16, 16),
    OpKind.Immediate32 => new X86Operand.Immediate(instruction.Immediate32, 32),
    OpKind.Immediate8to16 => new X86Operand.Immediate((ushort)instruction.Immediate8to16, 16),
    OpKind.Immediate8to32 => new X86Operand.Immediate((uint)instruction.Immediate8to32, 32),
    var kind => Memory(instruction, kind, addressBits)
  };

  private static X86Operand.Memory Memory(in Instruction instruction, OpKind kind, int addressBits) {
    var segment = Name(instruction.SegmentPrefix);
    var bits = instruction.MemorySize.GetSize() * 8;
    if (kind == OpKind.Memory) {
      var @base = Name(instruction.MemoryBase);
      var displacement = instruction.MemoryDisplacement32;
      return new(@base, Name(instruction.MemoryIndex), instruction.MemoryIndexScale,
        @base is null ? displacement : addressBits == 16 ? unchecked((short)displacement) : (int)displacement, segment, bits);
    }
    var register = kind switch {
      OpKind.MemorySegSI => "si",
      OpKind.MemorySegESI => "esi",
      OpKind.MemorySegDI or OpKind.MemoryESDI => "di",
      _ => "edi"
    };
    if (kind is OpKind.MemoryESDI or OpKind.MemoryESEDI)
      segment = "es";
    return new(register, null, 1, 0, segment, bits);
  }

  private static string? Name(Register value) => value == Register.None ? null : value.ToString().ToLowerInvariant();

  internal static FlowKind Flow(in Instruction instruction, ulong? target, string group) {
    if (group == "trap")
      return FlowKind.Trap;
    return instruction.FlowControl switch {
      FlowControl.Next => FlowKind.Sequential,
      FlowControl.UnconditionalBranch when target.HasValue => FlowKind.Jump,
      FlowControl.UnconditionalBranch or FlowControl.IndirectBranch => FlowKind.IndirectJump,
      FlowControl.ConditionalBranch => FlowKind.ConditionalJump,
      FlowControl.Return => FlowKind.Return,
      FlowControl.Call when target.HasValue => FlowKind.Call,
      FlowControl.Call when instruction.IsCallFar => FlowKind.IndirectCall,
      FlowControl.IndirectCall => FlowKind.IndirectCall,
      _ => FlowKind.Trap
    };
  }

  internal static int OperandBits(in Instruction instruction, ImmutableArray<X86Operand> operands, int fallback) {
    if (instruction.OpCode.OperandSize != 0)
      return instruction.OpCode.OperandSize;
    foreach (var operand in operands)
      if (operand is X86Operand.Register { Bits: var registerBits } && registerBits != 0)
        return registerBits;
      else if (operand is X86Operand.Memory { Bits: var memoryBits } && memoryBits != 0)
        return memoryBits;
    return fallback;
  }

}
