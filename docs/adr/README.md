# Architecture decision records

A decision record states one decision, the options weighed, the evidence and what follows for the
issues that build on it. The [PRD](../PRD.md) stays normative; a record settles what the PRD leaves
open and is cited by the issues that implement it.

A record is `docs/adr/<nnnn>-<slug>.md`: a four-digit number and a lower-case hyphenated slug. The
line after its title is `Area: <area>`. Numbers are allocated in blocks per area — 0001–0029 is the
foundation block, the catalog block starts at 0030, optimization and legalization take 0300–0399, recognition and recovery 0400–0499, the languages block spans 1000–2999 — and are never reused; a superseded record keeps
its number and names its successor: a record whose header says `Supersedes: ADR <n>` or `Supersedes in part: ADR <n>` needs row <n> of this index to say `superseded by` or `superseded in part by` it. The pull request that adds a record adds its row here, which is how a number is claimed.
Probe programs and recorded output a record measured live under `docs/adr/evidence/<nnnn>/`; every folder there is named after a record that exists, and no file lies outside such a folder.

| Number | Title | Status | Issue |
| --- | --- | --- | --- |
| [0001](0001-ir-stage-invariants.md) | IR stage invariants | superseded in part by [0009](0009-structured-tree-ir.md) | [#19](https://github.com/Hawkynt/Polypiler/issues/19) |
| [0002](0002-numeric-contracts.md) | Numeric contracts: integer overflow, shift, division and rounding | accepted | [#21](https://github.com/Hawkynt/Polypiler/issues/21) |
| [0003](0003-diagnostics-and-exit-codes.md) | Diagnostics registry, renderings and exit codes | accepted | [#17](https://github.com/Hawkynt/Polypiler/issues/17) |
| [0004](0004-cli-design.md) | Command-line grammar, option naming and output conventions | accepted | [#16](https://github.com/Hawkynt/Polypiler/issues/16) |
| [0005](0005-floating-point-tolerance.md) | Floating-point tolerance policy | accepted | [#18](https://github.com/Hawkynt/Polypiler/issues/18) |
| [0006](0006-performance-budgets.md) | Performance budgets | accepted | [#22](https://github.com/Hawkynt/Polypiler/issues/22) |
| [0007](0007-javascript-native-calls.md) | Native calls in JavaScript through a user-supplied binding | accepted | [#1332](https://github.com/Hawkynt/Polypiler/issues/1332) |
| [0008](0008-rust-trap-policy.md) | Traps in generated Rust: a trap policy of panics or error values | accepted | [#1392](https://github.com/Hawkynt/Polypiler/issues/1392) |
| [0009](0009-structured-tree-ir.md) | The structured typed tree IR is the IR | superseded in part by [0015](0015-ir-levels.md) | — |
| [0010](0010-ir-host-layer.md) | The IR host layer: the process and its files as intrinsics with a capability per target profile | accepted | [#1739](https://github.com/Hawkynt/Polypiler/issues/1739) |
| [0011](0011-logical-type-tags.md) | Logical types survive lowering as a tag on the IR type | accepted | [#1996](https://github.com/Hawkynt/Polypiler/issues/1996) |
| [0012](0012-ir-effect-model.md) | The effect model of the IR: places, resources, volatile access and ordering | proposed | [#1995](https://github.com/Hawkynt/Polypiler/issues/1995) |
| [0013](0013-storage-references.md) | References to storage: by-reference parameters and reference locals, never values | accepted | [#1997](https://github.com/Hawkynt/Polypiler/issues/1997) |
| [0014](0014-compatibility-contract.md) | The compatibility contract: which observable behaviour a translation keeps | accepted | [#1999](https://github.com/Hawkynt/Polypiler/issues/1999) |
| [0015](0015-ir-levels.md) | The IR is a family of logical levels sharing one semantic specification | accepted | [#2204](https://github.com/Hawkynt/Polypiler/issues/2204) |
| [0016](0016-effect-dependencies.md) | Effect dependencies per operation: region, offset range, size, alignment, fault and order | accepted | [#2214](https://github.com/Hawkynt/Polypiler/issues/2214) |
| [0030](0030-cipher-source-licence.md) | Cipher source licence and its lowest pin | accepted | [#588](https://github.com/Hawkynt/Polypiler/issues/588) |
| [0032](0032-ncnn-provider-abi.md) | The NCNN provider ABI: our own C shim over ncnn's public C++ API, ncnn static inside, the shim dynamic to the crate | accepted | [#284](https://github.com/Hawkynt/Polypiler/issues/284) |
| [0033](0033-ncnn-licence-clearance.md) | Licence clearance for the NCNN provider, the RIFE and IFRNet weights and the sample frames | proposed | [#285](https://github.com/Hawkynt/Polypiler/issues/285) |
| [0061](0061-65c816-routine-oracle.md) | The routine-level oracle of the 65C816: the m65c816 core behind a driver process | accepted | [#1037](https://github.com/Hawkynt/Polypiler/issues/1037) |
| [0062](0062-z80-8080-routine-oracle.md) | The routine-level oracle of the Z80 and the Intel 8080: kosarev's `z80` package behind a driver process | accepted | [#1057](https://github.com/Hawkynt/Polypiler/issues/1057) |
| [0100](0100-dir-representation.md) | DIR is block parameters in a mutable arena, one object model with BIR | accepted | [#2205](https://github.com/Hawkynt/Polypiler/issues/2205) |
| [0200](0200-fact-confidence.md) | Fact confidence: Guarded and Observed, each scoped to where it holds | accepted | [#2219](https://github.com/Hawkynt/Polypiler/issues/2219) |
| [0201](0201-dir-memory-dependencies.md) | Memory dependencies on DIR are MemorySSA over effect partitions, built on demand | accepted | [#2215](https://github.com/Hawkynt/Polypiler/issues/2215) |
| [0300](0300-static-types-first.md) | Static types first, dynamic last: one inference framework, semantics tables per language, `object` plus helpers before `dynamic` | accepted | [#1577](https://github.com/Hawkynt/Polypiler/issues/1577) |
| [0301](0301-runtime-synthesis.md) | Runtime synthesis in the middle end: backends declare primitives, representations, costs and conventions | accepted | [#2231](https://github.com/Hawkynt/Polypiler/issues/2231) |
| [0302](0302-capability-levels.md) | Six capability levels: representable, native, legalizable, profitable, feasible, observable | accepted | [#2198](https://github.com/Hawkynt/Polypiler/issues/2198) |
| [0303](0303-batch-runtime-primitives.md) | The DOS Batch runtime: nibble table lookups are its primitives, its integer arithmetic comes from a limb library generic in the limb width | accepted | [#2232](https://github.com/Hawkynt/Polypiler/issues/2232) |
| [0304](0304-equality-saturation.md) | Equality saturation: an egg-style e-graph per pure region, the recognizers as its appliers, extraction by the profile's cost | accepted | [#2228](https://github.com/Hawkynt/Polypiler/issues/2228) |
| [0400](0400-recognition-and-selection.md) | Recognition never asks the target; legalization selects the implementation | accepted | [#2193](https://github.com/Hawkynt/Polypiler/issues/2193) |
| [0500](0500-instruction-descriptions.md) | One instruction description per ISA drives decoding, encoding and semantics | accepted | [#2225](https://github.com/Hawkynt/Polypiler/issues/2225) |
| [0601](0601-interop-i3-priorities.md) | I3 interop priorities from the pinned corpus: callbacks, then run-time loading; varargs, x87 and Automation types deferred; COM not planned, its oracle an in-process server under Wine | accepted | [#643](https://github.com/Hawkynt/Polypiler/issues/643) |
| [1000](1000-grammar-described-frontends.md) | Grammar-described frontends: our own PEG generator, overlays per dialect, hand lexers as token sources | accepted | [#1578](https://github.com/Hawkynt/Polypiler/issues/1578) |
| [1001](1001-lr-engine.md) | An LR engine beside the PEG generator: LR where an operator-precedence grammar meets a stateful lexer, committed PEG elsewhere | accepted | [#1676](https://github.com/Hawkynt/Polypiler/issues/1676) |
| [1002](1002-source-language-runtime-preludes.md) | Source-language runtime preludes: a platform class no host operation reproduces is ported in the source language, kept in the frontend's resources and loaded on demand | proposed | [#3512](https://github.com/Hawkynt/Polypiler/issues/3512) |
| [2600](2600-classic-visual-basic-oracle.md) | The oracle of classic Visual Basic: LibreOffice Basic in VBA mode | accepted | [#1097](https://github.com/Hawkynt/Polypiler/issues/1097) |

Related: [documentation index](../README.md) · [IR and analysis contracts](../architecture/IR.md) · [compilation pipeline](../architecture/PIPELINE.md).
