# ADR 0301 — Runtime synthesis in the middle end: backends declare primitives, representations, costs and conventions

Area: legalization

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2231](https://github.com/Hawkynt/Polypiler/issues/2231), part of [#2230](https://github.com/Hawkynt/Polypiler/issues/2230) |
| Builds on | [BACKENDS.md](../architecture/BACKENDS.md#helpers-one-library-in-the-ir) (one helper library in the IR, representation helpers stay with their backend), [PRD §4.9](../prd/02-core-architecture.md#s4-9) and [§30.2](../prd/08-interop-and-language-semantics.md#s30-2) (demand-driven runtime closure) |

## Question

BACKENDS.md decides that a helper for an **operation** lives once in the IR library, and that a
helper which manipulates a target's own **representation** stays with its backend. It says nothing
about **features**: classes and dispatch, closures, exceptions, coroutines, garbage collection,
big integers, soft floating point, pointers and dynamic typing. Nor does it say what a backend must
provide when its target has almost no primitives (Batch, BASIC V2, an 8-bit CPU).

The gap shows in the largest backend runtime we have. The DOS Batch backend writes, as Batch text of
its own, 32- and 64-bit arithmetic, shifts, comparisons, bit counts, PEXT/PDEP, a heap allocator, a
string pool, maps, virtual and interface dispatch, delegates, struct and record equality, enum
helpers and exception state (`DosBatchEmitter.Tables.cs`, 2 410 lines; the table below lists them).
A 6502, Z80, 8086 or BASIC V2 backend would write the same algorithms again. Each backend becomes
its own compiler and runtime, a fix in one never reaches the others, and none of that code is seen
by the optimizer.

Where does a lowering belong, and what is the backend's side of the contract?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Every backend keeps its runtime | Today's state for features; the operation library stays as it is. | Every narrow target repeats every algorithm. Runtime code is text the passes never see: no inlining, folding or dead-code removal. The rejected path. |
| B. A shared runtime library, called by each backend at emission | The algorithms are written once, but each backend decides at emission which helper to splice in. | Less duplication, but the choice and the code still bypass the optimizer, and every backend implements the same feature analysis (what does this module need?). |
| C. Runtime synthesis in the middle end | Legalization asks, per required feature, whether the target has it natively, whether a proof removes it, or whether the shared runtime library synthesizes it as IR from the backend's primitives; only then is it emulated or refused. The backend only declares what it has. | The algorithms and the decision live once. Synthesized code is ordinary IR, so every pass applies to it. A backend shrinks to its representation, its primitives and its printer. Requires a declared primitive set per profile. |

## Decision

**C.** The middle end synthesizes the runtime a target lacks; a backend describes its target and
does not implement features.

### 1. The pipeline

Runtime synthesis is part of stage 7 (legalization, [pipeline](../architecture/PIPELINE.md)). It
runs on the optimized module, before the operation helpers are bound, and in this order:

```mermaid
flowchart LR
  M["Optimized module"] --> R["Required features<br/>RuntimeFeature set"]
  R --> D{"Per feature"}
  D -->|"profile has it"| N["native"]
  D -->|"a proof removes it"| E["eliminated"]
  D -->|"library over primitives"| S["synthesized"]
  D -->|"a fallback rung"| U["emulated"]
  D -->|"none of these"| X["refused"]
  N --> P["Specialize and DCE<br/>O0006, O0003, O0001, O0005,<br/>O0023, O0381, O0383"]
  E --> P
  S --> P
  U --> P
  P --> T["Minimal target runtime"]
```

1. **Required features.** `RuntimeSynthesis` computes the set of `RuntimeFeature`s the module uses:
   from its types (a class with virtual methods, an interface, a closure type, a 64-bit integer, a
   `bigint`, a float), its operations (allocation, a throw, a `yield`, a pointer access, a dynamic
   value) and the operations its library helpers call in turn.
2. **Per feature, the first outcome that applies:**
   - **native** — the profile computes it: the capability query
     ([#2200](https://github.com/Hawkynt/Polypiler/issues/2200)) answers *native* for the feature.
     C# keeps its classes, exceptions and garbage collector; the `cmd` profile of Batch keeps its
     32-bit `SET /A`.
   - **eliminated by proof** — an analysis shows that the feature is not observable in this module:
     escape analysis leaves no heap allocation; no `is`, `as`, type switch or reflection leaves no
     run-time type information; one implementation of an interface devirtualizes its calls; a
     generator consumed by one `foreach` fuses into a loop; a 64-bit value whose range fits 32 bits
     narrows. The proofs are passes of the optimizer — [O0340](../optimizations/O0340-stack-promotion.md)
     stack promotion, [O0021](../optimizations/O0021-scalarization.md) scalarization,
     [O0390](../optimizations/O0390-whole-program-devirtualization.md) devirtualization and their
     kin; this stage only reads their result. Elimination never removes identity, reflection-visible shape,
     finalizers or foreign layout when they are observable (PRD §30.2, OBJ-002).
   - **synthesized** — the shared runtime library has an implementation of the feature written in
     IR over operations the profile has natively; it is bound into the module as IR functions and
     types (`IrModule.Implementations`), exactly as the operation helpers are today.
   - **emulated** — a rung of the fallback ladder ([#2241](https://github.com/Hawkynt/Polypiler/issues/2241)):
     a byte-addressable virtual memory for pointers, an embedded interpreter for `eval`. The
     capability report and the manifest say so; an emulated feature never counts as recovered or
     natively compiled.
   - **refused** — none applies. The feature is reported with its capability diagnostic
     (`PLY2851` for the DOS profile, the backend's code elsewhere). **A synthesized feature keeps
     the source semantics exactly; a feature that cannot be synthesized exactly is refused, never
     approximated.**
3. **Specialize and remove.** The passes over the legalized module (O0006 inlining, O0003, O0001,
   O0005, O0023) specialize the bound functions to their call sites, and O0381/O0383 remove every
   function, table and global nothing reaches. What remains is the minimal runtime of this program
   (PRD §30.2, OBJ-003): a module that never compares a 64-bit value carries no 64-bit comparison.
4. Resource limits of the profile ([#2202](https://github.com/Hawkynt/Polypiler/issues/2202): line
   length, environment space, RAM, ROM, stack) are checked after this step as hard constraints. A
   runtime that does not fit is a refusal with the limit named, not a truncated output.

Where two synthesized implementations exist (a lookup table or a shift loop for a 32-bit multiply on
an 8-bit target), the cost profile chooses (`ICostModel`), within the limits.

### 2. The backend contract

A backend declares four things about each profile, and writes no feature logic:

| Declaration | What it states | Where it lives | Example (DOS Batch, `dos622`) |
| --- | --- | --- | --- |
| **Primitives** | the operations of the IR it computes natively, each with its operand and result types (`IBackendPrimitives`); the capability query answers from it | the backend's profile | byte operations computed by nibble tables, string concatenation, environment slots, `GOTO` to a computed label ([#2232](https://github.com/Hawkynt/Polypiler/issues/2232) fixes the set) |
| **Representations** | how a value of each IR type is stored and moved | the backend's profile; [#2236](https://github.com/Hawkynt/Polypiler/issues/2236) gives it its level | a 32-bit integer is eight hexadecimal digits in eight environment variables; a reference is a handle into the environment heap |
| **Costs** | the cost of each primitive and form | `spec/targets/<language>/<profile>/cost.yaml` ([targets](../architecture/TARGETS.md)) | a nibble-table lookup: a `SET` of the continuation, a `GOTO` and a `SET` of the result |
| **Output conventions** | line length, identifiers, labels, file layout, encoding | the backend's printer and checks | 127 characters per line, ASCII, CR LF, labels of eight significant characters |

**The BACKENDS.md rule stays.** Code that manipulates the target's own representation — the nibble
tables that implement a Batch byte primitive, the digit-slot copy of a value, the JavaScript
`DataView` behind a float's bits — stays with its backend, because no IR function can express it.
Everything above the representation — a carry chain over limbs, a division loop, a dispatch table
lookup, a closure record, an exception handler stack — is an algorithm and moves to the library.
The test for a helper is unchanged: *could it be written in IR over the primitives?* If yes, it
belongs to the library.

### 3. Synthesized lowerings are IR

A synthesized feature is a set of IR functions, types and constant tables. It passes the verifier,
the interpreter runs it, and every pass of the legalized module applies: inlining, constant
propagation and folding take a helper apart where its arguments are known, unrolling flattens a
fixed limb loop, dead-code removal drops what a call site does not use. The legalization of a
module is idempotent ([#2162](https://github.com/Hawkynt/Polypiler/issues/2162)), synthesis
included: a module already carrying its runtime is left as it is.

### 4. Where the library lives

The runtime library is `Polypiler.Core.IR/Helpers/Runtime/`, beside `Operations/`. It follows the
rules of the operation library: ordinary C# in the subset the C# frontend imports, one file per
feature family, an `SPDX-License-Identifier` header on the first line of each file, compiled into
the IR assembly so that every helper also runs as .NET and is tested against .NET, and imported into
the precomputed module the executable carries. A file converted from licence-compatible code names
its source in a notice beside it (AGENTS.md, rung 1). The distinction between the two folders is the
one this record draws: `Operations/` replaces an operation of the IR, `Runtime/` implements a
feature (a type with its operations, a calling or unwinding convention, an allocator).

`RuntimeFeature`, `RuntimeSynthesis` and `IBackendPrimitives` are the names the implementation
issues use; they live in `Polypiler.Core.Legalize` beside `LibraryLegalization` and `IntegerLibrary`.

### 5. The features and the order of migration

| Order | Feature | Synthesized form | Issue |
| --- | --- | --- | --- |
| 1 | integers wider than the widest native integer | limbs of the native width: 32-bit limbs today (O0075), 8-bit limbs for 8-bit targets and Batch | [#2233](https://github.com/Hawkynt/Polypiler/issues/2233), [#2234](https://github.com/Hawkynt/Polypiler/issues/2234) |
| 2 | virtual and interface dispatch | records with a type id; a dispatch table or a decision tree per call site | [#480](https://github.com/Hawkynt/Polypiler/issues/480) and the object-model issues |
| 3 | closures and delegates | a function id and an environment record; a dispatch function per signature | the object-model issues |
| 4 | exceptions | a tagged result or a handler stack, cleanup edges for `finally` and `using` | the object-model issues |
| 5 | heap allocation and collection | a generated allocator over the target's storage; reference counting or tracing per profile | to be filed from [#2236](https://github.com/Hawkynt/Polypiler/issues/2236) |
| 6 | strings, lists, maps | records over arrays with the IR's semantics (ordering, comparison, traps) | to be filed |
| 7 | coroutines, iterators, async | a state machine; a scheduler only where the source contract needs one | to be filed |
| 8 | arbitrary-precision integers, soft floating point | limbs; the portable floating-point implementations already in the library | to be filed |
| 9 | pointers, dynamic typing | a byte-addressable virtual memory (emulated rung); tagged values with guarded specialization | to be filed |

Integers come first because they are the foundation every other synthesized feature computes with on
a narrow target, and because the operation library already holds their 32-bit-limb form.

### Worked example: the DOS Batch runtime

Today the `dos622` profile skips legalization altogether (`TranslateCommand` hands the module to
`DosBatchEmitter` unlegalized) and the emitter writes every family below as Batch. Under this record
each family takes one outcome; [#2232](https://github.com/Hawkynt/Polypiler/issues/2232) measures
the primitive set and the limb width, [#2234](https://github.com/Hawkynt/Polypiler/issues/2234)
makes the first migration, and with it `dos622` joins the shared legalization path the `cmd` profile
already takes (`BatchEmitter.Legalize`).

| Family (helper labels in `DosBatchEmitter.Tables.cs`) | Outcome | Why |
| --- | --- | --- |
| nibble adder, crumb codec, bitwise, compare, shift, increment tables (`A`, `UH`, `PK`, `B`, `O`, `X`, `DC`, `KL`, `KR`, `IN`, `DN`) | stays in the backend | they **are** the primitives: the representation of a digit and its arithmetic |
| 32-bit add, subtract, negate, not, and/or/xor, compare (`PADD` … `PCMPU`) | synthesized | carry chains over limbs; one algorithm for every 8-bit target |
| 32-bit shifts and rotates, multiply, wide multiply, division (`PSHL` … `PSDIV`) | synthesized | shift-and-add and shift-and-subtract over limbs |
| 64-bit arithmetic, comparison, shifts (`PA64` … `PBIT64`) | synthesized | the same family at twice the limb count |
| population count, leading and trailing zeros, PEXT/PDEP (`PPCN`, `PCLZ`, `PCTZ`, `PPEX`, `PPDP`) | synthesized | bit loops or nibble tables chosen by cost |
| decimal printing (`PDEC`, `PDEC6`) | synthesized | division by ten over limbs; the digit output is a primitive |
| heap allocator and memory read/write (`PMAL`, `MR`, `MW`) | allocator synthesized; the cell access stays | the free-list logic is an algorithm; a cell is an environment variable named by an address, a representation |
| string pool (`GR`, `GQ`, `GW`, `PSTRW`, `PSTQ`, `PSTC`) | stays in the backend for now | strings are a representation of environment text (127-byte lines, no `%` or `<`); revisited with family 6 |
| lists and maps (`PLFND`, `PMFND`, `PMALC`, `PMREM`) | synthesized | search and slot management are algorithms over the allocator |
| virtual and interface dispatch, delegates (`EmitDynamicTrampolines`) | eliminated where devirtualized, else synthesized | a dispatch table is IR data; the computed `GOTO` it ends in is a primitive |
| type tests (`EmitIsaHelper`) | eliminated without `is`/`as`, else synthesized | a type id comparison |
| struct and record equality and copy, enum helpers | synthesized | field-by-field IR |
| exception state (`EmitSetTrapState`) | synthesized | a handler stack and tagged results |
| `float`, `double` | refused (`PLY2851`) | no exact synthesis is in the library for this profile yet; never approximated |
| the `cmd` profile's 32-bit arithmetic | native | `SET /A` |
| the `cmd` profile's 64-bit arithmetic and floats | synthesized | already: `IntegerLibrary` and `FloatLegalization` through `BatchEmitter.Legalize` |

## Consequences

- BACKENDS.md gains the section [Runtime synthesis](../architecture/BACKENDS.md#runtime-synthesis),
  which states the contract above; the rule for representation helpers is unchanged.
- [#2233](https://github.com/Hawkynt/Polypiler/issues/2233) and
  [#2234](https://github.com/Hawkynt/Polypiler/issues/2234) implement family 1; #480 implements the
  feature vocabulary and the lowering host for families 2 to 4 under this record instead of the SSA
  design it was planned for.
- A new backend for a narrow target implements its representation, its primitives and its printer.
  It does not implement a carry chain, a division or a dispatch table.
- The capability report states, per feature, which outcome a translation took; *emulated* is never
  reported as *native* or *synthesized* ([#2241](https://github.com/Hawkynt/Polypiler/issues/2241)).
- No code moves with this record.

## Rejected alternatives

- **A, every backend keeps its runtime:** keeps the duplication that motivated the record and keeps
  runtime code out of the optimizer's reach.
- **B, a library spliced in at emission:** saves the writing but not the analysis, and the spliced
  code is still invisible to inlining, folding and dead-code removal — the minimal runtime of
  OBJ-003 cannot be reached without the optimizer.
- **Approximating a feature the library cannot synthesize exactly** (a float as a fixed-point number,
  an exception as an exit): forbidden. Semantics are preserved or the feature is refused.
- **Moving representation helpers into the library:** the library would need to know how each target
  stores a value, which is the backend's declaration; BACKENDS.md keeps them where they are.
