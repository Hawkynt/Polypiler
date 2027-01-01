# ADR 0014 — The compatibility contract: which observable behaviour a translation keeps

Area: foundation

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-07 |
| Issue | [#1999](https://github.com/Hawkynt/Polypiler/issues/1999) |
| Requirements | [PRD §17.1](../prd/05-semantics-and-recovery.md#s17-1), [§17.2](../prd/05-semantics-and-recovery.md#s17-2) |
| Builds on | [ADR 0005](0005-floating-point-tolerance.md) (floating-point tolerance), [ADR 0012](0012-ir-effect-model.md) (the effect model) |

## Question

PRD §17.1 lets a rewrite replace an operation only if it keeps "the declared observable behaviour of
the selected source profile". No type in the code says what that behaviour is. It is spread over the
command-line options, the trap values of the IR, ADR 0005's tolerance and MachineIR's observable
trace. As a result, every optimization decides for itself what "equivalent" means: whether exception
types, effect order, access widths or timing count.

Merging byte stores is the first rewrite where the answer depends on the program. For an ordinary
array, one 32-bit store in place of four byte stores is the same program. For a device register, a
memory-mapped frame buffer or a retro target, it is a different program. Which observable behaviour
does a translation keep, who says so, and how does a rewrite ask?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Per-rule switches | each rule that could change something observable has its own option | Every new rule adds an option. Nobody can say in one word what a translation keeps, and the choices do not compose: switching off store merging leaves load merging on. |
| B. A contract of dimensions, chosen by level | one record lists the dimensions of PRD §17.2 that a translation keeps; a level names a set of them; a rewrite asks whether the dimension it changes is kept | One question for every rule, one option for the user, and a note that names the contract when a rewrite is refused. A dimension that no level frees yet costs nothing. |
| C. Infer it from the program | a store is width-exact when it reaches a device, otherwise free | This is needed as well, and ADR 0012's `Device` resource already carries it. But the IR of a source language cannot see that an array is a frame buffer. The user must be able to say so for the whole translation. |

## Decision

**B, with C kept for the effect query.**

### 1. The dimensions

`CompatibilityContract` (in `Polypiler.Core.IR`) keeps a subset of seven dimensions:

| Dimension | What is kept |
| --- | --- |
| `Results` | the return values and the output |
| `Traps` | the kind and the order of every trap and language-defined exception |
| `MemoryAtEffects` | the contents of memory wherever an effect can observe them: a call, a host operation, a trap |
| `ExternalEffects` | every effect on ADR 0012's resources, and their order |
| `AccessWidths` | the width of every memory access: a byte store stays a byte store |
| `Timing` | the timing of the instructions |
| `FloatingPoint` | floating-point results, within the tolerance ADR 0005 grants an operation |

### 2. The levels

| Level | Keeps | `--compat` |
| --- | --- | --- |
| `semantic` | `Results`, `Traps`, `MemoryAtEffects`, `ExternalEffects`, `FloatingPoint` | the default |
| `hardware` | `semantic`, and `AccessWidths` | accepted |
| `timing` | everything | reserved: a usage error until a backend can keep timing |

`semantic` is what the source language defines. A volatile or device access keeps its order and its
width at every level, because ADR 0012 marks it volatile. The contract decides about ordinary memory.

### 3. How a rewrite asks

A rule calls `RuleContext.Forbids(id, dimension)` once it has a replacement and before it applies it.
If the contract keeps the dimension, the rule does not apply. A refusal remark with the reason code
`contract` (#1998) then names the rule, the site, the contract and what it keeps, and `--explain-opt`
prints it:

```text
O0141 not applied (contract): 'F' statement 1: the hardware compatibility contract keeps the width of every memory access
```

The question is asked only after the rule has recognized its pattern, so a refusal is reported only
where the rule would otherwise have fired.

A rule that replaces memory accesses asks about the accesses themselves (step 2). The effect query of
ADR 0012 answers with the contract: `VolatileContract.MayResize(effects, contract)` and
`VolatileContract.MayReorder(first, second, contract)`.

- A volatile or device access keeps its width and its order at every level.
- An access of ordinary memory keeps its width where the contract keeps `AccessWidths`.
- Code that touches no storage has no width to keep.
- Every available level keeps memory at effect points and the order of external effects, which the
  effect model keeps already, so a reordering is allowed exactly where the effect model allows it.
  Under `hardware`, the strictest available level, no device access moves past another access.

O0140 and O0141 call `RuleContext.MayResize(id, accesses)` with the summary of the loads or stores
they would replace (`IrEffectTable.Statements`). A refusal for a volatile access is reported as
`O0141 not applied: a volatile access keeps its width` with the reason code `volatility`, and a refusal
by the contract as above, with the reason code `contract`.
The passes over the legalized module move only pure code and drop only removable code. The effect
model keeps both under every contract, so those passes need no question of their own.

### 4. Where it comes from

`translate --compat <semantic|hardware>` chooses the level. `OptimizerOptions.Contract` carries it,
and every `RuleContext` of a run sees it. An unknown level is a usage error (`PLY0003`) that lists the
levels and names the reserved one. So is `timing` itself.

### 5. The default of a source language, floating point and the manifest

Every source language has a default contract. `translate` uses it when `--compat` is not given. Today
every source is a high-level language whose definition says nothing about access widths, so each one
defaults to `semantic`. A machine-code source, as `recover` will read it (#880), is the first that
could default to `hardware`.

The contract also carries the floating-point profile of ADR 0005, which `FloatingPoint` keeps results
to. That is `accurate` unless `--float strict` asks for bit-exact results.

The manifest records the contract as `compatibility`: the level, the floating-point profile and the
dimensions kept, in their order:

```json
"compatibility": {
  "level": "semantic",
  "floatingPoint": "accurate",
  "kept": ["results", "traps", "memoryAtEffects", "externalEffects", "floatingPoint"]
}
```

A manifest written before the contract was recorded has no `compatibility` and still validates.

`Traps` has no switch. Every level keeps the kind and the order of every trap, so no rule could be
freed by it. A rule that would move a trap does not fire at any level, as before. A looser trap level
needs its own decision.

## Consequences

- The work is three steps, each its own pull request:
  1. This record, the contract, `--compat`, and the two rules that change access widths. O0140
     (byte loads into one load) and O0141 (byte stores into one store) refuse under `hardware`.
  2. The effect query of ADR 0012 consults the contract, and so do the passes that reorder memory or
     I/O. Under the strictest available level, no device access is reordered.
  3. A default per source language, the floating-point profile of `--float` in the contract, and the
     contract in the manifest (decision 5). This step comes before step 2, which waits for the
     volatile and device accesses of #146.
- A dimension that every level keeps (`Results`, `Traps`, ...) is still asked by name. When a looser
  level arrives later, such as an approximating floating-point mode, the rules that ask already
  follow it.
- The default does not change any translation. No golden file changes.
