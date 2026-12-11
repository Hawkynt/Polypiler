# ADR 0400 — Recognition never asks the target; legalization selects the implementation

Area: recognition

| | |
| --- | --- |
| Status | proposed |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2193](https://github.com/Hawkynt/Polypiler/issues/2193) (epic [#2192](https://github.com/Hawkynt/Polypiler/issues/2192)) |
| Requirements | [PRD §4.3](../prd/02-core-architecture.md#s4-3), [§4.5](../prd/02-core-architecture.md#s4-5), [§4.8](../prd/02-core-architecture.md#s4-8), [§17.1](../prd/05-semantics-and-recovery.md#s17-1), [§19](../prd/05-semantics-and-recovery.md#s19) |
| Builds on | [ADR 0014](0014-compatibility-contract.md) (the compatibility contract), [ADR 0302](0302-capability-levels.md) (the capability levels) |

## Question

The [semantic recovery guide](../architecture/SEMANTIC-RECOVERY.md) says the compiler "first recovers
**what** an operation means and only later chooses **how** to implement it", and PRD §4.3 wants
high-level operations to stay recognizable until lowering. Step A of
[#2162](https://github.com/Hawkynt/Polypiler/issues/2162) (#2169) made recognition depend on the target
instead: `translate` gives the rules `RuleTarget.Legalized`, a probe of the backend's legalization, and
`RuleContext.Lacks` refuses a rewrite whose result holds an operation the profile has no native form
of (refusal code `target-capability`).

The gate has a cost. On JavaScript a Kernighan loop stays a loop: no `PopCount`, no range `0..32`,
nothing for a later rule, a vectorizer or an alternative implementation to build on. A rule that
asks the target must also be tested once per profile. And two questions are mixed in one place:
*what does this code compute* and *how should this target compute it*.

Where does the target enter the pipeline? May a recognition rule ask it?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Keep the gate | a rule applies only when the profile has a native form of what it produces (today's step A) | The output never needs a helper the original code did not. But the analyses never see the operation on a profile that lacks it, every rule is tested per profile, and the cost model of #155 is never asked. Recognition and lowering stay one decision. |
| B. Gate only after legalization | rules run ungated before legalization; only the sweeps after legalization (#2162 step C) ask the target | The analyses see the operation in the first pass. But the decision before legalization is still "always the helper" on a profile that lacks the operation, and the sweeps after legalization still need a gate. Nothing chooses by cost, and the original code is gone once the first sweep replaced it. |
| C. Recognition target-free, selection in legalization | rules never ask the target; a recovered operation keeps the code it replaced as an alternative; legalization chooses per operation between the native form, the library helper and the original code by the profile's capability levels and cost | Facts and later rewrites see the operation on every target. A rule is tested once. The original code stays a candidate, so recognition never makes a translation worse. It costs a new IR form, which every walk must handle, and a selection step in every backend's `Lower`. |

LLVM's split between target-independent canonicalization (InstCombine) and target lowering (the
legalizer and instruction selection) was read as background for option C; no code was taken.

## Decision

**C.** Each decision below states which issue implements it.

### 1. Recognition rules do not consult the target

The rules of the `Rules` stage see the function, its facts, the prover and the compatibility contract
(ADR 0014). They do not see what the target has.

- `RuleTarget.Native` leaves `RuleContext`. So does `RuleContext.Lacks`, its only caller. The
  `Legalized` probe moves to the capability query of [#2200](https://github.com/Hawkynt/Polypiler/issues/2200)
  (`Polypiler.Core.Legalize`); it answers the level *Native* of ADR 0302.
- [#2196](https://github.com/Hawkynt/Polypiler/issues/2196) removes the gate. Until then `translate` gives
  the rules the query's Native answers. `Polypiler.Core.Recognize` cannot reference the query, so
  `RuleTarget.Legalized` stays beside it as the probe its answers are compared with.
- `RuleTarget.RemainderFromQuotient` is a cost question, not a capability. It moves to selection once
  a cost profile prices division against multiply-and-subtract. Until then it is the only answer left
  in `RuleTarget`, the cost-only remainder #2196 keeps.
- A rule may still refuse for its own reasons: shape, effects, trap order, bounds, proof and
  contract. The refusal codes of #1998 stay. Recognition no longer emits `target-capability`.

### 2. A recovered operation carries the code it replaced

A rule that applies replaces the candidate by an alternative holding two parts. The *chosen* part is
the recovered operation. The *original* part is the expression or statements the rule replaced.

- The alternative is a node of the tree IR, not a side table. A side table keyed by node identity
  does not survive the IR's immutable records being rebuilt by every pass, and serializing it would
  need a second format. A node travels through every pass, `IrModuleFormat` and `IrText` with the
  tree, and the verifier checks both parts.
- [#2194](https://github.com/Hawkynt/Polypiler/issues/2194) specifies the two node kinds:
  `IrAlternative` for an expression rule and `IrAlternativeStmt` for a statement rule.
- The original is recorded where the pipeline commits a rule's replacement (the optimizer's pass, which asks the rules through `RuleContext`), so no rule changes and no rule can drop it. The rules are not offered the original part again: a recognized candidate is not recognized twice.
- The rule's proof already shows both parts equal. The original keeps its evaluation order and its
  traps, because it *is* the input.
- Two parts are the limit here. Many alternatives per class are equality saturation's
  ([#2227](https://github.com/Hawkynt/Polypiler/issues/2227), [#2229](https://github.com/Hawkynt/Polypiler/issues/2229)).

A pass after the rules that cannot keep both parts consistent, for example because it substitutes into
one of them, collapses the alternative to its chosen part. Dropping the original is always sound: the
chosen part is proven equal. Only a rule is forbidden to drop it. A walk that asks which variables are
read or written (liveness, dead-code removal, renaming, inlining's substitution) visits both parts.
Otherwise a variable only the original reads would be removed under it.

### 3. Selection runs in legalization

[#2195](https://github.com/Hawkynt/Polypiler/issues/2195): `ImplementationSelection` in
`Polypiler.Core.Legalize` runs first in every backend's `Lower`, before `LibraryLegalization`. For
every alternative it offers the cost model up to three forms:

| Form | Offered when | Priced as |
| --- | --- | --- |
| `native` | the capability query says *Native* (ADR 0302) | the operation's `native` cost |
| `helper` | the query says *Legalizable* by a helper of the IR library (`LibraryLegalization`) | the operation's `helper` cost (call, plus body once per module) |
| `original` | always; it was the input | straight-line code as the sum of its operations' costs; a loop by the loop formula of `CostFormulas`, its trip count from `CountFact` or the profile's `unknownTripCount` |

- Legality comes from the levels *Representable*, *Native*, *Legalizable* and *Observable* of ADR 0302.
  *Feasible* (resources, [#2202](https://github.com/Hawkynt/Polypiler/issues/2202)) removes forms that
  do not fit. Only what remains is priced.
- `ICostModel.Choose` of the profile ranks the remaining forms by the objective of `--opt`. A tie keeps
  the order native, helper, original.
- A profile without a cost profile ([#2201](https://github.com/Hawkynt/Polypiler/issues/2201) ships the
  first) selects `native` when it is offered and otherwise `original`, never a helper over the original
  code.
- Selection replaces the alternative by the chosen part. After `Lower`, no alternative remains, and
  every backend's `Check` refuses one that does (`PLY0102`).
- An operation for which no form survives is `PLY0102`, as today.

### 4. Analyses see the recovered operation, whatever is selected later

Analyses that run between recognition and legalization take their value facts from the chosen part:
range, known bits, demanded bits and the effect query. `PopCount(u32) ∈ [0, 32]` holds whether the
emitted code is a `popcnt`, a helper or the original loop. The proof that made the alternative showed
both parts equal, so a fact about one is a fact about the other.

### 5. Rule sweeps after legalization pass through selection

Step C of #2162 runs the rules again on the functions the module passes changed and then legalizes
them again. Under this record those rules are ungated as well. A recovered operation they produce is an
alternative, and the second `Lower` selects it like any other. The sweeps therefore need no gate for
legality. This record does not change step C.

### 6. Remarks

- Recognition reports what it recovered, as today: an applied remark, or a refusal with its reason code.
- Selection reports one `Information` remark per decision, in the cost model's format
  (`CostModel.FormatDetail`):

  ```text
  selected original for RotateLeft of u32 in 'F': cost original 3 vs helper 14
  ```

- A profile without a cost profile reports `cost: no profile` in place of the scores.
- The refusal code `target-capability` stays, for selection only. Selection uses it when the profile
  cannot represent an operation in any form (ADR 0302, *Representable*).
- The opt report therefore says separately what was recovered and what was emitted.

### What may never change

- No rewrite and no selection may change observable behaviour (PRD §17.1, §4.5).
- The original code is a valid selection whenever it was the input. Selection can therefore always
  fall back to it, and recognition can never make a translation impossible that was possible without it.
- A selection never weakens the compatibility contract of ADR 0014. A form that loses a dimension the
  contract keeps is not *Observable* (ADR 0302) and is not offered.

## Consequences

| Issue | What it does under this record |
| --- | --- |
| [#2194](https://github.com/Hawkynt/Polypiler/issues/2194) | the alternative nodes, their verifier, interpreter and format; the original recorded where a replacement is committed; backends refuse an alternative |
| [#2200](https://github.com/Hawkynt/Polypiler/issues/2200) | the probe moves to `BackendCapabilityQuery`, which `translate` asks; `RuleTarget.Legalized` is what it is compared with |
| [#2195](https://github.com/Hawkynt/Polypiler/issues/2195) | `ImplementationSelection` in every backend's `Lower`; the selection remarks |
| [#2196](https://github.com/Hawkynt/Polypiler/issues/2196) | `RuleContext.Lacks` and `RuleTarget.Native` leave the `Rules` stage; rule tests need no profile |
| [#2162](https://github.com/Hawkynt/Polypiler/issues/2162) | step C unchanged; its sweeps select through the second `Lower` |

Golden outputs at `--opt default` change only where the cost model chooses differently than the gate
did. #2195 and #2196 list each change with its selection remark.

Rejected: option A, because it hides recovered operations from every analysis on exactly the targets
where knowing them matters most. Option B, because it keeps a gate after all and still never weighs
the original code against the helper.

Related: [semantic recovery](../architecture/SEMANTIC-RECOVERY.md) · [pipeline](../architecture/PIPELINE.md) ·
[targets](../architecture/TARGETS.md) · [ADR 0302](0302-capability-levels.md).
