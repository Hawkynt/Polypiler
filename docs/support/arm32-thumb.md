---
name: ARM32 / Thumb
table: formats
order: 350
dialect: ARMv7-A ARM state (A32), little-endian, AAPCS
reads: partial
writes: planned
sources:
targets:
---

# ARM32 / Thumb

`ArmDecoder` decodes ARM-state words top-down as the Arm ARM lays them out (chapter A5):
data processing in all four operand forms with the `S` forms,
shifts and their `MOV` aliases,
`MOVW`/`MOVT`,
the integer multiplies,
`SDIV`/`UDIV` under the `idiv` feature (`PLY3805`),
the word,
byte,
halfword,
signed and dual loads and stores in every addressing mode,
`LDM`/`STM` in the four modes with `PUSH`/`POP`,
`B`/`BL`/`BX`/`BLX`,
the reversal,
extension and bit-field instructions,
`SVC`/`BKPT`/`UDF`/`NOP`,
under every condition.
It reports immediates after rotation and branch targets with the +8 pipeline offset,
and prints the text `llvm-mc` prints (`spec/machine/arm32.yaml`,
`spec/binary/arm32/instructions.yaml`,
checked against `llvm-mc`/`llvm-objdump`).
UNDEFINED encodings are `PLY3800`;
UNPREDICTABLE ones are `PLY3803`.
VFP/NEON and coprocessor,
exclusive access,
system and DSP instructions are classified for preservation (`PLY3802`).
Nothing is lifted yet;
Thumb and big-endian are refused (`PLY3804`).
