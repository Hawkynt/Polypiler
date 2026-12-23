using System;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// The canonical (non-alias) mnemonics of the decoded A64 integer instructions: an alias such as <c>CMP</c>,
/// <c>LSL</c> or <c>MOV</c> is the instruction it spells, and its text is <see cref="A64Instruction.Alias"/>.
/// <see cref="Opaque"/> stands for every instruction of a group the decoder keeps without decoding its operands.
/// </summary>
public enum A64Mnemonic {

  /// <summary>An instruction of an opaque group, kept without its operands (its text is the alias).</summary>
  Opaque,

  /// <summary><c>ADD</c>: add.</summary>
  Add,

  /// <summary><c>ADDS</c>: add, setting the flags.</summary>
  Adds,

  /// <summary><c>SUB</c>: subtract.</summary>
  Sub,

  /// <summary><c>SUBS</c>: subtract, setting the flags.</summary>
  Subs,

  /// <summary><c>AND</c>: bitwise and.</summary>
  And,

  /// <summary><c>ANDS</c>: bitwise and, setting the flags.</summary>
  Ands,

  /// <summary><c>ORR</c>: bitwise or.</summary>
  Orr,

  /// <summary><c>EOR</c>: bitwise exclusive or.</summary>
  Eor,

  /// <summary><c>BIC</c>: bitwise bit clear.</summary>
  Bic,

  /// <summary><c>BICS</c>: bitwise bit clear, setting the flags.</summary>
  Bics,

  /// <summary><c>ORN</c>: bitwise or not.</summary>
  Orn,

  /// <summary><c>EON</c>: bitwise exclusive or not.</summary>
  Eon,

  /// <summary><c>MOVZ</c>: move wide with zero.</summary>
  Movz,

  /// <summary><c>MOVN</c>: move wide with not.</summary>
  Movn,

  /// <summary><c>MOVK</c>: move wide with keep.</summary>
  Movk,

  /// <summary><c>SBFM</c>: signed bitfield move.</summary>
  Sbfm,

  /// <summary><c>BFM</c>: bitfield move.</summary>
  Bfm,

  /// <summary><c>UBFM</c>: unsigned bitfield move.</summary>
  Ubfm,

  /// <summary><c>EXTR</c>: extract register.</summary>
  Extr,

  /// <summary><c>ADR</c>: form a PC-relative address.</summary>
  Adr,

  /// <summary><c>ADRP</c>: form a PC-relative address to a 4 KiB page.</summary>
  Adrp,

  /// <summary><c>ADC</c>: add with carry.</summary>
  Adc,

  /// <summary><c>ADCS</c>: add with carry, setting the flags.</summary>
  Adcs,

  /// <summary><c>SBC</c>: subtract with carry.</summary>
  Sbc,

  /// <summary><c>SBCS</c>: subtract with carry, setting the flags.</summary>
  Sbcs,

  /// <summary><c>CSEL</c>: conditional select.</summary>
  Csel,

  /// <summary><c>CSINC</c>: conditional select increment.</summary>
  Csinc,

  /// <summary><c>CSINV</c>: conditional select invert.</summary>
  Csinv,

  /// <summary><c>CSNEG</c>: conditional select negation.</summary>
  Csneg,

  /// <summary><c>CCMP</c>: conditional compare.</summary>
  Ccmp,

  /// <summary><c>CCMN</c>: conditional compare negative.</summary>
  Ccmn,

  /// <summary><c>MADD</c>: multiply-add.</summary>
  Madd,

  /// <summary><c>MSUB</c>: multiply-subtract.</summary>
  Msub,

  /// <summary><c>SMADDL</c>: signed multiply-add long.</summary>
  Smaddl,

  /// <summary><c>SMSUBL</c>: signed multiply-subtract long.</summary>
  Smsubl,

  /// <summary><c>UMADDL</c>: unsigned multiply-add long.</summary>
  Umaddl,

