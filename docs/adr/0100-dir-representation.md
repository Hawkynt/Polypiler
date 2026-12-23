# ADR 0100 — DIR is block parameters in a mutable arena, one object model with BIR

Area: ir

**Status:** accepted · **Date:** 2026-12-11 · **Issue:** [#2205](https://github.com/Hawkynt/Polypiler/issues/2205) · **Builds on:** [ADR 0015](0015-ir-levels.md) · **Evidence:** [measurements](evidence/0100/README.md) · **Index:** [decision records](README.md)

**Decides:** how the data-flow IR (DIR) of [ADR 0015](0015-ir-levels.md) represents values, blocks and identity, which public surface [#2206](https://github.com/Hawkynt/Polypiler/issues/2206) builds, and what its verifier [#130](https://github.com/Hawkynt/Polypiler/issues/130) checks. Epic: [#2203](https://github.com/Hawkynt/Polypiler/issues/2203).

## Question

ADR 0015 decides that DIR exists beside the tree. Before the core of #2206 is written, four
questions about its shape need an answer, because every later issue (verifier, interpreter,
conversions, analyses, passes, the machine lifter) is written against it:

1. **Block parameters or phi nodes** for values that merge at a join.
2. **A mutable arena** (Cranelift's `DataFlowGraph`: values are indices, rewrites in place) **or
   immutable records** like the tree (rewrites build new records).
3. **One object model for BIR and DIR, or two** — BIR being what a lifter states before recovery
   (machine operations, flags, indirect transfers, undefined values).
4. **How facts are keyed** and mapped back to tree nodes.

## Options

1. **Block parameters, mutable arena** (Cranelift): values and blocks are indices into per-function
   tables, a replaced value becomes an alias resolved on read, rewrites change the tables in place.
2. **Phis, immutable records** (like the tree): structural sharing, but a phi must stay at the head
   of its block in predecessor order, and every rewrite rebuilds the records on the path to it.
3. **Block parameters, immutable records with an index side table**: a tree-like API with arena-like
   identity; built through a builder and frozen, every rewrite after that makes new records and new
   side tables.
4. For BIR: **(a)** the same model as DIR with machine operations allowed, or **(b)** MachineIR
   raised in place to SSA.

## Evidence

A throw-away prototype of options 1 and 3, on the unmerged branch `2205-dir-prototype`
(`prototypes/DirSpike`), shares everything but the storage: one interface (`IDirForm`), one SSA
construction (Braun et al., "Simple and Efficient Construction of SSA Form", CC 2013, with block
parameters in place of phis and trivial-parameter removal), one constant propagation and one
rewrite-heavy canonicalisation. Operations are evaluated by `IrInterpreter` itself, as tree nodes
over constants, so no arithmetic is written twice. Measured on the 20 largest prototype fixtures by
expression nodes, and the smallest (`interop/Missing.cs`, no function: the empty boundary), 10 runs
each, medians, on a shared machine (load average about 48); the full table, per fixture, is
[evidence/0100/measurements.md](evidence/0100/measurements.md). An earlier run of the same harness at load
average 33 gave the ratios 3.4, 1.8 and 2.2 for the three timings: absolute times move with the load,
the ratios hardly.

| | Option 1 (arena) | Option 3 (records) | Ratio 3 : 1 |
| --- | ---: | ---: | ---: |
| Construction, µs (sum of medians) | 25 606 | 101 667 | 4.0 |
| Constant propagation, µs | 6 054 | 11 870 | 2.0 |
| Canonicalisation of 882 operations, µs | 1 389 | 2 920 | 2.1 |
| Allocated during construction, KB | 3 609 | 10 194 | 2.8 |
| Retained after construction and propagation, KB | 1 648 | 4 483 | 2.7 |
| Lines of the form (non-blank) | 126 | 154, plus the arena it is built through | — |

- **Correctness of both prototypes.** On every converted function both options print the same DIR
  text after construction and after propagation (21 of 21 fixtures). On the 628 scalar functions
  without opaque operations, 5 024 seeded argument vectors give the same result or trap in the DIR
  interpreter as in `IrInterpreter`, before and after propagation, in both options.
- **Coverage of the conversion.** 1 098 of 1 205 functions of the 20 fixtures convert; the rest
  contain constructs the prototype left out on purpose and #2208 decides: lambdas (40), `try` (19),
  `foreach` over sequences and collections (33), `using` (9) and an increment of a place that is no
  variable (6).
- **Where the cost of option 3 comes from.** Freezing copies every instruction into a record and
  builds three side tables (types, users, predecessors); every rewrite after that copies the block
  record it touches and replaces it in a persistent list. Its allocation during rewrites is the same
  as the arena's, but its time is about twice as long, and that is with the cheapest rewrite there
  is (one instruction in place). Option 2 would pay the same and also keep phis in predecessor order.

### Round trip with the structurer of #2209

The structurer reads a DIR function and builds a tree; it never rewrites DIR. Reading is the same
in both representations. What differs is the bookkeeping around it: a Relooper-style structurer
(Binaryen's `Relooper.cpp`) keeps sets of blocks, entry sets and a label per block, and SSA
destruction keeps one copy sequence per edge. With block and value indices these are arrays and bit
sets indexed by number; with records they are dictionaries keyed by record identity, which the
records do not have (two equal records are the same value), so option 3 needs the index side table
anyway. Block parameters make SSA destruction a parallel copy on the edge that carries the
arguments, with no phi-to-predecessor mapping and no special case for a predecessor reaching the
same block twice (a switch with two labels for one section) — each edge carries its own arguments.
Option 1 is therefore no harder to structure than option 3, and simpler than phis.

## Decision

**Option 1 for DIR, option 4(a) for BIR.**

1. **Block parameters, not phis.** A block declares typed parameters; every edge — of `Jump`, each
   side of `Branch`, each case of `Switch` — passes exactly one argument per parameter. The entry
   block's parameters are the function's parameters. There are no phis.
2. **A mutable arena per function.** `DirFunction` owns the tables of values, instructions and
   blocks. `DirValue` and `DirBlock` are handles: a number within their function, typed by `IrType`
   for a value. A pass rewrites in place: `ReplaceUses(value, replacement)` records an alias that
   every read resolves; removing a block parameter removes its argument from every incoming edge;
   instruction and terminator changes keep the predecessor lists. `DirFunction.Clone()` copies the
   tables, so a pass manager can keep a snapshot for comparison or rollback (the preserved-analysis
   check of `VerifyPreserved`, a stage over its budget) at the cost of one copy.
3. **Constants are values of the function, not instructions in a block.** A constant is usable in
   every block, needs no dominance, and is written inline in the text form (`jump loop(0, 0)`). The
   prototype's propagation depends on this: replacing a parameter by a constant that arrives on every
   edge would otherwise have to place a new instruction at the head of the block.
4. **One object model for BIR and DIR.** BIR is DIR whose instructions may also be machine
   operations (an operation family over root registers and flags as SSA values, with its MachineIR
   effect), whose `IndirectJump` may have unresolved targets and whose values may be `undef`
   ([#2221](https://github.com/Hawkynt/Polypiler/issues/2221)). Recovery replaces machine operations by tree operations in place. Option 4(b)
   would make MachineIR an SSA form, which [MachineIR](../architecture/MACHINE-IR.md) keeps out by decision, and would
   need a second verifier, interpreter and set of analyses.
5. **Facts are keyed by value or block handle.** An analysis stores its result in an array or
   dictionary indexed by `DirValue` or `DirBlock` of one function. A value replaced by an alias drops
   its facts, as a tree node a pass replaced does. The conversion from the tree (#2208) records an
   origin per value and per instruction — the tree expression or statement and its source location —
   so a fact can be reported against, and mapped back to, the tree node it came from.

## Public surface of #2206 and #130

- **#2206** keeps its names (`DirFunction`, `DirBlock`, `DirValue`, `DirInstruction`, the terminators
  `Jump`, `Branch`, `Switch`, `IndirectJump`, `Return`, `Trap`, `DirText`, the `IrModuleFormat` form)
  with three precisions from this record, written into the issue: `DirBlock` and `DirValue` are
  handles into the function's arena; constants are values of the function written inline in text;
  `DirFunction` has `ReplaceUses`, `RemoveParameter`, `Predecessors(block)` and `Clone()`.
- **#130** becomes the DIR verifier: operand and result types against the operation, every use
  dominated by its definition (constants exempt), argument count and types of every edge against the
  target's parameters, exactly one terminator per block, targets that exist, an entry block without
  predecessors whose parameters are the function's, call arity and types, return type; through a rule
  registry, with diagnostics in the `dataflow` block `PLY4100`–`PLY4199`. The tree keeps `IrVerifier`.

## Consequences

- No follow-up issue is needed beyond those of #2203: the arena, clone and alias resolution are
  #2206; origins are #2208; destruction by parallel copies is #2209; machine operations in DIR are
  #2221 and #2222.
- An implementation may convert Cranelift's `DataFlowGraph` layout (Apache-2.0 WITH LLVM-exception)
  with a `THIRD-PARTY-NOTICE.cranelift.txt`, as #2206 allows.

## Rejected options

- **Option 3** costs four times the construction time, 2.7 to 2.8 times the memory and twice the
  rewrite time of option 1, measured, for an API that looks like the tree's but needs the arena's index side
  table for identity anyway. The tree is immutable because its passes rebuild what they change; DIR
  exists for passes (GVN, code motion, loop transformations) that rewrite many values at once.
- **Option 2** adds the cost of option 3 to the bookkeeping of phis (position at the block head,
  operands in predecessor order, edges that reach a block twice) and makes SSA destruction need
  critical-edge splitting, which block parameters avoid.
- **Option 4(b)** — see decision 4.
