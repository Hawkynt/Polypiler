# Third-party notices

## PB-Compiler — LGPL-3.0-or-later

Origin: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76
Licence: LGPL-3.0-or-later

The 6502 assembler (`Assembly/Mos6502Assembler.cs`, `Assembly/BranchRelaxation.cs`) converts the label
resolution, the fixups, the encoding loop and the branch relaxation (inverse branch over `JMP`, layout repeated
until no branch changes) of Hawkynt's PB-Compiler, commit `0d73acbea185a2597357d53f7ce9acb44758ba76`:

- `PowerBasic.Compiler/Backend/Mos6502/Mos6502Assembler.cs`
- `PowerBasic.Compiler/Backend/Mos6502/Mos6502Isa.cs`

Source: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76

Copyright Hawkynt. Licensed under GNU Lesser General Public License version 3 or later; see the repository's
`LICENSE`. The conversion takes its opcodes from `spec/binary/mos6502/instructions.yaml` instead of the source's
table, works on named segments with fixups for labels whose address the linker decides, reports diagnostics instead
of throwing, and leaves out the source's redundant-load removal and uninitialised tail.