  /// <summary><c>UMSUBL</c>: unsigned multiply-subtract long.</summary>
  Umsubl,

  /// <summary><c>SMULH</c>: signed multiply high.</summary>
  Smulh,

  /// <summary><c>UMULH</c>: unsigned multiply high.</summary>
  Umulh,

  /// <summary><c>UDIV</c>: unsigned divide.</summary>
  Udiv,

  /// <summary><c>SDIV</c>: signed divide.</summary>
  Sdiv,

  /// <summary><c>LSLV</c>: logical shift left variable.</summary>
  Lslv,

  /// <summary><c>LSRV</c>: logical shift right variable.</summary>
  Lsrv,

  /// <summary><c>ASRV</c>: arithmetic shift right variable.</summary>
  Asrv,

  /// <summary><c>RORV</c>: rotate right variable.</summary>
  Rorv,

  /// <summary><c>CLZ</c>: count leading zeros.</summary>
  Clz,

  /// <summary><c>CLS</c>: count leading sign bits.</summary>
  Cls,

  /// <summary><c>RBIT</c>: reverse bits.</summary>
  Rbit,

  /// <summary><c>REV</c>: reverse bytes.</summary>
  Rev,

  /// <summary><c>REV16</c>: reverse bytes in halfwords.</summary>
  Rev16,

  /// <summary><c>REV32</c>: reverse bytes in words.</summary>
  Rev32,

  /// <summary><c>CRC32B</c>: CRC-32 of a byte.</summary>
  Crc32b,

  /// <summary><c>CRC32H</c>: CRC-32 of a halfword.</summary>
  Crc32h,

  /// <summary><c>CRC32W</c>: CRC-32 of a word.</summary>
  Crc32w,

  /// <summary><c>CRC32X</c>: CRC-32 of a doubleword.</summary>
  Crc32x,

  /// <summary><c>CRC32CB</c>: CRC-32C of a byte.</summary>
  Crc32cb,

  /// <summary><c>CRC32CH</c>: CRC-32C of a halfword.</summary>
  Crc32ch,

  /// <summary><c>CRC32CW</c>: CRC-32C of a word.</summary>
  Crc32cw,

  /// <summary><c>CRC32CX</c>: CRC-32C of a doubleword.</summary>
  Crc32cx,

  /// <summary><c>B</c>: branch.</summary>
  B,

  /// <summary><c>BL</c>: branch with link.</summary>
  Bl,

  /// <summary><c>B.cond</c>: branch conditionally.</summary>
  BCond,

  /// <summary><c>CBZ</c>: compare and branch on zero.</summary>
  Cbz,

  /// <summary><c>CBNZ</c>: compare and branch on nonzero.</summary>
  Cbnz,

  /// <summary><c>TBZ</c>: test bit and branch if zero.</summary>
  Tbz,

  /// <summary><c>TBNZ</c>: test bit and branch if nonzero.</summary>
  Tbnz,

  /// <summary><c>BR</c>: branch to register.</summary>
  Br,

  /// <summary><c>BLR</c>: branch with link to register.</summary>
  Blr,

  /// <summary><c>RET</c>: return from subroutine.</summary>
  Ret,

  /// <summary><c>SVC</c>: supervisor call.</summary>
  Svc,

  /// <summary><c>BRK</c>: breakpoint.</summary>
  Brk,

  /// <summary><c>UDF</c>: permanently undefined.</summary>
  Udf,

  /// <summary><c>HINT</c>: hint, NOP among them.</summary>
  Hint,

  /// <summary><c>MRS</c>: move system register NZCV to a general register.</summary>
  Mrs,

  /// <summary><c>MSR</c>: move a general register to system register NZCV.</summary>
  Msr,

  /// <summary><c>LDR</c>: load register.</summary>
  Ldr,

  /// <summary><c>LDRB</c>: load register byte.</summary>
  Ldrb,

