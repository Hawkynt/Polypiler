# Third-party notices

## PB-Compiler — LGPL-3.0-or-later

Origin: https://github.com/Hawkynt/PB-Compiler/tree/cbf08ef08ac1af2bd0664406ab1cd8afd7550480
Licence: LGPL-3.0-or-later

The post-dominator tree and the natural loops of DIR functions (#2211, `Analysis/PostDominatorTree.cs`,
`Analysis/LoopInfo.cs`) are converted from Hawkynt's PB-Compiler, commit
`cbf08ef08ac1af2bd0664406ab1cd8afd7550480`:

- `PowerBasic.Compiler/Ir/Analysis/IrPostDominators.cs`
- `PowerBasic.Compiler/Ir/Analysis/IrLoopAnalysis.cs`

Source: https://github.com/Hawkynt/PB-Compiler/tree/cbf08ef08ac1af2bd0664406ab1cd8afd7550480

Copyright Hawkynt. Licensed under GNU Lesser General Public License version 3 or later;
see the repository's `LICENSE`. The conversion works on the block numbers of a DIR function. It treats
an indirect jump whose targets are unknown as an exit, and it marks the cycles that no header dominates
as irreducible regions.
