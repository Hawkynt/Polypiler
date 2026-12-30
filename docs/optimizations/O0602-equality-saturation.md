# O0602 — Saturate pure expression regions in an e-graph and extract the cheapest form under the profile's cost model

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** `O0602EqualitySaturation` runs in the `Rules` stage after the rule fixpoint whenever the optimizer is given the cost model of a target profile (`OptimizerOptions.Costs`) ([#2229](https://github.com/Hawkynt/Polypiler/issues/2229), [ADR 0304](../adr/0304-equality-saturation.md)). `translate` passes no cost profile yet, so from the command line it does not run ([#2323](https://github.com/Hawkynt/Polypiler/issues/2323)). Switched off with `--disable-opt O0602`.

## What it does

The rules of the fixpoint rewrite greedily: a rule that proves a rewrite commits to it, whatever the
target pays for the result. Which form of an expression is cheapest depends on the target - `x * 15` is
a multiply where the target has a multiplier and `(x << 4) - x` where a multiplication is a call. O0602
keeps every form the rewrites prove equal in an e-graph and picks the cheapest one by the target's cost
profile.

Every maximal pure expression region of a function becomes an e-graph of its own (egg-style: union-find,
hash-consing, rebuilding after each round, converted from `egraphs-good/egg`, MIT, see
[the notice](../../Polypiler.Core.Optimize/THIRD_PARTY_NOTICES.md)). The rewrites grow it until a round
adds nothing or a limit is reached:

- the identities of wrapping integer arithmetic: constant folding ([O0001](O0001-constant-folding.md)),
  commutativity and associativity of `+ · & | ^` ([O0355](O0355-integer-reassociation.md)), a
  multiplication by a power of two as a shift, and by `2^k ± 1` as a shift and an addition or subtraction
  ([O0009](O0009-strength-reduction.md)), shifts, sums and differences of multiples as one multiplication
  ([O0125](O0125-shift-add-multiply-recognition.md));
- the semantic recognizers of the rule table (O0100, O0102, O0125, …), each offered a class as one
  expression and adding its candidate only once its prover proved it, as in the fixpoint.

Extraction is bottom-up: the cheapest node of every class under the objective of the profile (Balanced:
4 × latency + size), the constants and locals free; of two nodes that cost the same, the one with fewer
operations, then the one with the smaller key. The region is replaced only where its cheapest form costs
less than the region; the region stays the original part of an `IrAlternative` (ADR 0400).

## Example

`static uint F(uint x) => x * 15;`

### Before

```
%r = Mul.u32 %x, 15
```

### After, on the test profile `narrow` (a multiplication is a helper)

```
%t = Shl.u32 %x, 4
%r = Sub.u32 %t, %x
```

On the test profile `wide`, where a multiplication is native and costs less than a shift and a
subtraction, the multiplication stays.

## When it applies

- The optimizer has the cost model of the profile and runs at `--opt default`.
- A region is a maximal expression whose every node is a wrapping integer operation that neither traps
  nor has an effect - `+ - · & | ^`, the shifts, negation, complement, a wrapping conversion between
  integers, a rotate, a population count - and whose leaves are integer constants and locals.
- The region's cheapest form costs less than the region.

## When it must not fire

- A checked operation (`MulChecked`) is no region: it must not become a wrapping shift form.
- A load, a call, a division or remainder, anything that may trap or has an effect ends the region. An
  extracted form may repeat, drop or reorder its leaves, which is sound only for constants and locals.
- An expression inside a lambda is left alone; the lambda's body is a function of its own.

## Limits

Each function has the work budget of the stage, 64 units per statement and expression node plus 10 000,
shared by its regions in statement order; a work unit is one node looked at, added, merged or repaired,
never time. A region also stops at 10 000 e-nodes or after 30 rounds. Every union made before a stop is
a proven equality, so extraction runs from the graph as it stands; the remark of the region then says
`budget`, else `saturated`, and the function is reported as `PLY0352` for the stage `saturation`.

## Determinism

The classes are kept ordered by id, the smaller id stays the root of a union, the nodes of a class keep
the order they came in, matches are applied in class, node and rewrite order, and ties in extraction go
to the smaller key. Twenty runs of the same input give the same output.

## Proof class

The union of the proof classes of the rewrites applied: `validated-rule` for the identities (each checked
for every value at 16 bits and on random 32-bit values by `EqualitySaturationTests`), the recognizer's own
proof (`smt-bitvector`) for a recognized form. Extraction adds none.

## Switch

`--disable-opt O0602`; it does not run at `--opt none`, nor without a cost model.
