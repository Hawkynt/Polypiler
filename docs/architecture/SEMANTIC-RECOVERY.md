# Semantic recovery, de-optimization and permutation synthesis

**Status:** design; the [BitPerm project](https://github.com/Hawkynt/Hawkynt.github.io/tree/main/BitPerm) is an existing prototype, not yet a Polypiler subsystem. See [PRD §§19–20](../prd/05-semantics-and-recovery.md#s19).

The compiler first recovers **what** an operation means and only later chooses **how** to implement it. This allows optimized legacy code to become a simple canonical operation, then to be re-optimized for a different CPU or language.

[ADR 0400](../adr/0400-recognition-and-selection.md) (proposed) fixes where the target enters. Recognition rules never ask the target. A recovered operation keeps the code it replaced as a selectable alternative. Legalization then chooses the native form, the library helper or the original code by the profile's capability levels ([ADR 0301](../adr/0301-capability-levels.md)) and cost. Analyses between the two see the recovered operation on every target: a `PopCount` keeps its range `0..32` even where the emitted code is the original loop. Until [#2196](https://github.com/Hawkynt/Polypiler/issues/2196) lands, the gate of [#2162](https://github.com/Hawkynt/Polypiler/issues/2162) step A still keeps a rule from producing an operation the profile has no native form of ([pipeline](PIPELINE.md)).

Implemented on the tree IR: O0105 bit-reversal cascades and counted bit loops,
and O0106 byte assemblies, rotation-ending cascades and counted byte loops.
Both require an SMT equivalence proof after exact bit-provenance checks.
Unknown, timeout and unavailable proofs preserve the original candidate. Their
optimization pages document the executable subset and rejection cases; the
general permutation-synthesis subsystem described below remains design work.

## Recoverable patterns

| Low-level pattern | Candidate recovered operation | Non-negotiable conditions |
|---|---|---|
| Shift/add multiplication | Fixed-width multiply | Width, overflow and shift rules match |
| Branchless min/max | Signed/unsigned Min/Max | No overflow or evaluation mismatch |
| XOR swap | Swap | No aliasing or observable intermediate writes |
| Shift/or rotation | Rotate/FunnelShift | Signedness and shift-count rules |
| Kernighan loop | PopCount | Correct integer termination behavior |
| Repeated masked operations | Pack/Unpack/BitPermute | Full bit mapping, constants and side effects |
| Manually unrolled loop | Iteration domain + map/reduction | Exact induction, bounds, order and dependencies |
| Software-pipelined loop | Logical iterations | Inter-iteration dependence and exception order |
| Generated state machine | Iterator/Coroutine/Async | Suspension, lifetime, scheduling and errors |
| Cleanup in try/finally | ResourceScope | Acquisition, cleanup, all exits and error precedence |

The recovered operation is a candidate. If a rewrite is not proven legal, retain the original representation or produce an explicit diagnostic when it cannot be emitted. Use the [IR pass contract](IR.md#pass-contract-and-invariants) to state each candidate's preconditions and proof obligations.

## BitPerm: two directions

```mermaid
flowchart TB
  Code["Code / ASM / IR expression"] --> Provenance["Symbolic bit provenance"]
  Provenance --> Candidate["Candidate routing or transform"]
  Mapping["User-specified mapping"] --> Candidate
  Candidate --> RecoverProof{"Exact semantics<br/>established?"}
  RecoverProof -->|no or unknown| Retain["Retain original legal form<br/>or diagnose target incompatibility"]
  RecoverProof -->|yes| Algebra["Compose and simplify;<br/>invert only bijections"]
  Algebra --> Synthesis["Bounded target candidate synthesis"]
  Synthesis --> Proof{"Equivalent to the<br/>original mapping?"}
  Proof -->|proved| Cost["Compare legal target costs"]
  Proof -->|failed or timed out| Retain
  Cost --> Emit["Emit shifts, masks, rotates,<br/>LUT, SWAR, SIMD or networks"]
```

A **permutation** is bijective. **Routing** may duplicate or drop bits or insert constants. A general **Boolean transform** may combine bits through XOR/AND/etc. Do not label a non-bijective transform invertible.

Source-bit basis testing finds candidate routing, but does **not prove** a general arithmetic function is linear or a permutation. For multiplication tricks, integer carries can make a candidate mapping incorrect on multiple simultaneously set bits. Use exact bitvector semantics and an equivalence prover or exhaustive tests when small enough.

## From BitPerm prototype to reusable engine

BitPerm already has a routing map, building blocks, a greedy solver, a bounded Dijkstra search, per-CPU costs and browser tests. Migration should:

1. Pin and inventory the actual implementation and test behavior.
2. Separate routing approximations from exact arithmetic operation semantics.
3. Produce typed Polypiler IR rather than final C-like text from building blocks.
4. Add deterministic bounded search, explicit cost models and proof results.
5. Recognize networks and source patterns in reverse; add butterfly/Beneš candidates.
6. Link the existing visualization to the common engine only after behavior is verified.

The current bounded search should be described as "best found in the modeled search space under the budget", not unconditionally globally optimal.

### Candidate networks (what exists)

Step 3 has its data structure in `Polypiler.Permutation.Networks` (#532). A `BitOperationNetwork` is a
straight-line program of typed bit operations from one input (value 0) to one result; `NetworkBuilder`
makes one, sharing identical steps and leaving out those that change nothing. The core operations are
`Const`, `And`, `Or`, `Xor`, `Not`, `ZeroExtend` and `Truncate`, with the logical shifts beside them; the
semantics of each - evaluation, the checks of a step, lowering, the primitive it costs - is registered in
`NetworkOpRegistry`, where the primitive issues add theirs. `NetworkEvaluator` computes a network in exact
integers; `NetworkLowering` writes it as tree IR, one local per step at a `u32` or `u64` carrier with the
bits above the step's width cleared, and refuses widths the IR has no integer type of (`PLY0812`). The
interpreter of that IR shares no code with the evaluator, which makes it the second evaluation the tests
compare against. `NetworkVerifier` checks rules N1-N6 (`PLY0810`), `NetworkText` reads and prints the
`v1 = And(v0, 0x0F); …` form, and `NetworkStatistics` measures depth, live values, constants and the cost
under a `spec/permutations/costs` table (`PrimitiveCostTable`, `PLY0811` for a primitive it does not
price). Primitives plug in through `IPermutationPrimitive` and `PrimitiveRegistry`; their terms are
combined by `CompositeNetwork.Assemble` - or of the terms, exclusive or with the inversion mask, or with
the constant-one mask, as BitPerm assembles them - which first checks each term's contract on its own
network.

### Multiply routings (what exists)

BitPerm finds multiply tricks by OR-ing shifted copies of the input (`mul.apply`): for 3 · 3 that gives
7, the product is 9. `Polypiler.Permutation.Multiply` (#531) keeps that as analysis and decides every
multiply routing by the product itself. A `MultiplyForm` is `((((x & PreMask) >> PreShift) · Multiplier)
mod 2^w >> PostShift) & PostMask` - BitPerm's `mul_r` and `mul_l` - and `Evaluate` is its exact value.
`MultiplyLanding.Analyze` lists, per product column, the partial products in it, and carries the
largest column sums upwards as binary multiplication does (`sum(p) = count(p) + carry(p)`, `carry(p+1)
= ⌊sum(p)/2⌋`): a carry passes an empty column when the sum below reaches 4, where BitPerm's carry risk
stops. A column with at most one partial product and no carry is clean - its bit is that input bit, or 0,
for every input. `MultiplyRoutingProof.Prove` accepts a claim, compared on its required bits, (1) when
each required bit is a clean column naming the claimed input, or a column nothing reaches claimed 0
(`carry-free-columns`), (2) otherwise when multiplying out every input over the free bits finds no
mismatch (`exhaustive-<n>bit`, the first mismatch in ascending order refutes), (3) otherwise when the
solver proves it (`smt-bitvector`, `SmtMultiplyRoutingSolver` in `Polypiler.Core.Verification`, handed in
through `IMultiplyRoutingSolver` because the permutation layer is below the verifier). A refuted claim
is `PLY0813` with its counterexample. All 151 claims BitPerm's `mul.findRoutings` makes on its 8-bit test
mappings (`tooling/bitperm/mul-claims.mjs`, `tests/fixtures/permutation/mulfix/bitperm-claims.json`) are
proved by step 1. Over every 8-bit form (pre-mask and multiplier 0 to 255) step 1 decides every
single-bit claim exactly: no unclean column equals 0 or one input bit on all inputs, so there steps 2 and
3 only ever refute.

The first primitive is `ShiftMaskPrimitive` (`shift`, `Polypiler.Permutation.Primitives`, #539). For the
outputs still to route it offers, in this order, `mask` (the outputs that read the input bit at their own
position: `And(x, Routed)`, cost `and`), then `left n` and `right n` for `n = 1 … w−1` ascending (the
outputs that read the input bit `n` below or above them: `ShiftLeft(And(x, Routed >> n), n)` or
`ShiftRightLogical(And(x, Routed << n), n)`, cost `and + shift`), where `w` is the larger of the mapping's
widths. An inverted source counts as its source, since the assembly applies the inversion; a route that
wraps around is never a shift; a table without `shift` gets only `mask`. Each output has one distance to
its source, so the candidates are disjoint and together route every sourced output: their assembly
computes the mapping. The left and right candidates are exactly those of BitPerm's `shl.findRoutings` and
`shr.findRoutings`; `tooling/bitperm/shift-routings.mjs` runs those blocks of the pinned page on the 19
exported test route maps, and `tests/fixtures/permutation/prim-shift/bitperm-routings.json` holds the
result the tests compare with.

## De-unroll before re-unrolling

A set of four independent indexed stores can become an iteration-domain operation only if their address expressions and effects permit it. The target may then choose a loop for 6502, register packing on x86-64 or SIMD for a wide processor.

Memory-mapped I/O, volatile ordering, non-commutative floating-point reductions, unknown aliases and exception edges can block that reconstruction. Source-specific instruction scheduling has no semantic importance only if externally observable behavior is unchanged.

## Cross-operation optimization

Recognizing permutations enables simplifications across a whole pipeline:

- Compose consecutive permutations.
- Cancel inverses where the operations have matching domains.
- Propagate layouts through compatible Boolean operations.
- Fuse pack/unpack and marshaling transformations.
- Select an execution representation that avoids repeated conversions.

A high-level intrinsic is not always faster: it may be decomposed back into precisely the same shifts on an older target.

## Verification and diagnostics

- For pure bounded bitvectors, use SMT bitvector equivalence; for small widths, exhaustively evaluate.
- For loops, prove induction/dependence properties or decline the rewrite.
- For floating-point patterns, account for rounding, FMA, NaNs and signed zero.
- Log each recognized candidate, its facts, its proof outcome and the chosen lowering.
- Timeouts and uncertain proofs mean **no rewrite**, not "probably equivalent".

Related: [PRD and architecture index](../PRD.md#architecture-guides) · [IR](IR.md) · [walkthroughs](WALKTHROUGHS.md) · [verification](../quality/VERIFICATION.md).
