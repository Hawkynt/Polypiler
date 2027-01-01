# ADR 0201 — Memory dependencies on DIR are MemorySSA over effect partitions, built on demand

Area: analysis

**Status:** accepted · **Date:** 2026-12-12 · **Issue:** [#2215](https://github.com/Hawkynt/Polypiler/issues/2215) · **Builds on:** [ADR 0012](0012-ir-effect-model.md), [ADR 0016](0016-effect-dependencies.md), [ADR 0100](0100-dir-representation.md) · **Evidence:** [measurements](evidence/0201/README.md) · **Index:** [decision records](README.md)

**Decides:** how DIR records which store a load sees and which observable event follows which. This is the
form that the dependence graph ([#2217](https://github.com/Hawkynt/Polypiler/issues/2217)), load forwarding,
dead-store elimination and the loop issues walk. It also decides what
[#86](https://github.com/Hawkynt/Polypiler/issues/86) builds. Epic: [#2213](https://github.com/Hawkynt/Polypiler/issues/2213).

## Question

Scalar SSA tells a use which definition it sees. Memory has no such chains until they are built. Should DIR
record memory dependencies as MemorySSA, or as resource versions threaded through effectful instructions?
MemorySSA is MemoryDef, MemoryUse and MemoryPhi over partitions of the ADR 0012 targets, built on demand.
Versions are one version value per resource, passed as block parameters. #86 planned MemorySSA for the old
SSA design. ADR 0016 decides what one operation touches (`IrAccess`) and which pairs conflict
(`IrAccess.Conflicts`). It leaves open how the conflicts of a whole function are stored.

## Options

1. **MemorySSA as a side structure** (LLVM `MemorySSA`, PB-Compiler `IrMemorySsa`). DIR instructions do
   not change. The analysis manager builds the structure and invalidates it.
2. **Versioned resources in DIR.** Every effectful instruction consumes a version per touched resource
   and produces a new one. Dependencies are explicit, and every rewrite must maintain them.
3. **Hybrid.** Versions only for ordered resources (console, device, process). MemorySSA for program
   memory.

## Evidence

Prototypes of options 1 and 3 are on the unmerged branch `2215-memory-dependencies-prototype`
(`prototypes/MemDepSpike`). They are built on the DIR arena prototype of ADR 0100. The construction of
option 2 is measured with them for comparison. All options share the following:

- **The accesses.** They come from `IrAccessQuery` of #2216: an instruction's own accesses, without its
  operands'. A variable of the function is an SSA value, not storage.
- **The control-flow graph.** It gives the dominators and the pruned iterated dominance frontier (Cytron
  et al.), where every option merges.
- **The conflict rule.** A definition clobbers an access when `IrAccess.Conflicts` gives `ReadAfterWrite`
  or `Order`.

The options are built as follows:

- **Option 1.** The targets of a function are joined into partitions where `IrResources.Overlaps` says
  they may overlap. An access that may touch anything belongs to every partition. One more partition
  holds every observable event of ADR 0016 §2 as a definition. On these partitions sit MemoryDef,
  MemoryUse and MemoryPhi. A walker after LLVM's finds the clobber, with a step limit of 100 and an
  answer cache. Removal hands a node's users its defining access, drops the cached answers that name
  the node and removes phis that became trivial.
- **Option 3.** A single version of the observable events is threaded through DIR. Program memory gets
  option 1 without the events partition. The version is one token, not one per resource: ADR 0016 §2
  orders any two observable events, a console line and a device store alike. Versions per resource
  would let them swap.
- **Option 2.** It is measured for construction only. It uses one version per partition and the event
  version. A load consumes a version and makes none.

The prototype has no second result. An instruction that makes a version therefore stands for it
itself; a production form would need a projection or multi-result instructions in DIR.

The measurements cover the 20 largest prototype fixtures by expression nodes and the smallest
(`interop/Missing.cs`, no function). They convert 1 098 of 1 205 functions; the rest use closures,
`try`, `foreach` or references, which the DIR prototype refuses. That is 695 memory instructions, 260
loads and 83 store definitions. Each fixture and option was run 10 times, and the medians are
reported. The load average was 3.4. The full table, per fixture, is in
[evidence/0201/measurements.md](evidence/0201/measurements.md).

| Sum over the 21 fixtures | Option 1 | Option 3 | Option 2 (construction) |
| --- | ---: | ---: | ---: |
| Build, µs | 3 178 | 3 501 | 3 488 |
| Allocated during build, KB | 2 278 | 2 693 | 2 125 |
| Memory form | 885 nodes, 39 phis | 537 nodes, 20 phis; 19 parameters, 38 edge arguments, 329 version operands | 39 parameters, 78 edge arguments, 846 version operands |
| All load clobber queries, µs | 786 | 757 | — |
| Removing a store, µs (83 removals) | 3.38 | 3.25 | 2.54 |
| Nodes touched per removal | 1.41 | 1.41 | 1.00 |
| Access query, shared, µs | 67 653 | 67 653 | 67 653 |
| Control-flow graph and dominators, shared, µs | 1 555 | 1 555 | 1 555 |

### Precision of ClobberingAccess

The alias fixtures of #82 do not exist yet: #82 is open. In their place stand two sets:

- every C# prototype fixture of arrays, pointers, views, references, collections and records;
- eleven functions written for the spike (`alias/AliasCases.cs` on the branch). They cover disjoint and
  equal constant offsets in one allocation, two allocations, two parameters that may alias, two element
  types, a global in between, loops, a branch, a console line in between, and a run of 14 stores the
  walk must pass.

The oracle is brute-force store reachability: on every path back from the load, the nearest instruction
that clobbers it, and the entry where no path has one. An answer is:

- **exact** when the definitions it stands for are the oracle's set (a phi stands for the union over its
  paths);
- **conservative** when it stands for more;
- **unsound** when it misses one.

| Set | Load accesses | Exact (walker) | Conservative | Unsound | Exact by the defining access alone |
| --- | ---: | ---: | ---: | ---: | ---: |
| All fixtures, option 1 | 299 | 299 | 0 | 0 | 293 |
| All fixtures, option 3 | 299 | 299 | 0 | 0 | 293 |
| Spike alias cases | 14 | 14 | 0 | 0 | 10 |

The walker loses nothing against the oracle. The step limit was never reached. The last column is the
answer a load gets without a walk: the nearest definition of its partition. Under option 2 this is the
version the load consumes. It is wrong for 6 of 299 accesses, and for 4 of the 14 spike cases: disjoint
offsets, distinct allocations, a long run of stores to other elements. Versions do not remove the need for
the walker.

The walker and the oracle use one conflict rule. "Exact" therefore means that MemorySSA keeps all of
#2216's precision. It says nothing about the precision of the alias rules themselves; that is #82's to
measure.

### Rewrite burden

A store-to-load forwarding pass over MemorySSA is 49 lines. It is the same code for options 1 and 3, since
no load is an event. It found must-aliases between the same array and index values, the same constants,
the same global, and the same object and field. On all fixtures it forwarded 19 of 247 loads, 11 of them
spike cases. Each forwarded load needs one update of the memory form, the removal of its MemoryUse, and no
version update. It had no disagreement with the oracle.

Under option 2 the same pass must also remove the load's version operands. Every pass that moves, clones
or creates an effectful instruction must route versions: inlining, loop rotation, unswitching and code
motion. Under option 1, such a pass tells the manager that MemorySSA is not preserved. Rebuilding the
memory form costs about 3 µs per function here: 3 178 µs for 1 098 functions.

## Decision

**Option 1: MemorySSA as a side structure of DIR, over effect partitions, built on demand by the analysis
manager.**

1. **No memory operands in DIR.** DIR instructions carry no version or token operands, and DIR blocks
   carry no memory parameters. ADR 0009 decision 2 (no effect tokens on the tree) holds for DIR too.
2. **Partitions are the ADR 0012 targets joined by overlap.** Two targets share a partition when
   `IrResources.Overlaps` says they may be the same storage, closed transitively. The following accesses
   belong to more than one partition:
   - An access that may touch anything (`IrAccess.Everything`, a call without summary) is a member of
     every partition, and a definition where it writes.
   - A write of the process, the exit barrier, is a definition of every resource partition.
   - An atomic access with an ordering is a definition of every program partition.
3. **One events partition.** Every observable event of ADR 0016 §2 is a MemoryDef of one more partition:
   volatile accesses, console accesses, and writes of files, the process and devices. The events of a
   function therefore form one chain, the trace that `DependenceKind.Order` keeps. An event that also
   touches storage is a member of that storage's partition too.
4. **Nodes.** Each partition has the following nodes:
   - one MemoryDef per instruction that writes it, or that is an event (in the events partition);
   - a MemoryUse for each instruction that only reads it;
   - MemoryPhis at the iterated dominance frontier of its definitions, pruned by liveness;
   - one LiveOnEntry node.

   Nodes are keyed by the DIR instruction handle (ADR 0100 decision 5). The function's DIR is not
   changed.
5. **`ClobberingAccess(use, access)`** walks up from the defining access. It stops at the first
   MemoryDef that clobbers the access: `IrAccess.Conflicts` gives `ReadAfterWrite` or `Order`. At a
   MemoryPhi it returns the common answer of all incoming paths, or the phi where they differ. A path
   that only returns to a phi on the walk adds nothing. The walk has a step limit of 100, after LLVM's
   `MaxCheckLimit`; past it the walk answers where it stands, which is conservative. Answers are cached
   per use and access.
6. **Updates.** MemorySSA offers `RemoveAccess`, which runs as follows:
   - the users of the removed node take its defining access;
   - cached answers that name the node, or are the node's own, are dropped;
   - phis that became trivial are removed, recursively.

   It also offers insertion of a MemoryUse or MemoryDef at a point whose defining access the caller
   names. The prototype measured removal only; insertion follows LLVM's `MemorySSAUpdater`. A pass that only removes, forwards or replaces memory instructions keeps MemorySSA preserved
   through these. Any other change to an effectful instruction or to the control-flow graph leaves it
   not preserved, and the manager rebuilds it on the next request.
7. **Accesses are cached per instruction.** In the prototype, computing the accesses (the range and
   provenance analyses behind `IrAccessQuery`) costs about 20 times the memory form. MemorySSA keeps the
   accesses of each instruction it was built from. A rebuild after a change reuses those of the
   instructions that did not change.
8. **Faults stay outside.** `DependenceKind.Control`, the order of faults, is no memory dependence.
   MemorySSA does not record it. The dependence graph (#2217) takes it from the accesses.

## Consequences

- **#2217** builds its memory edges from MemorySSA:
  - a `ReadAfterWrite` or `Order` edge from the clobber of each access;
  - `WriteAfterWrite` and `WriteAfterRead` edges from walking the definitions of the partition;
  - `Control` edges from the accesses.

  It does not wait for any other form. "Memory versions" in its title means the nodes of this record.
- **#86** is the implementation of this record, re-scoped by a comment on it. Its differences from the
  issue as written:
  - It is built on DIR.
  - Its partitions are those of decision 2, from the accesses of #2216, rather than the annotations of
    #114.
  - The alias decision of #82 enters through `IrAccess.Overlaps` and the regions of the accesses, so a
    first version needs no more than #2216. The oracle of #86, a write log of the interpreter, stays.
- The prototype is not production code. #86 converts PB-Compiler's `IrMemorySsa` (LGPL-3.0, rung 1) and
  follows LLVM's `MemorySSA.cpp` for the walker and the updater (rung 3, reading only).
- No other follow-up issue is needed. #2211 registers DIR analyses with the `AnalysisManager`, and
  MemorySSA is one more key there: preserved or not through `PreservedAnalyses`, as the dominator tree
  it is built on.
- MemorySSA needs the dominator tree of #2211. The prototype brought its own.

## Rejected options

- **Option 2, versions for everything.** Its construction costs as much as option 1. But it puts 846
  version operands, 39 parameters and 78 edge arguments into DIR on 1 098 functions. Every pass that
  moves, clones or creates an effectful instruction must maintain them. The versions alone answer 6 of
  299 measured loads, and 4 of the 14 spike cases, with a store that does not clobber them, so a walker
  is still needed. Store removal is cheaper (one alias, 2.54 µs against 3.38 µs). That does not pay for
  the burden on every other pass. It also needs instructions with a second result, which ADR 0100's
  arena does not have.
- **Option 3, versions for ordered resources.** It measures the same as option 1 for program memory: the
  same precision and the same forwarding. Its build is 10 % slower, and it adds 19 parameters, 38 edge
  arguments and 329 version operands to DIR. What the version gives, one chain of events, option 1's
  events partition gives without changing DIR. It also needs one token for all events, not one per
  resource: ADR 0016 §2 orders a console line against a device store. The resource-wise threading the
  issue describes would be unsound. It keeps two mechanisms where one does.
