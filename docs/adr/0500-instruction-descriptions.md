# ADR 0500 — One instruction description per ISA drives decoding, encoding and semantics

Area: native

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2225](https://github.com/Hawkynt/Polypiler/issues/2225) (spike, time box 5 days) |
| Builds on | `spec/binary/mos6502/instructions.yaml` (#1018), `Mos6502Semantics` (#1027), the MachineIR interpreter |
| Sourcing | rung 3: MCS6500 Microcomputer Family Programming Manual (MOS Technology, 1976); Bruce Clark, "Decimal Mode" (6502.org), appendix A, for ADC and SBC in decimal mode. Ghidra's SLEIGH and Cranelift's ISLE were read as architecture references only. No code was copied. |
| Evidence | [`evidence/0500/`](evidence/0500/): the description, the harness, `agreement.tsv` (one row per documented opcode) and `summary.txt` |

## Question

Five ISAs are being decoded at the same time (#915, #920, #933, #1029, #1052), and each grows its own
tables. A backend to the 6502 or the Z80 will need selection tables too. Can one description per ISA
drive the decoder, `IInstructionSemantics`, the lifter's input, the encoder and an instruction
selector? And is that cheaper to maintain than today's hand-written code per ISA?

## Options

| Option | What it means |
| --- | --- |
| 1. Hand-written per ISA (status quo for semantics) | a decoder, `IInstructionSemantics` and an assembler in C# per ISA |
| 2. One description per ISA, semantics included | the encoding table plus the meaning of every instruction as data, in a small typed expression language; decoder, encoder and MachineIR semantics are generated from it |
| 3. Description of encoding and operands only | the table drives decoding and encoding; semantics stay hand-written |

For the 6502, option 3 is already what `main` has for decoding. `spec/binary/mos6502/instructions.yaml`
(opcode, mnemonic, mode, length, cycles, flags written) is the table that `OpcodeTable`,
`Mos6502Decoder` and the planned assembler of #1019 read. So the experiment measures what option 2 adds
on top of option 3.

## The experiment

The harness (`evidence/0500/harness`, a console program outside `Polypiler.slnx`, run as its
README says) reads two files:

- **option 3:** `spec/binary/mos6502/instructions.yaml` as it is on `main`. A generic `TableCodec`
  generates the decoder and the encoder from it;
- **option 2:** the same table plus `evidence/0500/mos6502.semantics.yaml`, 96 lines. That file holds
  the effective address of the 10 memory modes and the meaning of all 56 mnemonics, ADC and SBC in
  binary and decimal mode included. A generic `SemanticsGenerator` turns each decoded instruction into
  MachineIR, the same IR `Mos6502Semantics` produces.

It compares every documented opcode with four oracles:

| Comparison | How | Result |
| --- | --- | --- |
| generated decoder vs `Mos6502Decoder` | all 256 byte values at 0x0000, 0x1234 and 0xFFFE (wrapping), 4 operand patterns each: mnemonic, mode, operand, length, branch target | 151 / 151 opcodes agree; the 105 undocumented values are refused by both |
| generated encoder vs `OpcodeTable.Find` | 3 operands per opcode (0, the middle, the largest), byte for byte, and `decode(encode(x)) = x`; an operand too wide is refused | 151 / 151 agree; all 728 pairs of mnemonic and mode agree on whether the 6502 has them |
| generated semantics vs `Mos6502Semantics` | 200 random states per opcode (SplitMix64, seed `0x22250000 + opcode`), both fragments run by `MachineInterpreter`; registers, flags and every byte of memory compared | 135 / 135 opcodes agree on all 200 states (ADC and SBC have no hand-written semantics yet, #1026) |
| generated semantics vs SingleStepTests | the hardware-validated vectors of `SingleStepTests/65x02@2f6980a2` (MIT): the repository's sample of 200 cases for 135 opcodes, and the first 100 cases of each of the 16 ADC and SBC opcodes, kept in `evidence/0500/singlestep/` | 151 / 151 opcodes agree on every case, decimal mode included |

The boundary rows of the issue are in `agreement.tsv`: 0x00 `BRK` and 0xFE `INC absoluteX` agree on all
four comparisons. So does one opcode of each of the 13 addressing modes.

Two harness mistakes were found and fixed on the way, both in the harness and neither in the
description. Random states were filled before the instruction bytes, so a pointer could change under
the instruction. A sign extension of a constant was not folded. The final run is the one recorded.

### Size

| What | Option 1 (hand-written, on `main`) | Option 2 |
| --- | --- | --- |
| encoding table | `instructions.yaml` 298 lines, shared | the same file |
| decoder and encoder | `Mos6502Decoder` 123 + `OpcodeTable` 85 = 208 lines of C# per ISA | generic `TableCodec`, about 70 lines for every ISA |
| semantics | `Mos6502Semantics` 261 + `FragmentBuilder` 106 + `EffectiveAddress` 49 = 416 lines of C#, without ADC and SBC | 96 lines of description per ISA, with ADC and SBC; generic `SemanticsGenerator` 322 lines for every ISA |

Per ISA, option 2 costs about a quarter of the C# that option 1 needs for semantics. ADC and SBC with
their decimal-mode quirks are 9 of the 96 lines. The generator is paid once.

### The 65C02 (#1029)

On top of the 6502 description, the 65C02 needs:

- about 27 new table rows;
- 2 new modes: `(zp)`, and `(abs,X)` for `JMP`;
- about 15 lines of semantics: `BRA`, `PHX`, `PHY`, `PLX`, `PLY`, `STZ`, `TRB`, `TSB`; `INC A` and `DEC A`
  through `R`; `BIT #` setting only Z; decimal-mode N and Z; `JMP (abs)` without the page wrap.

With option 1, the same changes are C# in the decoder, `EffectiveAddress` and `Mos6502Semantics`,
about 80 lines, each reviewed as code. Option 2 needs one thing the harness does not have yet: a variant
file that extends another and overrides single mnemonics or modes. That is part of the generator
issue below.

## Decision

**Option 2 for the 8-bit ISAs. Option 1 stays for x86 until evidence says otherwise.**

- The 6502 family is described by its encoding table and a semantics file in the language of
  `mos6502.semantics.yaml`. Decoder, encoder and `IInstructionSemantics` are generated from them. The
  hand-written classes are retired only after the generated ones agree with them, and with the
  SingleStepTests vectors, on every documented opcode. That is the bar this experiment met.
- The language stays small and typed: `u8`, `u16` and `bool` values, registers, flags, memory, the
  effective address of a mode, temporaries, the operators of MachineIR, and `goto`, `branch` and `trap`
  for control. A construct that MachineIR has no operation for is not added to the language. It is a
  sign that the instruction belongs to hand-written semantics.
- **Lifting:** the generated semantics are MachineIR, which is what the lifter consumes. Nothing extra
  is needed.
- **Instruction selection** from the same semantics (each instruction's expression as a pattern) is
  plausible but was not measured. It gets its own spike before a backend relies on it.
- **x86 and the other prefix- and ModRM-encoded ISAs** keep their hand-written decoders. A flat
  opcode table cannot express prefixes, ModRM/SIB and operand-size rules. Describing those needs field
  patterns in the style of SLEIGH, and this spike did not test that.

### Rejected

- **Option 1:** four times the per-ISA code for semantics, and every CPU variant is a code change.
  `ADC` and `SBC` are still missing on `main` after #1027, while the description states them in 9 lines
  that agree with the hardware vectors.
- **Option 3 alone:** that is `main` today. It does not touch semantics, the largest part per ISA and
  the part where the 65C02 and the 6502 differ.

## Consequences

Follow-up issues, as drafts:

- [#2253](https://github.com/Hawkynt/Polypiler/issues/2253): the generator. `spec/binary/<isa>/semantics.yaml`,
  the generated decoder, encoder and `IInstructionSemantics` for the 6502, variant files, and agreement
  tests replacing the harness;
- [#2254](https://github.com/Hawkynt/Polypiler/issues/2254): the 65C02 as a variant of the 6502
  description, after #1029 lands;
- [#2255](https://github.com/Hawkynt/Polypiler/issues/2255): a spike on instruction selection from the
  semantic description.

No ISA issue in flight changes. #1026 (ADC and SBC) may take the 9 lines of this description as its
specification.
