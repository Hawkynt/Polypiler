---
name: AArch64
table: formats
order: 360
dialect: A64 (ARMv8.0-A, little-endian), AAPCS64
reads: partial
writes: planned
sources:
targets:
---

# AArch64

`A64Decoder` decodes the ARMv8.0-A integer instructions (data processing with immediates and registers,
bitfield and logical-immediate forms,
branches,
the hint space,
`NZCV` moves and the integer loads and stores in every addressing mode) to canonical instructions with typed operands,
register 31 resolved as `SP` or `ZR`,
expanded immediates and branch targets,
and prints the alias `llvm-mc` prints (`spec/machine/aarch64.yaml`,
`spec/binary/aarch64/instructions.yaml`,
checked against `llvm-mc`/`llvm-objdump`).
FP/SIMD,
SVE,
SME,
atomics and system instructions are classified for preservation (`PLY3852`);
CRC32 needs the `crc` feature (`PLY3853`).
Nothing is lifted yet;
big-endian and other modes are refused (`PLY3854`).
