# Vectorization: how a target profile states its vector forms

**Status:** architecture contract; no vectorizing pass exists yet. Every strategy below is a rule that
the vectorizer [O0020](../optimizations/O0020-loop-vectorization.md) (#510), the legalizer
[O0074](../optimizations/O0074-logical-vector-legalization.md) (#499) and their sub-rules
[O0019](../optimizations/O0019-swar.md) (SWAR) and [O0021](../optimizations/O0021-scalarization.md)
(scalar) must meet before they land. The CPU feature levels are #772. See also
[PRD §4.8](../prd/02-core-architecture.md#s4-8) and [PARALLELIZATION.md](PARALLELIZATION.md), whose
conditions this guide applies to vector lanes.

The vectorizer turns a loop into operations on **logical vectors** of 16 to 4096 bits, one interface for
every width. It does not know the target. The legalizer then makes each logical vector one of six
**strategies**, chosen per profile from what the profile states and what the cost model prices. No
strategy is a semantic change: a vector form is correct only when no run of it can be told apart from the
scalar loop under the translation's compatibility contract
([ADR 0014](../adr/0014-compatibility-contract.md)). A strategy that fails one of its five conditions is
not used. The next one down is, and the last one, scalar, is always correct.

```mermaid
flowchart TB
  Loop["Element-wise loop, sequential"] --> O20["O0020: logical vectors<br/>(proof once, target-independent)"]
  O20 --> Refine["O0400 to O0410:<br/>widening, peeling, interleaving,<br/>masks, guards, tails"]
  Refine --> O74{"O0074: per profile,<br/>cheapest legal strategy"}
  O74 --> Native["Native SIMD<br/>(simd-&lt;width&gt;)"]
  O74 --> VecT["Vector&lt;T&gt;<br/>(width of the runtime)"]
  O74 --> Wasm["WebAssembly SIMD<br/>(v128)"]
  O74 --> Swar["SWAR, O0019<br/>(swar-&lt;bits&gt;)"]
  O74 --> Retro["Retro:<br/>unrolled loops, tables"]
  O74 --> Scalar["Scalar, O0021<br/>(scalar, always legal)"]
```

## What a profile states

A strategy is available on a target only when the target profile's files say so. Nothing is taken from
the machine Polypiler runs on ([spec/targets/README.md](../../spec/targets/README.md)).

| File and key | Says | Used by |
| --- | --- | --- |
| `target.yaml`, `spec.simd` | the vector types the runtime offers, by name (`vector128`, `vector256`, `vector512` on .NET 8 and 10; `[]` where it offers none) | O0074: whether the native path exists at a width |
| `cost.yaml`, `simd` | one entry per vector width (`width`, `setup`, `perBlock`), priced as the data path `simd-<width>` | the cost model's `DataPaths` |
| `cost.yaml`, `swar` | `registerBits`, `setup`, `perBlock`: SIMD within an integer register, priced as `swar-<registerBits>` | the cost model's `DataPaths` |
| `cost.yaml`, `operations` | the scalar cost of each `Op.type`, which prices the data path `scalar` and every tail element | every strategy |
| `cost.yaml`, `forms` | optional forms the backend realizes (a lookup table, an unrolled loop) | the retro strategy |
| CPU feature axis (#772) | the levels scalar, SSE4.2, AVX2, AVX-512 and NEON of a native target, with their operations | the native path of a native target (planned) |

The data paths the cost model ranks for an element-wise operation over `n` elements are always
`scalar`, then `swar-<bits>` when the profile has a `swar` key, then `simd-<width>` for each width of its
`simd` list ([TARGETS.md](TARGETS.md#cost-model)). Their cost is `setup + (n / lanes) × perBlock +
(n mod lanes) × op` with `lanes = bits / element bits`. A register narrower than one element offers no
such path. A shipped `cost.yaml` is measured (#2201). Today none of the shipped profiles lists `swar` or
`simd`, so every shipped profile prices `scalar` alone until the cost harness measures a vector form.

## The five conditions

Each strategy states the same five conditions. They are those of
[PARALLELIZATION.md](PARALLELIZATION.md), narrowed to the lanes of one vector, in the dependence
vocabulary of [ADR 0016](../adr/0016-effect-dependencies.md):

1. **Independence:** no loop-carried `ReadAfterWrite`, `WriteAfterRead` or `WriteAfterWrite` between
   the iterations one vector covers. Either it is proven (#2217, #2243), or a runtime alias guard checks
   it ([O0405](../optimizations/O0405-runtime-dependence-check-versioning.md)) and the original scalar
   loop runs when the guard fails.
2. **Exceptions:** the trap observed is the one of the sequentially first faulting iteration, with the
   memory the scalar loop leaves (`MemoryAtEffects` of ADR 0014). A vector form never traps where the
   scalar loop does not, and never reads memory the scalar loop does not, unless
   [O0408](../optimizations/O0408-safe-over-read.md) proves it readable.
3. **Ordered effects:** the observable events of ADR 0016 stay in order. A body with one is not
   vectorized.
4. **Reductions:** a reduction is split across lanes only where its operation is associative and
   commutative at the exact type. Wrapping integers, the bitwise operations and integer `min`/`max`
   qualify. Checked and saturating integers qualify only where ranges rule out overflow of every
   partial result.
5. **Floating point:** lane-wise IEEE operations are exact. Each lane computes what the scalar loop
   computes, with no contraction to a fused multiply-add and no flush of subnormals. Reassociating a
   floating-point reduction is allowed only under a contract that permits it: ADR 0005's `fast` profile
   (reserved today) or an explicit relaxation of ADR 0014's `FloatingPoint` dimension. Under the default
   profiles `strict` and `accurate` ([ADR 0005](../adr/0005-floating-point-tolerance.md)) a
   floating-point reduction stays in iteration order, never reassociated by default.

## Native SIMD

The target's own vector instructions or intrinsics at a fixed width: x86 SSE4.2, AVX2 and AVX-512, Arm
NEON, and on .NET 8 and 10 the fixed-width `Vector128`, `Vector256` and `Vector512` of
`System.Runtime.Intrinsics` (the names of `spec.simd`). The profile lists the width (`simd-<width>`), and
O0074 maps each logical vector to it, or splits a wider one into parts of that width. Arm SVE has no
fixed width. It follows the rules of Vector&lt;T&gt; below.

- **Independence:** as above. The vector width is fixed, so a dependence distance `d` at least the
  number of lanes is also legal.
- **Exceptions:** only trap-free bodies (O0020 condition 2). A per-element condition becomes a mask and
  a select ([O0404](../optimizations/O0404-vector-compare-select.md)) only when both arms may run for
  every lane. A masked tail ([O0409](../optimizations/O0409-masked-vector-tail.md)) uses a masked load
  and store that do not fault on the dead lanes.
- **Ordered effects:** as above.
- **Reductions:** integer reductions use a horizontal tree at the end of the loop. A split into parts
  reduces the parts in the order the operation specifies (O0074).
- **Floating point:** an instruction is used only when its lane semantics are the operation's.
  x86 `minps`/`maxps` return the second operand when one is NaN, which is not IEEE `minimum`. A native
  mapping of a logical `Min` needs a fix-up for NaN and signed zero, or the native path is not used.
  32-bit Arm NEON flushes subnormals to zero, so it does not meet `strict`. AArch64 NEON is IEEE. Fused
  multiply-add is used only where the source asked for one.

## `Vector<T>`

`System.Numerics.Vector<T>` on .NET, whose width the runtime chooses when the program starts (128, 256
or 512 bits, by the machine), and Arm SVE, whose width the hardware chooses. The legalizer knows the
interface, not the width. It prices the form at the smallest width the profile allows. On .NET
Framework 4.6 and 4.8 the same type comes from the `System.Numerics.Vectors` package, the polyfill path
of O0074. The profile names the package, and the manifest records it as a dependency (#260). The shipped
profiles of .NET Framework state `simd: []` today, so no profile uses the polyfill yet.

- **Independence:** the dependence distance must allow every width the runtime may choose. A distance
  that is legal at 128 bits and not at 512 is not legal.
- **Exceptions:** as native SIMD. The tail length depends on the width, so the tail is always the scalar
  loop or a masked tail.
- **Ordered effects:** as above.
- **Reductions:** integer reductions only. The number of partial results depends on the width.
- **Floating point:** a floating-point reduction never uses Vector&lt;T&gt;, even under a contract that
  permits reassociation, unless that contract also accepts a result that differs from one machine to
  the next. The association would depend on the machine the program runs on. Lane-wise operations are
  exact as for native SIMD.

## WebAssembly SIMD

The fixed-width 128-bit `v128` type of the WebAssembly SIMD proposal, for a WebAssembly target (none
ships today). Its lane operations are deterministic: `f32x4.min` propagates NaN, and the trapping
behaviour matches the scalar instruction's. The relaxed-SIMD proposal is not used: its results may differ
between engines. JavaScript targets have no SIMD (SIMD.js was withdrawn). A JavaScript target gets SWAR or
scalar code. A typed-array view that reads four bytes as one `Uint32` follows the byte order of the
platform, so it is used only through a `DataView` with an explicit little-endian order. Typed arrays
exist from ES2015 on, so an ES5 profile has neither.

- **Independence:** as native SIMD at 128 bits.
- **Exceptions:** a load or store of `v128` traps out of bounds of the linear memory as a whole, not
  element by element. A tail or an over-read meets condition 2 only through O0408 or the scalar tail.
- **Ordered effects:** as above. A call into JavaScript is an ordered effect.
- **Reductions:** as native SIMD. `i32x4.add` wraps.
- **Floating point:** the `v128` floating-point operations are IEEE, without flush-to-zero. Each lane
  meets `strict`.

## SWAR

SIMD within a register ([O0019](../optimizations/O0019-swar.md)): lanes of 8 or 16 bits packed into a
32- or 64-bit integer (`swar-<registerBits>`), with masks that keep carries from crossing lane
borders. This is the strategy of .NET Framework 2.0, PowerBASIC, JavaScript (32-bit bitwise operations),
Perl and every other target with integers but no vector unit. The word search of
[O0406](../optimizations/O0406-swar-search.md) is a SWAR rule too.

- **Independence:** as native SIMD at `registerBits`.
- **Exceptions:** integer lanes only, with wrapping or masked arithmetic, which cannot trap. A word load
  reads bytes the element loop may not touch. It needs O0408 or an element tail.
- **Ordered effects:** as above.
- **Reductions:** wrapping additions accumulate per lane only while no lane can overflow its bits. The
  lanes are added out before that bound, which the range facts give.
- **Floating point:** never. SWAR has no floating-point lanes, so a loop with one is not a SWAR
  candidate.

## Retro

The targets of the 8- and 16-bit era: register widths of 8 or 16 bits, no multiply, memory measured in
kilobytes. There, the vector forms are an **unrolled element loop**
([O0023](../optimizations/O0023-loop-unrolling.md)) and a **lookup table** that replaces a per-element
computation by one indexed load (a 256-entry table for `PopCount.u8`, a byte-reversal table). The
profile lists them as optional forms in `cost.yaml`'s `forms`. A table costs its size in ROM, which the
planned `tableBytes` limit bounds (#2202).

- **Independence:** as the scalar loop. Unrolling keeps the iteration order, so it needs no
  independence. A table needs only that the computation is a pure function of the element.
- **Exceptions:** a table indexed by the element never traps for an element in range. The table covers
  every value of the element type, and the table generator checks every entry against the operation
  (exhaustive for 8 and 16 bits).
- **Ordered effects:** as the scalar loop. Unrolling keeps the events in order.
- **Reductions:** unrolling with one accumulator keeps the order. Several accumulators follow
  condition 4.
- **Floating point:** unrolling keeps each operation. A floating-point table is used only when each
  entry is the correctly rounded result the scalar operation gives.

## Scalar

The loop as written, one element per iteration ([O0021](../optimizations/O0021-scalarization.md)
for a logical vector that reaches a target without another strategy). Every profile has it, and every
other strategy falls back to it: for the tail of a vector loop, for the failure of a runtime guard, and
for a reduction no other strategy may split.

- **Independence:** none needed. The scalar loop is the reference.
- **Exceptions:** each trap at its own iteration.
- **Ordered effects:** in order.
- **Reductions:** in iteration order.
- **Floating point:** the operations of the scalar loop, in the order of the source.

## Hand-off between the passes

1. **O0020** (#510) proves independence, the absence of traps and effects, and the lane-wise form of
   every operation, once and for every target. It emits logical vectors with a scalar tail.
2. **O0400 to O0410** refine the vector loop before legalization. They do this target-independently, or
   guarded by the profile where a rule needs a capability:
   [O0400](../optimizations/O0400-load-widening.md) load widening,
   [O0401](../optimizations/O0401-alignment-peeling.md) alignment peeling,
   [O0402](../optimizations/O0402-interleaved-access-vectorization.md) interleaved access,
   [O0403](../optimizations/O0403-vector-lane-width-selection.md) lane width,
   [O0404](../optimizations/O0404-vector-compare-select.md) masks,
   [O0405](../optimizations/O0405-runtime-dependence-check-versioning.md) runtime alias guards,
   [O0406](../optimizations/O0406-swar-search.md) SWAR search,
   [O0407](../optimizations/O0407-misaligned-access-versioning.md) alignment versioning,
   [O0408](../optimizations/O0408-safe-over-read.md) safe over-read,
   [O0409](../optimizations/O0409-masked-vector-tail.md) masked tails and
   [O0410](../optimizations/O0410-overlapping-final-vector.md) an overlapping final vector.
3. **O0074** (#499) picks a strategy for every logical vector, per profile. It considers native, polyfill
   (Vector&lt;T&gt;), split, SWAR (**O0019**, #511) and scalar (**O0021**, #509), in the order of the
   [capability levels](TARGETS.md#capability-levels): it keeps the strategies that are legal by the
   five conditions above, then chooses the cheapest of them by the `DataPaths` of the cost model.
   O0074 is required: a target with no other strategy gets scalar code, never an error.
