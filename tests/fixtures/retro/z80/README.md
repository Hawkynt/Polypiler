# Z80 decoder fixtures

The fixtures of the Z80 decoder (#1052, `tests/features/retro/isa-z80-decode.feature`,
`Polypiler.Tests.Acceptance/Retro/Z80DisassemblerOracleTests.cs`).

| File | What it is |
| --- | --- |
| `all-documented.asm` | Every documented row of `spec/binary/z80/instructions.yaml` once, in table order, with `n = $12`, `nn = $3456`, `d = $05` and a relative offset of `$12` (written `ASMPC+20`). `LD ($3456),HL` and `LD HL,($3456)` in their `ED 63`/`ED 6B` forms are `defb` lines, because the assembler picks the shorter `22`/`2A`. |
| `all-documented.bin` | The 1424 bytes `z88dk-z80asm -mz80 -b all-documented.asm` writes for it at `$8000`: 698 instructions, SHA-256 `a4c660a57cfcf13baeb4845f44ef72bec8e506d5a2cc5bf98b29767507638335`. |

z88dk is pinned in `tooling/toolchains.lock` (key `z88dk`, release v2.5, z80asm build
`26997-37960a1a59-20261111`); the BASIC layer builds `z88dk-z80asm` and `z88dk-dis` from its source archive.
To regenerate the binary, with both on `PATH`:

```bash
cd tests/fixtures/retro/z80 && z88dk-z80asm -mz80 -b all-documented.asm && rm all-documented.o
```

`z88dk-dis -mz80 -o 0x8000 all-documented.bin` prints the same 698 instructions the decoder gives; it leaves
out the `A,` of 8-bit `ADD`, `ADC` and `SBC`, which Zilog's UM0080 and the decoder write.
