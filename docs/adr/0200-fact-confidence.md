# ADR 0200 — Fact confidence: Guarded and Observed, each scoped to where it holds

Area: analysis

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2219](https://github.com/Hawkynt/Polypiler/issues/2219) |
| Requirements | [PRD §4.6](../prd/02-core-architecture.md#s4-6) (inference states, guarded paths with a valid fallback) |
| Builds on | #1998 (`FactStatus`: `Proven`, `Assumed`, `Hypothesised`), [ADR 0012](0012-ir-effect-model.md) (what a guard may not move across) |
| Sourcing | rung 3: PRD §4.6 |

## Question

A fact has a status (`FactStatus`, #1998): `Proven` drives any rewrite, `Assumed` drives a rewrite where
the run authorises its source, `Hypothesised` drives nothing. Two kinds of fact fit none of them:

- **A fact that holds only behind a runtime check.** Lifted 6502 code may be compiled twice: once for
  the decimal flag clear, behind `if (D) fallback`, and once as it is. Inside the fast copy "D is clear"
  is as good as proven. Outside it, it is not known at all. `Proven` would let it leak past the check.
  `Assumed` would make it the user's word, which it is not.
- **A fact seen in a profile or a trace.** A branch was never taken in a trace, or a pointer was always
  aligned. That is evidence, not proof. It may justify building a guarded copy, but never a rewrite of
  the only copy.

PRD §4.6 names `Guarded` among the inference states and demands that "guarded paths must keep a valid
fallback". The guarded-version optimizations (O0066 #778, O0369, O0370, O0441) each describe their guard
in their own words. What statuses does a fact have, where does each hold, and which may drive a rewrite?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Keep three statuses | a guarded fact is `Proven` in the copy that a pass builds; an observed one is `Hypothesised` | Nothing records that the fact holds only in the copy. A later pass that moves code out of the guarded region carries a fact with it that no longer holds there. An observed fact and a guessed name are indistinguishable, so a profile can never justify a guarded version. |
| B. Add `Guarded` and `Observed`, give every fact a scope | `Guarded` holds inside the region its check dominates and nowhere else; `Observed` only justifies building such a region | One rule decides where a fact may be used. A fact cannot leak out of its region, and an observation cannot drive an unguarded rewrite. |
| C. Add a status per source (`Contractual` for ABI facts, `Profiled`, `Traced`, …) | one status for each place a fact comes from | The status grows with every source. ABI and calling-convention facts are already `Assumed` with a named source, and the rewrite rule for them is the same. |

## Decision

**B.** Five statuses, two of them new, and a scope on every fact.

### 1. The statuses

| Status | Meaning | Holds where | May drive |
| --- | --- | --- | --- |
| `Proven` | shown by the IR, by a proof or by a checked certificate | everywhere the fact's variable is read | any rewrite |
| `Guarded` (new) | proven inside a region that a runtime check of the fact dominates; the check and the fallback taken when it fails are named | inside its scope only; outside it the fact is unknown | a rewrite inside its scope |
| `Assumed` | taken on trust from an option or a contract | everywhere | a rewrite, where the run authorises its source |
| `Observed` (new) | seen in a profile or a trace | nowhere as a fact | no rewrite; it may justify building a guarded version, inside which the same fact is `Guarded` |
| `Hypothesised` | guessed, such as a name or a likely type | nowhere as a fact | nothing; it is for naming and presentation |

**Contractual facts stay `Assumed`.** A calling convention, an ABI or a contract of a foreign
function is an assumption with an authorised source (`OptimizerOptions.Authorised`), as #1998
decided. A new status would follow the same rewrite rule under another name. There is no
`Contractual`.

### 2. The scope

Every fact has a **scope** (`IrValueFact.Scope`, added by #2220): the region of the program in which it
holds.

- A `Proven`, `Assumed`, `Observed` or `Hypothesised` fact has the whole function as its scope. That is
  today's meaning.
- A `Guarded` fact's scope is the region its check dominates: on the tree, the then-arm of the `if`
  that tests it; on DIR, the blocks the check's successor dominates. The fact names the guard site (the
  statement or block that holds the check) and the fallback (the arm or block taken when the check
  fails).

A fact may drive a rewrite at a program point only when the point lies in its scope. Outside the scope
the fact does not exist. A rewrite there is the same rewrite as without the fact. A pass that moves code
out of a guarded region (hoisting, merging the two copies, inlining a callee whose fact was guarded in
its caller) drops the `Guarded` facts of what it moves. A pass that duplicates a guarded region copies
the scope with it.

The guard itself is code like any other. It reads what the fact is about, so the rules of ADR 0012 and
[ADR 0016](0016-effect-dependencies.md) keep every write of that state on the same side of the
check. A check of the decimal flag never moves across an `SED`. The fallback is the original code, unchanged, so the region is valid on every
input: the guarded copy is taken only when its fact holds, the fallback otherwise.

### 3. The order for rewrites

A rewrite that needs a fact takes the strongest one it finds:

`Proven` ≥ `Guarded` (in its scope) ≥ `Assumed` (with an authorised source)

`Observed` and `Hypothesised` drive nothing directly. `Assumed` ranks below `Guarded` because a guard is
checked on every run and an assumption is not. An assumption the user authorised may still drive a
rewrite that no guard protects, which is what authorising it means.

### 4. Remarks

A remark that a fact enabled names the fact's status. For a `Guarded` fact it also names the guard site:
`guarded:<site>`, as in `O0601 applied: f:12: AddWrapping<u16> [fact: D=0 guarded:f:3]`. A rewrite
refused because the fact is out of scope reports the reason `proof` with the detail
"fact '<name>' is guarded at '<site>' and not in scope here" (#2220). An `Observed` fact that justified a
guarded version names its source, the profile or the trace, in the remark of the optimization that built
the version.

### 5. Examples

**`Proven`.** `x = y & 0xFF` gives `x` in `[0, 255]` by the IR itself. It holds wherever `x` is read and
may narrow `x` to `u8` anywhere.

**`Guarded`: the decimal flag.** A lifted 6502 add chain `CLC; LDA lo1; ADC lo2; …` is a 16-bit wrapping
add only when the decimal flag is clear. Recovery builds:

```
if (D == 0) {
  r = AddWrapping<u16>(a, b)      ; the fact D == 0 is Guarded, scope: this arm, guard site: the if
} else {
  …the original ADC sequence…     ; fallback: the BCD behaviour, exact
}
```

Inside the then-arm, `D == 0` may drive the recovery of O0601 (#2224). In the else-arm and after the
`if` it is unknown.

**`Assumed`: a calling convention.** `cdecl` passes its first argument at `[esp+4]`. That is an
assumption with the source `abi:cdecl`. It drives the recovery of a parameter only when the run
authorises `abi:cdecl`.

**`Observed`: a branch profile.** A profile of 10 000 runs never took the overflow branch of a loop.
That is an `Observed` fact with the profile as its source. It may justify a version of the loop without
the overflow path, guarded by a check of the loop bound and falling back to the original loop. Inside
that version, "no overflow" is `Guarded`. It never deletes the branch from the only copy.

**`Hypothesised`: a name.** A lifted function whose body matches a string-length loop is probably
`strlen`. It may be named so in the output. No rewrite may rely on it.

## Consequences

- #2220 adds `FactStatus.Guarded`, `FactStatus.Observed`, `IrValueFact.Scope` and an `Enables` that takes
  the program point; `RuleContext.Definition` and the fact facade honour the scope.
- The guarded-version optimizations (O0066 #778, O0369, O0370, O0441) state their guard as a `Guarded`
  fact with a scope, instead of each describing it on its own.
- Profile collection (#1272) produces `Observed` facts and nothing stronger.
- [PIPELINE.md](../architecture/PIPELINE.md) lists the five statuses.
