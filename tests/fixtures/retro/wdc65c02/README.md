# 65C02 decoder fixtures

The three 65C02 variants of #1029: `spec/binary/synertek65c02`, `rockwell65c02` and `wdc65c02/instructions.yaml`.

| File | Content | Made by |
| --- | --- | --- |
| `all-defined.s` | every defined opcode once, operands `$12` and `$3456`, branch offsets `$12`; first the 178 of the base set in opcode order, then under `.ifdef BITS` the 32 bit instructions, then under `.ifdef WDC` `WAI` and `STP`; `.org $C000` | generated from the three tables |
| `all-defined.bin` | its 457 bytes, 212 instructions; the first 375 bytes are the base part, the first 455 the Rockwell part | `ca65 --cpu 65C02 -D BITS -D WDC -o all-defined.o all-defined.s`, `ld65 -C ../mos6502/sum8.cfg -o all-defined.bin all-defined.o` |

`ca65`, `ld65` and `da65` are those of cc65 2.18, the `cc65` key of `tooling/toolchains.lock`. That release
knows the base set as `--cpu 65SC02` and the Rockwell and WDC sets together as `--cpu 65C02` (`W65C02` came
later and is refused as an invalid CPU), so `Cmos65C02DisassemblerOracleTests` assembles the base part with
`65SC02` and the other two with `65C02` and the definitions; the bytes of `WAI` and `STP`, which cc65's
`65C02` also decodes, are told apart from the Rockwell part's reserved `NOP`s by the vectors of
`SingleStepTests/65x02` (`../singlestep.lock`).

SHA-256:

| File | SHA-256 |
| --- | --- |
| `all-defined.bin` | `0de381070c9c7c906f6f594cad11793728f40c43d3855f09a402a16e807cf1a8` |
