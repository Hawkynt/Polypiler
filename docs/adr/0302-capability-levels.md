# ADR 0302 — Six capability levels: representable, native, legalizable, profitable, feasible, observable

Area: legalization

| | |
| --- | --- |
| Status | proposed |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2198](https://github.com/Hawkynt/Polypiler/issues/2198) (epic [#2197](https://github.com/Hawkynt/Polypiler/issues/2197)) |
| Requirements | [PRD §4.8](../prd/02-core-architecture.md#s4-8), [§17.1](../prd/05-semantics-and-recovery.md#s17-1), [§21.3](../prd/05-semantics-and-recovery.md#s21-3) |
| Builds on | [ADR 0014](0014-compatibility-contract.md) (the compatibility contract), [ADR 0301](0301-runtime-synthesis.md) (runtime synthesis), [ADR 0400](0400-recognition-and-selection.md) (recognition and selection) |

## Question

"Does the target have X?" means six different things, and Polypiler answers them in five places:

- `RuleTarget.Legalized`, a probe of the backend's legalization, says whether a form is native.
- Each backend's capability table (`CSharpCapabilities`, the JavaScript `Library/*.cs`) says which
  profile has an API or a language feature first.
- `LibraryLegalization` says whether a helper of the IR library exists.
- `CostModel.IsAvailable` says whether a cost profile lists a form.
- Nothing answers for resources.

PRD §21.3 wants capabilities to be "constraints and alternatives, not a monolithic yes/no".
Selection ([#2195](https://github.com/Hawkynt/Polypiler/issues/2195)), the capability query
([#2200](https://github.com/Hawkynt/Polypiler/issues/2200)) and the resource check
([#2202](https://github.com/Hawkynt/Polypiler/issues/2202)) need one vocabulary first. Which questions
are there, which are legality and which preference, and which component answers each?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. One yes/no per operation | a profile has an operation or not (today's probe) | Cannot tell a helper from native support, so a capability report would present a helper as native. Has no place for cost, resources or the contract. |
| B. One ordered scale | native > legalizable > emulated > unsupported, one value per operation | Reports better, but merges independent questions. A native form can break a ROM limit, and a cheap form can lose a trap the contract keeps. A scale cannot say both. |
| C. Separate levels, each answered by one component | six questions, each with its own answer and owner. Legality is the conjunction of the legality levels, preference is a separate ranking, and resources are a constraint applied before ranking | Each pass asks the question it means. The levels never imply one another. One query type (#2200) carries them. |

LLVM GlobalISel's split into legalization, register-bank selection and instruction selection was read
as background: legality and preference are separate steps there too. No code was taken.

## Decision

**C.** An *operation* is an IR operator at its types (an `IrIntrinsicOp`, `IrBinaryOp` or `IrUnaryOp`
with operand and result types, or a statement such as a volatile store). A *form* is one way of
computing it: `native`, `helper`, `sequence` or `original` (ADR 0400).

### Representable

The target can express the semantics at all, in any form: as written, through a helper, through a
sequence or through an emulation the backend owns.
- Answered by: the backend's legalization together with its check. An operation the backend refuses
  in every form is not representable.
- Example: `u64` arithmetic on ES5 is representable through `{ hi, lo }` limbs (O0075). A volatile store
  in Batch is not: Batch has no memory a store could keep volatile.
- Failing it: the operation is `PLY0102`, reported with the refusal code `target-capability`. It is
  the `RejectWithDiagnostic` outcome of PRD §17.1.

### Native

A form of the target's language or ISA computes the operation directly: an operator, a built-in or a
standard-library call that the target guarantees.
- Answered by: the capability query (#2200). It probes the backend's `Lower` and `Check` with a function
  that only computes the operation, which is today's `RuleTarget.Legalized` probe moved out of
  `Polypiler.Core.Recognize`. The backend's capability table is what the probe reads.
- Example: `RotateLeft` of `u32` is native on .NET Core 3.0 and later (`BitOperations.RotateLeft`).
  On ES5 it is not.

### Legalizable

A helper of the IR library or a sequence of other native operations computes the operation.
- Answered by: the capability query, from `LibraryLegalization`'s helper index and the sequence
  legalizations (`SequenceLegalization`, `WideIntegerLibrary`). The answer names the helper or the
  sequence.
- Example: `RotateLeft` of `u32` on ES5 is legalizable by the helper `RotateLeft32`. `u64` addition on
  ES5 is legalizable by the limb sequence of O0075.

### Profitable

Among the forms that are legal and feasible, the cost profile ranks this one best for the objective.
- Answered by: the profile's `ICostModel` (`Choose`, objectives Speed, Size, Memory and Balanced; #155).
- It is a preference, never a legality: a form that is not profitable is still correct, and the cost
  model never decides legality. A form the cost profile does not list is not offered (`IsAvailable`).
  This only restricts what is ranked.
- Example: on ES2022 the shift pair of a rotate costs less than a call of `RotateLeft32`, so the
  original form is the profitable one.

### Feasible

The chosen forms fit the profile's hard limits: RAM, ROM, stack, table size, line length and
environment space.
- Answered by: the resource check (#2202, `ResourceCheck`, diagnostic `PLY0518`) from the limits of
  the profile (the *Resource limits* dimension of [TARGETS.md](../architecture/TARGETS.md)).
- It is a constraint, never a cost term. An infeasible form is removed before ranking, and no amount of
  speed buys it back. A module that cannot be made feasible is refused with the resource and the
  amount, and nothing is written.
- Example: a popcount helper with a 256-byte table does not fit a profile whose `tableBytes` is 128. On
  a profile with 2 KB of ROM, a 4 KB lookup table is infeasible however fast it is.

### Observable

The form keeps every effect the compatibility contract observes (ADR 0014): results, trap kind and
order, memory at effect points, external effects and, where kept, access widths and timing.
- Answered by: the effect query of ADR 0012 under the contract (`VolatileContract`), asked by the
  capability query for the form's effects against the operation's.
- Example: a volatile store that a target could only write as part of a wider store is not
  observable-preserving under any contract. A division whose native form traps differently from the
  source keeps `Traps` only through a guarded sequence.

### Legality, preference and constraint

- **Legality** is Representable, Native or Legalizable, and Observable. A form is legal when it is
  native or legalizable and keeps what the contract observes. The operation must be representable for
  any form to exist.
- **Preference** is Profitable. It ranks only legal, feasible forms.
- **Constraint** is Feasible. It filters legal forms before ranking.

A level never upgrades another:
- native never implies observable-preserving;
- profitable never implies feasible, and feasible never implies profitable;
- legalizable never implies native, and a capability report never shows a helper as native support.

### The outcomes of PRD §17.1 and #259

| Outcome (PRD §17.1) | Levels |
| --- | --- |
| `MapNative` | Native, Observable, Feasible; chosen by Profitable |
| `GenerateHelper` | Legalizable by a helper, Observable, Feasible; chosen by Profitable |
| `PreserveABI` | Native at the ABI boundary: the form keeps the call convention the ABI dimension names (Observable for the boundary) |
| `Emulate` | Representable only through an emulation the backend owns, never Native. The capability report states it as emulated |
| `DeferredResolution` | Representable, with the form resolved at link or run time (an external binding); Feasible is checked against what is known |
| `RejectWithDiagnostic` | not Representable, or no legal form is Feasible: `PLY0102` or `PLY0518` |

The legalization driver of [#259](https://github.com/Hawkynt/Polypiler/issues/259) and
[#954](https://github.com/Hawkynt/Polypiler/issues/954) applies these outcomes. It asks the capability
query, never a table of its own.

### The outcomes of runtime synthesis (ADR 0301)

ADR 0301 decides per required *feature* (a class, a closure, a 64-bit integer); this record decides per
*operation* and *form*. The two vocabularies meet like this:

| ADR 0301 outcome | Levels |
| --- | --- |
| native | Native |
| eliminated by proof | none asked: the feature is gone before any level applies |
| synthesized | Legalizable, the synthesized IR being the helper or sequence |
| emulated | Representable only; never Native or Legalizable in a capability report |
| refused | not Representable |

Within a synthesized feature, the forms of each operation are still ranked by Profitable and
filtered by Feasible.

### Components and names

| Level | Component | Kind |
| --- | --- | --- |
| Representable | `ITargetCapabilityQuery.Representable` over the backend's `Lower` and `Check` | legality |
| Native | `ITargetCapabilityQuery.Native` (`BackendCapabilityQuery`, the probe) | legality |
| Legalizable | `ITargetCapabilityQuery.Legalizable`, which names the helper or sequence | legality |
| Profitable | `ICostModel.Choose` of the profile | preference |
| Feasible | `ITargetCapabilityQuery.Feasible`, which delegates to `ResourceCheck` | constraint |
| Observable | `ITargetCapabilityQuery.Observable` over the effect query and the contract | legality |

- #2200 names the query `ITargetCapabilityQuery` in `Polypiler.Core.Legalize`, and its answer for one
  operation `CapabilityLevel` (`Unrepresentable`, `Native`, `Legalizable`). Profitable and Feasible
  stay questions of their own and are not values of `CapabilityLevel`, because they concern forms in
  context, not the operation alone.
- `PLY0518` (resource limit exceeded) is assigned to #2202.

## Consequences

- #2200 builds the query, #2201 the first cost profiles, and #2202 the resource check. #2195 asks all
  three in that order: legality, then feasibility, then cost.
- The capability report (`polypiler capabilities`) reports native, helper and emulated support as
  different levels.
- #750, #770 and #772 state their axes in these levels: dialect and platform, resource ceilings, and
  CPU features.
- [TARGETS.md](../architecture/TARGETS.md) explains the levels for contributors. This record is the
  decision.

Rejected: option A, because it cannot tell a helper from native support. Option B, because it merges
independent questions, so a native form that breaks a ROM limit would rank above a helper that fits.

Related: [targets](../architecture/TARGETS.md) · [ADR 0400](0400-recognition-and-selection.md) ·
[ADR 0014](0014-compatibility-contract.md) · [ADR 0012](0012-ir-effect-model.md).