  /// <summary><c>LDRH</c>: load register halfword.</summary>
  Ldrh,

  /// <summary><c>LDRSB</c>: load register signed byte.</summary>
  Ldrsb,

  /// <summary><c>LDRSH</c>: load register signed halfword.</summary>
  Ldrsh,

  /// <summary><c>LDRSW</c>: load register signed word.</summary>
  Ldrsw,

  /// <summary><c>STR</c>: store register.</summary>
  Str,

  /// <summary><c>STRB</c>: store register byte.</summary>
  Strb,

  /// <summary><c>STRH</c>: store register halfword.</summary>
  Strh,

  /// <summary><c>LDUR</c>: load register, unscaled.</summary>
  Ldur,

  /// <summary><c>LDURB</c>: load register byte, unscaled.</summary>
  Ldurb,

  /// <summary><c>LDURH</c>: load register halfword, unscaled.</summary>
  Ldurh,

  /// <summary><c>LDURSB</c>: load register signed byte, unscaled.</summary>
  Ldursb,

  /// <summary><c>LDURSH</c>: load register signed halfword, unscaled.</summary>
  Ldursh,

  /// <summary><c>LDURSW</c>: load register signed word, unscaled.</summary>
  Ldursw,

  /// <summary><c>STUR</c>: store register, unscaled.</summary>
  Stur,

  /// <summary><c>STURB</c>: store register byte, unscaled.</summary>
  Sturb,

  /// <summary><c>STURH</c>: store register halfword, unscaled.</summary>
  Sturh,

  /// <summary><c>LDTR</c>: load register, unprivileged.</summary>
  Ldtr,

  /// <summary><c>LDTRB</c>: load register byte, unprivileged.</summary>
  Ldtrb,

  /// <summary><c>LDTRH</c>: load register halfword, unprivileged.</summary>
  Ldtrh,

  /// <summary><c>LDTRSB</c>: load register signed byte, unprivileged.</summary>
  Ldtrsb,

  /// <summary><c>LDTRSH</c>: load register signed halfword, unprivileged.</summary>
  Ldtrsh,

  /// <summary><c>LDTRSW</c>: load register signed word, unprivileged.</summary>
  Ldtrsw,

  /// <summary><c>STTR</c>: store register, unprivileged.</summary>
  Sttr,

  /// <summary><c>STTRB</c>: store register byte, unprivileged.</summary>
  Sttrb,

  /// <summary><c>STTRH</c>: store register halfword, unprivileged.</summary>
  Sttrh,

  /// <summary><c>PRFM</c>: prefetch memory.</summary>
  Prfm,

  /// <summary><c>PRFUM</c>: prefetch memory, unscaled.</summary>
  Prfum,

  /// <summary><c>LDP</c>: load pair of registers.</summary>
  Ldp,

  /// <summary><c>LDPSW</c>: load pair of registers, signed word.</summary>
  Ldpsw,

  /// <summary><c>STP</c>: store pair of registers.</summary>
  Stp,

  /// <summary><c>LDNP</c>: load pair of registers, non-temporal.</summary>
  Ldnp,

  /// <summary><c>STNP</c>: store pair of registers, non-temporal.</summary>
  Stnp

}

/// <summary>The condition codes of <c>B.cond</c>, the conditional selects and compares, in encoding order.</summary>
public enum A64Condition {

  /// <summary><c>eq</c>: equal (Z set).</summary>
  Eq,

  /// <summary><c>ne</c>: not equal.</summary>
  Ne,

  /// <summary><c>hs</c>: unsigned higher or same (C set).</summary>
  Hs,

  /// <summary><c>lo</c>: unsigned lower.</summary>
  Lo,

  /// <summary><c>mi</c>: negative (N set).</summary>
  Mi,

  /// <summary><c>pl</c>: positive or zero.</summary>
  Pl,

