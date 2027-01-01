using System;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>The instruction sets of a 32-bit ARM core; only <see cref="Arm"/> is decoded here (Thumb is #921).</summary>
public enum ArmMode {

  /// <summary>ARM state: A32, four bytes per instruction.</summary>
  Arm,

  /// <summary>Thumb state: T32.</summary>
  Thumb

}

/// <summary>The optional CPU features the decoder honours.</summary>
[Flags]
public enum ArmFeatures {

  /// <summary>None.</summary>
  None = 0,

  /// <summary>The integer divide instructions <c>SDIV</c> and <c>UDIV</c> in ARM state (ARMv7-A with the virtualization extensions, ARMv7VE).</summary>
  Idiv = 1

}

/// <summary>The condition of an instruction (Arm ARM A8.3); <see cref="Al"/> for an unconditional one.</summary>
public enum ArmCondition {

  /// <summary>Equal.</summary>
  Eq,

  /// <summary>Not equal.</summary>
  Ne,

  /// <summary>Carry set, unsigned higher or same.</summary>
  Hs,

  /// <summary>Carry clear, unsigned lower.</summary>
  Lo,

  /// <summary>Minus, negative.</summary>
  Mi,

  /// <summary>Plus, positive or zero.</summary>
  Pl,

  /// <summary>Overflow.</summary>
  Vs,

  /// <summary>No overflow.</summary>
  Vc,

  /// <summary>Unsigned higher.</summary>
  Hi,

  /// <summary>Unsigned lower or same.</summary>
  Ls,

  /// <summary>Signed greater than or equal.</summary>
  Ge,

  /// <summary>Signed less than.</summary>
  Lt,

  /// <summary>Signed greater than.</summary>
  Gt,

  /// <summary>Signed less than or equal.</summary>
  Le,

  /// <summary>Always.</summary>
  Al

}

/// <summary>The canonical instruction of an encoding; aliases such as <c>LSL</c> or <c>PUSH</c> are their instruction, spelled in <see cref="ArmInstruction.Text"/>.</summary>
public enum ArmMnemonic {

  /// <summary>An instruction of an opaque group.</summary>
  Opaque,

  /// <summary>Bitwise AND.</summary>
  And,

  /// <summary>Bitwise exclusive OR.</summary>
  Eor,

  /// <summary>Subtract.</summary>
  Sub,

  /// <summary>Reverse subtract.</summary>
  Rsb,

  /// <summary>Add.</summary>
  Add,

  /// <summary>Add with carry.</summary>
  Adc,

  /// <summary>Subtract with carry.</summary>
  Sbc,

  /// <summary>Reverse subtract with carry.</summary>
  Rsc,

  /// <summary>Test.</summary>
  Tst,

  /// <summary>Test equivalence.</summary>
  Teq,

  /// <summary>Compare.</summary>
  Cmp,

  /// <summary>Compare negative.</summary>
  Cmn,

  /// <summary>Bitwise OR.</summary>
  Orr,

  /// <summary>Move, the shifts <c>LSL</c>, <c>LSR</c>, <c>ASR</c>, <c>ROR</c> and <c>RRX</c> included.</summary>
  Mov,

  /// <summary>Bit clear.</summary>
  Bic,

  /// <summary>Bitwise NOT.</summary>
  Mvn,

  /// <summary>Move a 16-bit immediate, zero-extended.</summary>
  Movw,

  /// <summary>Move a 16-bit immediate to the top half.</summary>
  Movt,

  /// <summary>Multiply.</summary>
  Mul,

  /// <summary>Multiply accumulate.</summary>
  Mla,

  /// <summary>Multiply and subtract.</summary>
  Mls,

  /// <summary>Unsigned multiply long.</summary>
  Umull,

  /// <summary>Unsigned multiply accumulate long.</summary>
  Umlal,

  /// <summary>Signed multiply long.</summary>
  Smull,

  /// <summary>Signed multiply accumulate long.</summary>
  Smlal,

  /// <summary>Signed divide.</summary>
  Sdiv,

  /// <summary>Unsigned divide.</summary>
  Udiv,

  /// <summary>Load register.</summary>
  Ldr,

  /// <summary>Store register.</summary>
  Str,

  /// <summary>Load register byte.</summary>
  Ldrb,

  /// <summary>Store register byte.</summary>
  Strb,

  /// <summary>Load register halfword.</summary>
  Ldrh,

  /// <summary>Store register halfword.</summary>
  Strh,

  /// <summary>Load register signed byte.</summary>
  Ldrsb,

  /// <summary>Load register signed halfword.</summary>
  Ldrsh,

  /// <summary>Load register dual.</summary>
  Ldrd,

  /// <summary>Store register dual.</summary>
  Strd,

  /// <summary>Load multiple, increment after (<c>POP</c> with <c>SP</c> and writeback).</summary>
  Ldm,

  /// <summary>Load multiple, decrement after.</summary>
  Ldmda,

  /// <summary>Load multiple, decrement before.</summary>
  Ldmdb,

  /// <summary>Load multiple, increment before.</summary>
  Ldmib,

  /// <summary>Store multiple, increment after.</summary>
  Stm,

  /// <summary>Store multiple, decrement after.</summary>
  Stmda,

  /// <summary>Store multiple, decrement before (<c>PUSH</c> with <c>SP</c> and writeback).</summary>
  Stmdb,

  /// <summary>Store multiple, increment before.</summary>
  Stmib,

  /// <summary>Branch.</summary>
  B,

  /// <summary>Branch with link.</summary>
  Bl,

  /// <summary>Branch and exchange.</summary>
  Bx,

  /// <summary>Branch with link and exchange, to a register or to an immediate target in Thumb state.</summary>
  Blx,

  /// <summary>Count leading zeros.</summary>
  Clz,

  /// <summary>Byte-reverse word.</summary>
  Rev,

  /// <summary>Byte-reverse packed halfword.</summary>
  Rev16,

  /// <summary>Byte-reverse signed halfword.</summary>
  Revsh,

  /// <summary>Reverse bits.</summary>
  Rbit,

  /// <summary>Zero-extend byte.</summary>
  Uxtb,

  /// <summary>Zero-extend halfword.</summary>
  Uxth,

  /// <summary>Sign-extend byte.</summary>
  Sxtb,

  /// <summary>Sign-extend halfword.</summary>
  Sxth,

  /// <summary>Unsigned bit-field extract.</summary>
  Ubfx,

  /// <summary>Signed bit-field extract.</summary>
  Sbfx,

  /// <summary>Bit-field insert.</summary>
  Bfi,

  /// <summary>Bit-field clear.</summary>
  Bfc,

  /// <summary>Supervisor call.</summary>
  Svc,

  /// <summary>Breakpoint.</summary>
  Bkpt,

  /// <summary>Permanently undefined.</summary>
  Udf,

  /// <summary>No operation.</summary>
  Nop

}

/// <summary>The result of decoding: the instruction and its warnings, or the diagnostic that refused the bytes.</summary>
/// <param name="Instruction">The instruction, or <see langword="null"/>.</param>
/// <param name="Diagnostics">The diagnostics.</param>
public sealed record ArmDecodeResult(ArmInstruction? Instruction, ImmutableArray<Diagnostic> Diagnostics) {

  /// <inheritdoc/>
  public bool Equals(ArmDecodeResult? other)
    => other is not null && Equals(this.Instruction, other.Instruction) && this.Diagnostics.SequenceEqual(other.Diagnostics);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Instruction, this.Diagnostics.Length);

}

