# ADR 0015 — The IR is a family of logical levels sharing one semantic specification

Area: foundation

**Status:** accepted · **Date:** 2026-12-11 · **Issue:** [#2204](https://github.com/Hawkynt/Polypiler/issues/2204) · **Supersedes in part:** [ADR 0009](0009-structured-tree-ir.md) (decisions 1 and 4) · **Index:** [decision records](README.md)

**Decides:** [PRD §4.2](../prd/02-core-architecture.md#s4-2) "canonical semantic IR architecture" as a set of levels, which of them are stored forms, and how a module moves between them. Builds on [ADR 0002](0002-numeric-contracts.md) (numeric contracts), [ADR 0012](0012-ir-effect-model.md) (effects) and [ADR 0014](0014-compatibility-contract.md) (the compatibility contract). Background: [IR and analysis contracts](../architecture/IR.md), [compilation pipeline](../architecture/PIPELINE.md), [MachineIR](../architecture/MACHINE-IR.md). Epic: [#2203](https://github.com/Hawkynt/Polypiler/issues/2203).

## Context

[ADR 0009](0009-structured-tree-ir.md) made the structured typed tree of `Polypiler.Core.IR` the only
storage form of the IR and allowed SSA only as a view an analysis derives, uses and throws away
(decisions 1 and 4). That holds for the structured source languages, and it is what every frontend,
pass and backend on `main` is written against. It does not hold for the inputs and passes the backlog
now plans:

- **Unstructured inputs are structured at import, three times over.** The MSIL lifter (`MethodLifter`,
  phase 3), the JVM lifter (`JvmControlFlowStructurer`) and the Batch frontend (`BatchFrontend.Flow`)
  each carry a structurer of their own, and Batch refuses irreducible `GOTO` flow outright. The
  machine lifters (#938, #1020, #1041, #1049, #1054) would add one structurer per ISA. Structuring at
  import adds state variables and duplicated blocks before any analysis has seen the data flow.
- **The passes of PRD §4.8 are formulated on SSA over a CFG.** Global value numbering (O0004, #158),
  sparse conditional constant propagation over large functions, dead-store elimination, load
  forwarding, code motion and the loop transformations of #2242 need SSA values, dominators and loop
  nests that persist from pass to pass. A view rebuilt by every pass is the cost decision 4 tried to
  avoid, paid once per pass instead of once.
- **No SSA view exists on `main`.** Decision 4 permits one, but no analysis builds it: O0003
  propagates constants along the tree and `TreeDataflow` walks the tree. MachineIR *is* a CFG
  (blocks, `Jump`, `Branch`, `IndirectJump`) with block-local single assignment, but keeps registers as
  storage ("No SSA in MachineIR, by decision" in [MachineIR](../architecture/MACHINE-IR.md)), and no pass between
  import and emission sees it.

PRD §4.2 already lists the layers a module passes through. ADR 0009 turned them into legality sets of
the one tree. The question here is which levels exist as stored forms, which stay legality sets, and
how they avoid becoming separate object models with separate meanings.

## Options

- **A — Keep ADR 0009 as it is.** The tree stays the only form; every pass that wants SSA derives it.
  Cheapest now. Leaves the three import-time structurers in place, forces machine lifting through
  early structuring, and makes each SSA pass pay for construction and destruction on every run.
- **B — Derived SSA views only, shared.** A cached SSA view per function, invalidated on every tree
  rewrite. Saves the repeated construction, but a pass still cannot *transform* in SSA: every rewrite
  goes back to the tree, so code motion and loop transformations have to express their result as a
  tree edit and irreducible control flow still cannot exist anywhere.
- **C — A persistent data-flow IR (DIR) beside the tree.** The tree stays the semantic IR every
  frontend and backend uses. A second stored form, SSA values in blocks with arbitrary control flow,
  is entered by a verified conversion where a pass or an input needs it and left by structuring. Both
  forms share one type system, one operation vocabulary and one effect model.
- **D — Replace the tree by SSA.** What ADR 0001 planned. Every frontend, pass, the verifier, the
  interpreter, the binary format and every backend would be rewritten, and every backend would gain
  structuring and SSA destruction, for languages that are structured on both ends.

## Decision

**Option C.** The IR is a family of logical levels that share one semantic specification. Two of them
are stored forms of the semantic IR (the tree and DIR), one is the existing machine form, and the rest
are legality sets over those forms.

### 1. The levels

| Level | Name | Kind | What it is |
| --- | --- | --- | --- |
| SIR | Semantic IR | stored form | The structured typed tree of `Polypiler.Core.IR`, as on `main` today. Every frontend produces it, every backend consumes it, the verifier and `IrInterpreter` are its oracle. |
| BIR | Behaviour IR | legality set over DIR | What a lifter can state before anything is recovered: arbitrary control flow, indirect transfers with unresolved targets, flags and registers as values, explicit undefined values, machine operations. It is DIR with those constructs admitted; the record of [#2205](https://github.com/Hawkynt/Polypiler/issues/2205) confirms one object model or two from measurements, and the lifting side is specified by [#2221](https://github.com/Hawkynt/Polypiler/issues/2221). |
| DIR | Data-flow IR | stored form | SSA values in basic blocks with block parameters, terminators and indirect transfers; dominance, use-def chains, later memory versions ([#2213](https://github.com/Hawkynt/Polypiler/issues/2213)). The home of GVN, SCCP, dead stores, load forwarding, code motion and loop transformations. |
| AIR | Algorithm IR | legality set over SIR and DIR | The algorithmic operations: today's `IrIntrinsicOp` operations and the recognitions that produce them. A set of operations a form may contain, not a form of its own. |
| TIR | Target IR | legality set over SIR and DIR | The target's execution decisions — representation, invocation, allocation, parallelism — as [#2236](https://github.com/Hawkynt/Polypiler/issues/2236) specifies them; legalization and the capability tables check it per profile. |
| MIR | MachineIR | stored form | `Polypiler.Core.MachineSemantics`, unchanged: registers, flags and machine memory for decoders, lifters, assemblers and machine oracles. |

A *stored form* is a set of node types a module or function can be held in, passed between passes
and serialized as. A *legality set* is a promise about which operations a stored form contains, checked
where it matters (ADR 0009 decision 5), never a dialect or a tag that changes meaning.

### 2. One semantic specification

Every level uses the same meaning for the same thing:

- **types** are `IrType` (with the logical tags of [ADR 0011](0011-logical-type-tags.md)); MachineIR
  keeps its machine types and maps them to `IrType` when it is raised;
- **operations** are the vocabulary of `IrOperators`, `IrBinaryOp`, `IrUnaryOp` and `IrIntrinsicOp`,
  conversions, calls, loads and stores and the host operations of [ADR 0010](0010-ir-host-layer.md);
  a DIR instruction named `add.i32` means exactly the tree's `IrBinaryOp.Add` on `i32`;
- **effects** are the vocabulary of [ADR 0012](0012-ir-effect-model.md) — places, resources, volatile
  access and ordering;
- **contracts** are those of [ADR 0002](0002-numeric-contracts.md) (overflow, shift, division,
  rounding) and [ADR 0014](0014-compatibility-contract.md) (which observable behaviour a translation keeps).

A level adds **structure** — blocks, block parameters, dominance, memory versions — and never a second
meaning of an operation. An operation that needs a meaning the vocabulary lacks is added to the
vocabulary, for every level at once, by the issue that needs it.

### 3. What of ADR 0009 is superseded

| ADR 0009 decision | Now |
| --- | --- |
| 1 — the tree is the only storage form; no SSA, block or phi | **Superseded.** The tree is the storage form of SIR; DIR is a second storage form; MachineIR stays the machine form. |
| 2 — effects are per-function summaries | **Stays**, and DIR uses the same summaries. Finer per-operation dependencies come with memory versions in [#2213](https://github.com/Hawkynt/Polypiler/issues/2213), as an extension, not a replacement. |
| 3 — facts keyed by tree node or program point | **Stays**, extended: on DIR, facts are keyed by value or by block. The key and the mapping back to tree nodes are decided by [#2205](https://github.com/Hawkynt/Polypiler/issues/2205). |
| 4 — SSA only as a derived view | **Superseded.** SSA is a stored form (DIR). A derived view stays allowed where a single analysis wants one. |
| 5 — stages are legality sets, not dialects | **Stays**, and BIR, AIR and TIR are such sets. |
| 6 — `IrModuleFormat` is the serialized form | **Stays**, extended: DIR is serialized in the same versioned format ([#2206](https://github.com/Hawkynt/Polypiler/issues/2206)). |

ADR 0009 keeps its text as history; its header and index row point here.

### 4. Conversions

- **SIR → DIR** is SSA construction from the structured tree ([#2208](https://github.com/Hawkynt/Polypiler/issues/2208)).
- **DIR → SIR** is structuring ([#2209](https://github.com/Hawkynt/Polypiler/issues/2209)): reducible
  regions become loops and conditionals; an irreducible region becomes a dispatch loop over a block
  variable, which is always possible and keeps behaviour, so structuring never fails.
- **MIR → DIR** is the lifter of [#2222](https://github.com/Hawkynt/Polypiler/issues/2222): registers and flags become SSA values
  (BIR), and recovery raises the function from there.
- **Every conversion is verified** by the round trip of [#2210](https://github.com/Hawkynt/Polypiler/issues/2210): tree → DIR → tree keeps the
  interpreter results and the toolchain outputs of every prototype fixture on every backend.

Frontends and backends keep the tree. DIR is entered and left inside the pipeline, by the stage of
[#2212](https://github.com/Hawkynt/Polypiler/issues/2212), for the functions a DIR pass asks for. A function no DIR pass asks for never leaves the tree.

### 5. Where DIR lives

A new project, `Polypiler.Core.DataFlow`, holds DIR, its verifier ([#130](https://github.com/Hawkynt/Polypiler/issues/130)), interpreter and conversions.
Its row in `tooling/ci/module-rules.yaml`, added by [#2206](https://github.com/Hawkynt/Polypiler/issues/2206), lets it reference `Polypiler.Core.IR`
only; `Polypiler.Core.Optimize` and `Polypiler.Core.Recovery` may reference it. It references no
backend, frontend or optimizer, so the shared specification above cannot be bent by a consumer.

## What changes for the backlog

- The issues of [#2203](https://github.com/Hawkynt/Polypiler/issues/2203) build DIR in this order: representation ([#2205](https://github.com/Hawkynt/Polypiler/issues/2205)), core ([#2206](https://github.com/Hawkynt/Polypiler/issues/2206)),
  verifier ([#130](https://github.com/Hawkynt/Polypiler/issues/130)), interpreter ([#2207](https://github.com/Hawkynt/Polypiler/issues/2207)), construction and structuring ([#2208](https://github.com/Hawkynt/Polypiler/issues/2208), [#2209](https://github.com/Hawkynt/Polypiler/issues/2209)), the round
  trip ([#2210](https://github.com/Hawkynt/Polypiler/issues/2210)), analyses ([#2211](https://github.com/Hawkynt/Polypiler/issues/2211)) and the pipeline stage ([#2212](https://github.com/Hawkynt/Polypiler/issues/2212)).
- ADR 0009's instruction to close issues whose deliverable is SSA storage, blocks or phis no longer
  applies to DIR; an issue of that kind is re-scoped to DIR instead of closed.
- Machine and bytecode lifters may deliver DIR (BIR) instead of a tree; the import-time structurers
  of MSIL, JVM and Batch can move onto the structuring of #2209 once it lands, each by an issue of its
  own.
- Backends that planned "structured code with phi elimination" keep printing the tree: DIR is
  structured before they run.
- Nothing in this record is implemented by it. Until #2206 lands, the tree is the only form on `main`.

## Rejected options

- **A** leaves the backlog's SSA passes and the machine lifters without a form to work in, and keeps
  structuring at import, where it distorts lifted code before any analysis sees it.
- **B** removes the repeated construction but not the restriction that matters: no transformation
  can be expressed in SSA, and irreducible control flow still has nowhere to live.
- **D** rebuilds the foundation every working path rests on — frontends, verifier, interpreter,
  serializer, every backend — for languages that are structured on both ends, and moves structuring
  in front of every backend. Option C gives the SSA passes and the lifters their form and keeps all of
  that intact.
