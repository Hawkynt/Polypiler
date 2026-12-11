# Parallel and heterogeneous execution: when a sequential program may run in parallel

**Status:** architecture contract; no parallelizing pass exists yet. Every condition below is a rule the
passes of [PRD §4.8](../prd/02-core-architecture.md#s4-8) ("parallel reduction when associative",
"optional device placement") must meet before they land: vectorization (O0027, O0028, O0029), the
parallel loops and reductions (O0396, O0325) and device placement. See also [PRD §17](../prd/05-semantics-and-recovery.md#s17).

A parallel translation of a sequential program is correct when no run of it can be told apart from a
run of the sequential program under the translation's compatibility contract
([ADR 0014](../adr/0014-compatibility-contract.md)). Parallelism is an implementation choice of the
destination, never a semantic change. A pass that cannot meet one of the six conditions below keeps the
loop sequential. That is always correct.

```mermaid
flowchart TB
  Loop["A loop or region, sequential"] --> Ind{"Independence:<br/>proven or guarded?"}
  Ind -- "neither" --> Seq["Stay sequential"]
  Ind -- "proven" --> Exc{"Exceptions:<br/>first one kept?"}
  Ind -- "guarded" --> Guard["Runtime check, sequential fallback"] --> Exc
  Exc -- "no" --> Seq
  Exc -- "yes" --> Ord{"Ordered effects<br/>left in order?"}
  Ord -- "no" --> Seq
  Ord -- "yes" --> Red{"Reductions associative<br/>at the exact type?"}
  Red -- "no" --> Seq
  Red -- "yes" --> Sync["Synchronization:<br/>the target's memory model"] --> Place["Placement:<br/>device or CPU, CPU fallback"]
```

The six conditions are stated in the dependence vocabulary of
[ADR 0016](../adr/0016-effect-dependencies.md): accesses with region, offset range, size and fault, and
the kinds `ReadAfterWrite`, `WriteAfterRead`, `WriteAfterWrite`, `Order` and `Control`.

## Independence

Two iterations may run at the same time only when no dependence of ADR 0016 relates them: no
loop-carried `ReadAfterWrite`, `WriteAfterRead` or `WriteAfterWrite` between their accesses. The proof
comes from the dependence graph of #2217 and the distance and direction vectors of #2243.

Where the analysis cannot prove independence, a **runtime guard** may: a check before the loop that
tests the condition the proof lacked (two arrays do not overlap, a stride is not zero, a trip count is
in range). The guarded parallel version runs when the check holds, and the **original sequential loop**
runs when it fails. There is always a sequential fallback. A guard never skips it, and no guard is
replaced by an assumption the user has not authorised. Inside the guarded version the checked fact is
`Guarded` ([ADR 0200](../adr/0200-fact-confidence.md)). An `Observed` fact, such as a profile in which
the arrays never overlapped, may justify building the guarded version and never a parallel version
without the guard.

## Exceptions

When an iteration may trap (a `Control` dependence of ADR 0016: an access that may fault, a division,
a checked operation), the parallel version must end as the sequential one does:

- the exception observed is the one the **sequentially first** faulting iteration raises, with its kind
  and its payload;
- the memory a handler or the outside world can see after it is the memory the sequential run would
  leave: no write of a later iteration survives, and every write of an earlier one does
  (`MemoryAtEffects` of ADR 0014).

A parallel loop meets this either by proving that no iteration faults (range and provenance facts
make every `Fault` of ADR 0016 `null`), or by running speculatively into private storage and committing
in iteration order up to the first fault, or by detecting a fault and re-running the loop sequentially
from its start on the original state. Which exception "wins" is never left to the scheduler.

## Ordered effects

The observable events of ADR 0016 — volatile accesses, the console streams, writes of files, the
process and devices, everything ADR 0012 keeps in order — stay sequential. An iteration that holds one
is not run in parallel with another that holds one. A loop may still be split: its pure part runs in
parallel and its events then run in order, as long as no event reads a value the parallel part has not
yet produced.

## Reductions

A reduction (`s = s ⊕ x[i]`) may be split into partial results that are combined at the end only when
`⊕` is **associative at the exact type** of `s`, and **commutative** as well when the schedule combines
the partial results out of iteration order.

- **Integer arithmetic with wrapping** (`+`, `*` modulo 2ⁿ), the bitwise operations (`&`, `|`, `^`) and
  `min`/`max` of integers are associative and commutative: they may be reduced in parallel.
- **Checked or saturating integer arithmetic** is not associative with respect to its trap or its
  clamp. `(a + b) + c` may overflow where `a + (b + c)` does not. It is reduced in parallel only where
  ranges prove that no partial sum overflows; otherwise it stays sequential.
- **Floating point** is not associative: `(a + b) + c` and `a + (b + c)` round differently. It is reduced
  in parallel only under a contract that permits reassociation: ADR 0005's `fast` profile (reserved
  today) or an explicit relaxation of ADR 0014's `FloatingPoint` dimension. The default contracts,
  `strict` and `accurate`, never permit it, so a floating-point reduction stays sequential by default.

## Synchronization

The parallel version uses the destination's own memory model and synchronization, and no more than
the program needs: a fork and a join (a barrier) around the parallel region, and nothing between its
iterations once independence is proven. The join makes every write of the region visible to the code
after it, as the sequential order would. Atomic accesses of the source keep their ordering (the
`Ordering` of an ADR 0016 access) in the target's memory model: an `Acquire` or `Release` access of
C++ maps to the target's acquire or release, never to a weaker one. A target without threads or
without a memory model that can express the source's orderings gets the sequential version.

## Placement

A region may run on another device (a GPU, a SIMD unit, a worker of a JavaScript host) only when the
four conditions above hold there too: the device's floating-point arithmetic meets the contract (a
device that flushes subnormals to zero does not meet `strict`), its integers wrap as the source's do,
and its faults can be reported as the sequential exception. Every placed region keeps a **CPU
fallback**: the sequential code, run when the device is absent, refuses the region or fails. The cost
model of #2201 chooses the placement; correctness never depends on it.