/// <summary>One decoded A32 instruction.</summary>
/// <param name="Address">Its address.</param>
/// <param name="Length">Its length in bytes, 4.</param>
/// <param name="Mnemonic">The canonical instruction.</param>
/// <param name="Condition">The condition.</param>
/// <param name="SetFlags">Whether it updates the flags (the <c>S</c> bit).</param>
/// <param name="Operands">The operands in assembler order.</param>
/// <param name="Flow">How control leaves it.</param>
/// <param name="Target">The branch target, address + 8 + offset, for a direct branch.</param>
/// <param name="Group">Its group of <c>spec/binary/arm32/instructions.yaml</c>.</param>
/// <param name="Encoding">The instruction word.</param>
public sealed record ArmInstruction(ulong Address, int Length, ArmMnemonic Mnemonic, ArmCondition Condition, bool SetFlags,
  ImmutableArray<ArmOperand> Operands, FlowKind Flow, ulong? Target, string Group, uint Encoding) {

  /// <summary>The length of every A32 instruction.</summary>
  public const int Size = 4;

  /// <summary>The text in unified assembler syntax, as <c>llvm-mc</c> prints it; <c>.inst 0x…</c> for an opaque instruction.</summary>
  public string Text { get; init; } = "";

  /// <summary>The name diagnostics give the instruction: its mnemonic, or for an opaque one the name of its encoding.</summary>
  public string Name { get; init; } = "";

  /// <inheritdoc/>
  public override string ToString() => this.Text;

  /// <inheritdoc/>
  public bool Equals(ArmInstruction? other)
    => other is not null && this.Address == other.Address && this.Length == other.Length && this.Mnemonic == other.Mnemonic
      && this.Condition == other.Condition && this.SetFlags == other.SetFlags && this.Operands.SequenceEqual(other.Operands)
      && this.Flow == other.Flow && this.Target == other.Target && this.Group == other.Group && this.Encoding == other.Encoding
      && this.Text == other.Text && this.Name == other.Name;

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Address, this.Mnemonic, this.Encoding, this.Text);

}
