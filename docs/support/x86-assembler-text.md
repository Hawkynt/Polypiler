---
name: x86 assembler text
table: formats
order: 345
dialect: NASM syntax with Intel operands: `.asm` sources and `nasm -l` listings
reads: partial
writes: planned
sources: x86-asm
targets:
---

# x86 assembler text

Parse only,
no assembly yet:
`polypiler translate file.asm --from x86-asm` reads the file with the parser generated from `asm-x86.pgram` ([grammars](../architecture/GRAMMARS.md)) and refuses to go further (`PLY3784`) until #912 assembles it.
The accepted subset is labels (local `.name` ones too),
`bits`,
`org`,
`section`,
`global`/`extern`,
`db`/`dw`/`dd`/`dq`,
`resb`–`resq`,
`equ`,
`times` and `align`;
the mnemonics of the decoder's group table with the SDM's alternate condition spellings;
the prefixes `rep`/`repe`/`repne`/`lock`;
general-purpose and segment registers by mode;
memory operands `size [ptr] [seg:base+index*scale+disp]` in their normal form,
`rel`;
NASM's operators and number spellings;
and backslash continuations.
A `.lst` listing is read by its line,
address and byte columns.
nasm 3.02 with `-Werror` agrees on every verdict and refusal line of the fixture corpus.
Refusals:
syntax `PLY3780`,
outside the subset (preprocessor,
`incbin`,
`struc`,
vector and FPU registers,
…) `PLY3781`,
unknown mnemonic `PLY3782`,
undefined or duplicate symbol `PLY3783`.
