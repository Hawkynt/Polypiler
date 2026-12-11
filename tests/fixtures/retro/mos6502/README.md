# MOS 6502 image fixtures

The image loaders of #1024 (`Polypiler.Core.BinaryFormats.Mos6502`) and the machine profile
document (`spec/schemas/machine-profile.schema.json`).

| File | Content | Made by |
| --- | --- | --- |
| `sum8.s` | `sum8`: adds `len` bytes at the pointer in `$FB`/`$FC` into A, `len` at `$FD`, the sum to `$FE`; `.org $C000` | written for this repository |
| `sum8.cfg` | the `ld65` memory map: one block at `$C000` | written for this repository |
| `sum8.bin` | the 14 bytes `A9 00 A8 18 71 FB C8 C4 FD D0 F8 85 FE 60` | `ld65 -C sum8.cfg -o sum8.bin sum8.o` |
| `sum8.lst` | the listing of `sum8.s` | `ca65 -l sum8.lst -o sum8.o sum8.s` |
| `sum8.prg` | `00 C0` and the bytes of `sum8.bin` | the 2-byte load address `$C000` written in front of `sum8.bin` |
| `sum8.machine.json` | the profile of `sum8`: load address and entry `$C000`, decimal flag clear at entry | written for this repository |
| `gaps.s` | two blocks at `$C000` and `$C100`, data longer than four bytes, two bytes reserved by `.res` | written for this repository |
| `gaps.lst` | its listing: continuation lines and `xx` for the reserved bytes | `ca65 -l gaps.lst -o gaps.o gaps.s` |
| `all-documented.s` | every documented NMOS opcode once, in opcode order, operands `$12` and `$3456`, branch offsets `$12`; `.org $C000` (#1018) | generated from `spec/binary/mos6502/instructions.yaml` |
| `all-documented.bin` | its 321 bytes, 151 instructions | `ca65 -o all-documented.o all-documented.s`, `ld65 -C sum8.cfg -o all-documented.bin all-documented.o` |
| `relax.items.json` | the relaxation case of the assembler (#1019): items in the feature's text form (`label: MNEMONIC operand`, `.org`, `.res`), with branches that stay short, become long, and become long only after another one did | written for this repository |
| `pb-compiler-matrix.txt` | the 151 (opcode, mnemonic, mode) pairs of `M6502Isa` in `Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76:PowerBasic.Compiler/Backend/Mos6502/Mos6502Isa.cs` (LGPL-3.0-or-later), a cross-check of the decoder's table | extracted from that file; no code is taken |

`ca65`, `ld65` and `da65` are those of cc65 2.18, the `cc65` key of `tooling/toolchains.lock`, built from the tag
`V2.18` of https://github.com/cc65/cc65 (source archive SHA-256
`d14a22fb87c7bcbecd8a83d5362d5d317b19c6ce2433421f2512f28293a6eaab`). The tests compare the loaders with
these files byte by byte; `Mos6502AssemblerOracleTests` assembles `sum8.s` and `gaps.s` again with the
pinned cc65 where it is installed.

SHA-256:

| File | SHA-256 |
| --- | --- |
| `sum8.bin` | `873a582db2eb6a226e8f588d1d2910dcb477c40771bcd0730b20efb74085b74c` |
| `sum8.prg` | `13fc4a890dba96ee7c28b972e7e09930f12455915228db0bdfc8659a8647a9f0` |
| `sum8.lst` | `7bca2ef32945bce561ee423538e4f8f04b77135ea0f1e66d94d95b774cc98d14` |
| `gaps.lst` | `1dfe2f8c8a81cc9955a484ba80f61e0ecfc135d28074a6b45839137b5c208c9b` |
| `all-documented.bin` | `0f83befee9d313a5fcb1eb72fae6ad63076fa461dfc1cae665a4ac66e85d208a` |
