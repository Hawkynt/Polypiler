# Third-party notices

## PB-Compiler — LGPL-3.0-or-later

Origin: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76
Licence: LGPL-3.0-or-later

Dead function elimination (O0381), dead global elimination (O0383) and their joint reachability analysis adapt the module sweep and
test cases of Hawkynt's PB-Compiler, commit
`0d73acbea185a2597357d53f7ce9acb44758ba76`:

- `PowerBasic.Compiler/Ir/Passes/GlobalDce.cs`
- `PowerBasic.Compiler.Tests/Ir/GlobalDceTests.cs`
- `docs/optimizations/O0022-dead-procedure-elimination.md`
- `docs/optimizations/O0201-inlined-procedure-purge.md`
- `docs/optimizations/O0054-ir-global-dce.md`

Source: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76

Copyright Hawkynt. Licensed under GNU Lesser General Public License version 3 or later;
see the repository's `LICENSE`. The conversion uses the structured tree IR and marks from
roots rather than deleting functions without users, which also removes unreachable cycles.
O0383 follows code and data references together, releases functions held only by dead initializers, and retains observable initialization. Type declarations remain intact.

## egg — MIT

Origin: https://github.com/egraphs-good/egg/tree/73975c9819efb4af2f3c6c1b44fa53f8c5742574
Licence: MIT

The e-graph of equality saturation (O0602, `Polypiler.Core.Optimize/Saturation/EGraph.cs`, `Patterns.cs`,
`Extraction.cs`) is a conversion of egg's design to C#: the union-find over class ids, hash-consing of
canonical e-nodes, rewrites applied in rounds with deferred rebuilding that restores congruence, the
backtracking e-matcher and the bottom-up extractor (Willsey, Nandi, Wang, Flatt, Tatlock, Panchekha,
"egg: Fast and Extensible Equality Saturation", POPL 2021). The conversion orders classes, nodes and
matches so that no result depends on hashing, and counts work in nodes rather than time (ADR 0304).

Copyright 2019 Max Willsey

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
