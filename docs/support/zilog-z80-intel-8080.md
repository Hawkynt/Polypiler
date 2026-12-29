---
name: Zilog Z80 / Intel 8080
table: formats
order: 320
dialect: Z80 (NMOS, documented instruction set); Intel 8080 not yet
reads: partial
writes: planned
sources:
targets:
---

# Zilog Z80 / Intel 8080

Images load under a machine profile with a port map (built in:
`z80-bare`);
the 698 documented encodings of the unprefixed,
`CB`,
`ED`,
`DD`,
`FD`,
`DD CB` and `FD CB` tables decode to mnemonic and operands in Zilog syntax (`Z80Decoder`,
checked against `z88dk-z80asm` and `z88dk-dis`);
undocumented encodings (`SLL`,
`IXH`/`IXL`,
the `ED` gaps) and prefixes without effect are refused,
never decoded as `NOP`.
Instructions do not expand to MachineIR yet.
