# ADR 0016 — Effect dependencies per operation: region, offset range, size, alignment, fault and order

Area: foundation

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2214](https://github.com/Hawkynt/Polypiler/issues/2214) |
| Requirements | [PRD §17.1](../prd/05-semantics-and-recovery.md#s17-1), [§17.2](../prd/05-semantics-and-recovery.md#s17-2) |
| Builds on | ADR 0012 ([the effect model](0012-ir-effect-model.md): places, resources, volatile access and ordering), [ADR 0013](0013-storage-references.md) (referents) |
| Sourcing | rung 3: PRD §17.2; Allen and Kennedy, *Optimizing Compilers for Modern Architectures*, ch. 2 (the dependence kinds) |

## Question

ADR 0012 says what an effect is and when two pieces of code commute: "when no target is shared with a
write on either side". It says so per function. `IrEffects` is a summary: the elements of every array of
one element type are one place, and a call is everything its callee may touch.

A pass that moves one store needs a finer unit. Two stores to `a[0..3]` and `a[4..7]` touch the same
place, `i32[]`, and the summary rule keeps them in order, although they share no byte. A load that may
fault on a null pointer has no effect in the summary at all, and nothing stops a pass from hoisting it
above the branch that tests the pointer. The loop and parallelization issues (#2243, #2246), the
dependence graph (#2217), the memory form of DIR (#2215) and the interprocedural work of #86 and #87
each need the same answer. Without a record, each would invent its own.

What is one operation's access, when does one operation depend on another, and what may a pass assume
of an access it cannot resolve?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Keep the summaries only | every pass asks `IrEffects.Commutes` of the two operations' summaries | Sound, but it never tells two elements of one array apart, never sees a fault and never sees an order beyond the four rules of ADR 0012. Vectorization, store forwarding and dead-store elimination of one element stay impossible. |
| B. Per-operation accesses with ranges, a fault and an order, over ADR 0012's targets; summaries kept for calls | every load, store, host operation and call has a list of accesses; each names its target, region, offset range, size, alignment, fault and ordering; one function decides the dependence kind of two accesses; a call's accesses are its callee's summary | One question for every pass that reorders, answered with the facts the analyses already compute (`RangeAnalysis`, `ProvenanceAnalysis`). The summary stays the unit between functions, so nothing interprocedural changes. |
| C. Effect tokens or memory versions on the tree | thread a token through every effectful operation | ADR 0009 decision 2 withdrew tokens for the tree, and the memory form of DIR is the question of #2215. Tokens would decide that question here, without its evidence. |

## Decision

**B.** It refines ADR 0012 and changes none of its decisions. With every range unknown, it answers
exactly as ADR 0012 decision 2 does, plus the two orders of §2 that the summaries cannot express:
the trace of observable events and the order of faults. Those only ever forbid a move. They never
allow one.

### 1. The access

An **access** (`IrAccess`, built by #2216) is one operation touching one target. It has the three
parts of ADR 0012 and six more:

| Field | Type | Meaning | When unknown |
| --- | --- | --- | --- |
| `Target` | `IrPlace` | the place or resource of ADR 0012 decision 1, or a `Machine` target (§3) | — (every access has one) |
| `Mode` | `Read`, `Write`, `ReadWrite` | as ADR 0012 | — |
| `Volatile` | bool | as ADR 0012 and #146: through a volatile pointer or view, or on a `Device` | — |
| `Region` | allocation identity | the allocation of the storage within the target: an allocation site of `ProvenanceAnalysis` (a `stackalloc`, a pin, a local's address, a `new` array), a named memory region of a resource, a machine root register | the whole target: every allocation the target may stand for |
| `Offset` | `ValueRange` | the first unit touched, relative to the start of the region: bytes for memory, pointers and machine registers, elements for `Elements` and `Field` places | `ValueRange.Unknown` |
| `Size` | `long` | the number of units touched from each offset | — (an operation knows its width; a bulk copy of unknown length has `Offset` unknown and `Size` 1, so it covers the whole region) |
| `Alignment` | `int`, a power of two | the largest power of two that divides every byte address the access may start at | 1 |
| `Fault` | `FaultKind?`: flags `Bounds`, `Null`, `Alignment`, `Device` | the ways the access may trap; `null` when it cannot | every kind its operation can raise (§5) |
| `Ordering` | `None`, `Relaxed`, `Acquire`, `Release`, `AcquireRelease`, `SequentiallyConsistent` | the atomic ordering of the access | `None` for a plain access |

An access **covers** the units `[Offset.Min, Offset.Max + Size − 1]` of its region. Two accesses
**overlap** when their targets overlap by ADR 0012's rule (`IrResources.Overlap`: the console streams
are one, `Memory unknown` overlaps every region, `Device *` every device, a referent every place of the
program), their regions may be the same allocation (equal sites, or either unknown), and the units they
cover intersect. Two accesses whose offsets are known and whose covers are disjoint do not overlap,
whatever their target. Two accesses of distinct proven allocation sites do not overlap either.

Offsets of `Elements` and `Field` places are in elements. Two accesses to one place with different
element sizes (a byte view of an `i32[]`) are compared in bytes, each offset and size multiplied by its
element size. An access whose element size is not known covers the whole region.

### 2. The dependence kinds

Operation B **depends on** an earlier operation A when some access of B and some access of A stand in
one of five relations (`DependenceKind`). The first three are the data dependences of Allen and
Kennedy; the last two are the orders of ADR 0012 and PRD §17.1 that no storage expresses.

| Kind | When | Condition for independence |
| --- | --- | --- |
| `ReadAfterWrite` (flow) | A writes, B reads, the accesses overlap | the covers are disjoint, or the regions are distinct allocations |
| `WriteAfterRead` (anti) | A reads, B writes, the accesses overlap | the same |
| `WriteAfterWrite` (output) | both write, the accesses overlap | the same |
| `Order` | both accesses are **observable events** (below), or one is a `Process` write (the exit barrier) and the other touches any resource, or one is an atomic access with `Acquire`, `Release`, `AcquireRelease` or `SequentiallyConsistent` and the other touches memory the atomic may publish | none: an `Order` dependence holds whatever the ranges are |
| `Control` | B may fault (its `Fault` is not `null`), and A is a branch B is control dependent on, or A may fault too, or A writes anything that is observable after a trap: a resource, a global, a field, an element, a referent or a machine register | A and B cannot both fault, and A writes nothing observable after a trap; for a branch: B cannot fault on the paths the branch excludes |

`ReadWrite` counts as both a read and a write, so a console read (`ConsoleIn` is `ReadWrite`) depends
on an earlier console write by flow and output dependence alike.

**Observable events** are the accesses whose order PRD §17.1 lists among the observable behaviour,
taken as one trace:

- every volatile access, whatever its target (ADR 0012 decision 2: a volatile access keeps its order
  with every other volatile access);
- every access of a console stream (ADR 0012 decision 2: the three streams are one target for order);
- every write of the `FileSystem`, the `Process` or a `Device` resource.

Two observable events never swap. This is where the record is stricter than ADR 0012's summary rule,
which lets a volatile access move across a non-volatile access of another target: a volatile store to
a device register and a line written to standard output are two entries of one I/O trace, and the
differential oracle of PRD §23.1 compares that trace in order. C has the same rule: accesses to volatile
objects and the input and output of interactive devices happen as the abstract machine says
(ISO/IEC 9899:2018 §5.1.2.3). A volatile access may still move across an ordinary access of other
storage, which is what ADR 0012 allows.

`Control` is the order of faults. Which trap fires first is observable (PRD §17.1: "exception/trap
types and ordering"), and so is the memory a trap leaves behind (`MemoryAtEffects` of ADR 0014). A load
that may fault therefore keeps its place with respect to other faults and to every write a handler or
the outside world can see, and it is never hoisted above the branch that guards it. A load that cannot
fault (in bounds and not null, by range and provenance facts) may be hoisted or speculated.

Inside a loop, a dependence is **loop-carried** when it relates two different iterations. The loop
issues (#2243) add distance and direction; this record only names the kinds.

### 3. Machine registers and flags

ADR 0012 §5 maps memory, device and runtime channels of MachineIR to the IR's resources. Registers and
flags complete the table:

| MachineIR channel | IR target | Region, offset and size |
| --- | --- | --- |
| `Machine.Registers:<isa>/<root>` | `Machine` place `Registers:<isa>/<root>` | the root register; a sub-register is a byte range of its root (`AL` offset 0 size 1, `AH` offset 1 size 1, `AX` offset 0 size 2 of `RAX`), so a write of `AL` and a read of `AH` are independent |
| `Machine.Flags:<isa>/<flag>` | `Machine` place `Flags:<isa>/<flag>` | one flag per place, size 1; an instruction that reads or writes the whole flags register (`PHP`, `PUSHF`, `POPF`) accesses every flag place of the ISA |

`Machine` is a new place kind (`IrPlaceKind.Machine`, added by #2216), not `Local`, which
`MachineChannelTargets` uses today. A machine register is state of the machine, not a variable of the
lifted function. A callee writes the accumulator its caller reads, so the summary of a lifted function
must carry it across a call, and a summary drops a function's own locals. A `Machine` place overlaps
only a `Machine` place of the same root or the same flag. It never overlaps memory, so a register write
and a store commute unless the store's address depends on the register (a data dependence of the
values, which the dependence kinds above do not model and need not).

### 4. Summaries stay the interprocedural unit

`IrEffects` (ADR 0012) stays what crosses a call. #87 and the interprocedural analyses keep it.

- The summary of a function is the union of its operations' accesses, each widened to its whole
  target: region and offset dropped, `Volatile` kept, `MayTrap` the union of the faults. With every range
  unknown, the accesses of a function give exactly today's summary. #2216 checks that with the golden
  files.
- **A call's accesses are its callee's summary.** One access per place the summary reads or writes, with
  offset unknown and alignment 1. `Fault` is every kind when the callee `MayTrap`, otherwise `null`. A
  place in the callee's `Volatile` set is volatile. A call of an unresolved function value, an await or
  a foreign call without a contract is `IrEffects.Unknown`, as ADR 0012 §4 says.

### 5. What a pass may assume of an unknown access

An access the analyses cannot resolve is the **worst case of its kind, never of all kinds**:

| Unknown part | Assumed |
| --- | --- |
| the region of a load or store through a pointer or view | every allocation its target may stand for: `Memory unknown` for a raw pointer, every array of the element type for a view, and every referent; never a console, file, clock, process or device resource unless its type is volatile or its target is a `Device` |
| the offset | the whole region |
| the size of a bulk operation | the whole region |
| the alignment | 1 |
| the fault | every kind the operation can raise: `Bounds` and `Null` for an access through a pointer or view, `Alignment` where the profile traps on misaligned access, `Device` for a `Device` target; an access to a program's own local never faults |
| the mode | never widened: an unknown load stays a read and never writes |

A load through an unknown pointer therefore depends on every earlier store to memory and on nothing
else. It does not depend on a line written to standard output, and a print does not depend on it. That
is the "invalidate affected facts, not all unrelated pure arithmetic" of PRD §17.2.

### 6. Worked examples

Each example is one of the five kinds, or its absence.

**Independent: two stores to disjoint ranges.**

```
store i32 a[0..3] <- x    ; Elements i32[], region a, offset 0, size 4 elements
store i32 a[4..7] <- y    ; Elements i32[], region a, offset 4, size 4 elements
```

The covers `[0, 3]` and `[4, 7]` are disjoint: no `WriteAfterWrite`, and the stores may swap. The
summary rule alone would keep them in order, because both write the place `i32[]`.

**`ReadAfterWrite`: a load of what a store wrote.** `store a[i] <- x; y = load a[j]` with `i` in
`[0, 3]` and `j` in `[2, 5]`: the covers `[0, 3]` and `[2, 5]` meet at 2 and 3, so the load stays after
the store. With `j` in `[4, 5]` they do not meet, and the load may move above it.

**`WriteAfterRead`: a store after a load of the same global.** `t = load g; store g <- t + 1`: the store
may not move above the load.

**`WriteAfterWrite`: two stores to one global.** `store g <- 1; store g <- 2`: they keep their order, and
dead-store elimination may delete the first only because the second covers it with no read between.

**`Order`: a volatile store and a console write.**

```
store volatile u8 Device:mmio.0xD020 <- 6    ; border colour, a Device access: volatile
WriteOutput "ready"                          ; ConsoleOut write
```

The targets share nothing, so no data dependence holds. Both are observable events, so `Order` holds
and they never swap.

**`Control`: a load that may fault is not hoisted above its branch.**

```
if (p != null) {
  x = load i32 p[0]                          ; Fault: Null, Bounds
}
```

The load is control dependent on the branch and may fault with `Null` on the path the branch excludes,
so it stays below the test. If range and provenance facts prove `p` non-null and in bounds, its `Fault`
is `null` and it may be hoisted.

## Consequences

- #2216 implements §1, §2 and §5: `IrAccess`, `DependenceKind`, `FaultKind`, `IrAccessQuery` and
  `IrAccess.Conflicts`. Its summaries must equal today's on every golden file (§4). §3's `IrPlaceKind.Machine`
  replaces the `Local` rows of `MachineChannelTargets` for registers and flags in the same issue.
- The `Order` rule of observable events is stricter than `IrEffects.Commutes`, which lets a volatile
  access move across a console write. #2216 brings `Commutes` to the same rule, so that a pass using the
  summary is never more permissive than one using the accesses. A golden file that changes because of it
  is named in that pull request.
- #2217 builds the dependence graph from these kinds. #2215 decides how memory versions are stored. It
  inherits this record's notion of overlap, so a version boundary is never finer than an access.
  [ADR 0201](0201-dir-memory-dependencies.md) decides it: MemorySSA over partitions of overlapping targets.
- The parallel-execution record (#2246) states its independence conditions in these kinds.
- ADR 0009 decision 2 stands for the tree: no effect tokens.