  /// <summary><c>vs</c>: overflow (V set).</summary>
  Vs,

  /// <summary><c>vc</c>: no overflow.</summary>
  Vc,

  /// <summary><c>hi</c>: unsigned higher.</summary>
  Hi,

  /// <summary><c>ls</c>: unsigned lower or same.</summary>
  Ls,

  /// <summary><c>ge</c>: signed greater or equal.</summary>
  Ge,

  /// <summary><c>lt</c>: signed less than.</summary>
  Lt,

  /// <summary><c>gt</c>: signed greater than.</summary>
  Gt,

  /// <summary><c>le</c>: signed less or equal.</summary>
  Le,

  /// <summary><c>al</c>: always.</summary>
  Al,

  /// <summary><c>nv</c>: always (encoded as never).</summary>
  Nv

}

/// <summary>The optional CPU features the decoder knows; an instruction that needs one the caller has not enabled is <c>PLY3853</c>.</summary>
[Flags]
public enum A64Features {

  /// <summary>The ARMv8.0-A base instruction set alone.</summary>
  None = 0,

  /// <summary>The CRC32 instructions (<c>FEAT_CRC32</c>).</summary>
  Crc = 1

}

/// <summary>One decoded A64 instruction.</summary>
/// <param name="Address">The address of the instruction.</param>
/// <param name="Mnemonic">The canonical instruction; <see cref="A64Mnemonic.Opaque"/> for a group kept without operands.</param>
/// <param name="Is64Bit">Whether the instruction operates on 64-bit registers (<c>sf</c> = 1, or the access size of a load).</param>
/// <param name="Operands">The operands of the canonical instruction, register 31 resolved per position.</param>
/// <param name="Condition">The condition of a conditional branch, select or compare.</param>
/// <param name="Flow">How control leaves the instruction.</param>
/// <param name="Target">The target of a direct branch or call.</param>
/// <param name="Alias">The preferred disassembly, as <c>llvm-mc</c> prints it.</param>
/// <param name="Group">The group of <c>spec/binary/aarch64/instructions.yaml</c>.</param>
/// <param name="Encoding">The instruction word.</param>
public sealed record A64Instruction(ulong Address, A64Mnemonic Mnemonic, bool Is64Bit, ImmutableArray<A64Operand> Operands,
  A64Condition? Condition, FlowKind Flow, ulong? Target, string Alias, string Group, uint Encoding) {

  /// <summary>The length of every A64 instruction in bytes.</summary>
  public const int Length = 4;

  /// <summary>The mnemonic of <see cref="Alias"/>: its first word, such as <c>cmp</c> for a <c>SUBS</c>.</summary>
  public string AliasMnemonic => this.Alias.Split(' ')[0];

  /// <inheritdoc/>
  public bool Equals(A64Instruction? other)
    => other is not null && this.Address == other.Address && this.Mnemonic == other.Mnemonic && this.Is64Bit == other.Is64Bit
      && this.Operands.SequenceEqual(other.Operands) && this.Condition == other.Condition && this.Flow == other.Flow
      && this.Target == other.Target && this.Alias == other.Alias && this.Group == other.Group && this.Encoding == other.Encoding;

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Address, this.Encoding);

  /// <inheritdoc/>
  public override string ToString() => this.Alias;

}

/// <summary>A decoded instruction and its diagnostics: an error has no instruction, an opaque group a warning beside it.</summary>
/// <param name="Instruction">The instruction, or <see langword="null"/>.</param>
/// <param name="Diagnostics">The diagnostics.</param>
public sealed record A64DecodeResult(A64Instruction? Instruction, ImmutableArray<Diagnostic> Diagnostics) {

  /// <inheritdoc/>
  public bool Equals(A64DecodeResult? other)
    => other is not null && Equals(this.Instruction, other.Instruction) && this.Diagnostics.SequenceEqual(other.Diagnostics);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Instruction, this.Diagnostics.Length);

}
