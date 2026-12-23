# Recovery levels: what a lifter delivers, and undefined values

**Status:** specification. Levels 0 and 1 exist on `main` (`Polypiler.Core.BinaryFormats`,
`Polypiler.Core.MachineSemantics`); the lift into the data-flow IR and everything above it are planned
([#2222](https://github.com/Hawkynt/Polypiler/issues/2222), [#2223](https://github.com/Hawkynt/Polypiler/issues/2223), [#2224](https://github.com/Hawkynt/Polypiler/issues/2224), epic [#2218](https://github.com/Hawkynt/Polypiler/issues/2218)). See [MachineIR](MACHINE-IR.md), [IR levels](IR.md#ir-levels),
[semantic recovery](SEMANTIC-RECOVERY.md), [ADR 0015](../adr/0015-ir-levels.md), the DIR representation record of [#2205](https://github.com/Hawkynt/Polypiler/issues/2205)
and [ADR 0200](../adr/0200-fact-confidence.md).

Machine code is recovered **progressively**: each level adds structure that the level below can only
state, and each level is a complete, compilable program on its own. Recovery stops at the highest
level it can prove and emits from there; it never needs a higher level to compile. The objective is
the most abstraction that can be proven, not the original author's intent, which is unknowable.

```mermaid
flowchart LR
  L0["Level 0<br/>physical instructions"] --> L1["Level 1<br/>state transitions<br/>(MachineIR)"]
  L1 --> L2["Level 2<br/>data flow<br/>(BIR in DIR)"]
  L2 --> L3["Level 3<br/>variables, loops,<br/>functions, arrays"]
  L3 --> L4["Level 4<br/>semantic operations"]
  L4 --> L5["Level 5<br/>algorithmic structures"]
  L1 -. "stop: emulate" .-> Out["emit from the level reached"]
  L2 -. "stop: structure" .-> Out
  L3 -. stop .-> Out
  L4 -. stop .-> Out
  L5 --> Out
```

## The rules every level keeps

- **The source semantics bound every level.** A level never assumes more than the machine defines:
  no value for a flag the instruction leaves undefined, no ordering a device cannot observe made
  away, no alias excluded without a fact.
- **Facts drive rewrites by their status** ([ADR 0200](../adr/0200-fact-confidence.md)): `Proven` anywhere; `Guarded` only
  inside the region its check dominates; `Assumed` (calling conventions, ABI, contracts) where the run
  authorises its source; `Observed` (a trace, a profile) only to justify building a guarded region;
  `Hypothesised` (a name, a likely type) never.
- **The fallback is always the level reached.** A level that cannot prove its step leaves the code as
  the level below states it. Emulated or interpreted output never counts as recovered in a capability
  report.

## Level 0 — physical instructions

- **Input:** bytes of a `BinaryImage` and an ISA profile.
- **Output:** decoded instructions with their addresses, lengths and operands (`IDisassembler`).
- **Facts it may use:** the image's format (sections, entry points, relocations) as `Proven`; a symbol
  table or debug information as `Assumed` with its source.
- **Never assumes:** that bytes are code because they follow code, that a computed jump has only the
  targets seen so far, or that code is not written at run time.
- **Fallback:** an emulator or an embedded interpreter of the machine runs the image unchanged. This
  is emulation, and the capability report says so.

## Level 1 — explicit state transitions

- **Input:** level 0 instructions.
- **Output:** [MachineIR](MACHINE-IR.md): each instruction expanded into register, flag and memory reads and
  writes, traps and transfers (`IInstructionSemantics`), verified by `MachineVerifier`, with
  `FlagUndef` where the instruction leaves a flag undefined.
- **Facts it may use:** the instruction semantics of the ISA (`Proven`); the effect channels of
  `MachineEffects` ([ADR 0012](../adr/0012-ir-effect-model.md)).
- **Never assumes:** a value for an undefined flag, a target of an unresolved indirect transfer, or
  that a memory access touches no device.
- **Fallback:** `MachineInterpreter` runs it; a backend may emit it instruction by instruction with
  registers and flags as storage.

## Level 2 — data flow

- **Input:** level 1 MachineIR of a routine and its `MachineInterface` (the registers and flags it
  reads before writing, and those it writes).
- **Output:** BIR — DIR with machine operations allowed (the DIR representation record of [#2205](https://github.com/Hawkynt/Polypiler/issues/2205)): root registers and flags
  are SSA values, `FlagUndef` is `undef`, loads and stores keep their region channels, an
  `IndirectJump` keeps its known targets or stays unresolved, traps keep their kind; the interface
  becomes parameters and results ([#2222](https://github.com/Hawkynt/Polypiler/issues/2222)).
- **Facts it may use:** dominance and liveness of DIR ([#2211](https://github.com/Hawkynt/Polypiler/issues/2211)); flag computations no later instruction
  or exit observes may be removed ([#2223](https://github.com/Hawkynt/Polypiler/issues/2223)).
- **Never assumes:** that a flag is unobservable when an interrupt, a device or an exit may read it;
  that two accesses do not alias without a region fact.
- **Fallback:** structure the DIR back into the tree ([#2209](https://github.com/Hawkynt/Polypiler/issues/2209)), registers as locals and irreducible
  regions through a dispatch loop, and emit that.

## Level 3 — variables, loops, functions, arrays

- **Input:** level 2 BIR.
- **Output:** DIR whose values are grouped into variables, with natural loops, recovered functions
  and calling conventions, and memory ranges recognised as arrays or records — structured into the
  tree as loops and conditionals where the graph is reducible.
- **Facts it may use:** a calling convention as `Assumed` with its source; an array's bounds and
  stride only as `Proven` from the code (or `Guarded` behind a check).
- **Never assumes:** that the stack pointer is balanced across a call without a proof or a
  convention, that a memory range is private to a routine, or that a loop's trip count is what a
  trace showed (that is `Observed`).
- **Fallback:** level 2.

## Level 4 — semantic operations

- **Input:** level 3.
- **Output:** the operations of the shared vocabulary in place of the sequences that compute them:
  wide additions from carry chains, rotates, population counts, byte swaps, copies and fills — the
  algorithmic level AIR of [ADR 0015](../adr/0015-ir-levels.md), recognised independently of the target.
- **Facts it may use:** whatever proves the rewrite exact, by status; a `Guarded` fact only inside its
  region, with the original sequence as the fallback in the other arm.
- **Never assumes:** that an intermediate state is unobservable unless no interrupt, device or later
  read can see it; that a decimal-mode flag is clear.
- **Fallback:** level 3, with the original sequence.

## Level 5 — algorithmic structures

- **Input:** level 4.
- **Output:** whole algorithms: a table-driven CRC, a sort, a search, a map or reduction over an array,
  a stencil — recognised by the recognition rules and the catalogue, with proof obligations.
- **Facts it may use:** as level 4; a name from the catalogue is `Hypothesised` until its proof holds.
- **Never assumes:** that code is the algorithm it resembles without the proof.
- **Fallback:** level 4.

## Undefined values

Three different things are called "undefined". They are not interchangeable.

| Kind | Meaning | Written | Example |
| --- | --- | --- | --- |
| `undef` | Any value of its type, and each use may see a different one. Using it is not an error; it gives no information. | the DIR value `undef.<type>` | the x86 `AF` after `AND`, or `N`, `V` and `Z` of the NMOS 6502 after `ADC` in decimal mode: MachineIR writes `FlagUndef`, the lift makes it `undef.bool` |
| `poison` | A value that taints everything computed from it; observing it (a branch on it, a store a device sees, a return the caller reads) is where the source semantics decide: a trap where they say so, otherwise the observation is itself undefined. | the DIR value `poison.<type>` | a computation a pass speculates above the check that guarded it — a division moved above its divisor-is-not-zero test: on the path where the test fails the quotient is `poison`, harmless because that path never observes it |
| `freeze` | Turns `undef` or `poison` into one arbitrary but fixed value, the same at every use. It is how a level that must branch on or store a possibly-undefined value makes the result deterministic. | `freeze v` | a lifted routine that returns a flag the last instruction left undefined: the result is `freeze undef.bool`, one value the caller sees consistently |

**Immediate undefined behaviour is not a value.** The `[undefined]` overflow contract of
[#122](https://github.com/Hawkynt/Polypiler/issues/122) (signed overflow in C, a shift by the width or more, division by zero where the source leaves it undefined) means that the
program has no defined behaviour from that operation on; the reference interpreter stops with
`UndefinedBehaviourReached`. A lifter never produces it from machine code: a machine defines what its
instructions do, so the lift writes the defined result (a wrapped sum, a masked shift) or `undef` for
what the ISA leaves open. `[undefined]` enters only from a source profile that declares
`undefinedOverflow`.

| From | Becomes |
| --- | --- |
| MachineIR `FlagUndef` | `undef.bool` for that flag in DIR |
| A register an instruction leaves unspecified | `undef.<width>` |
| A read of a register or flag no path writes before the routine starts | a parameter of the routine (its `MachineInterface` input), never `undef` |
| #122's `[undefined]` contract | an operation attribute, not a value: the operation keeps the contract, and its out-of-range case is `UndefinedBehaviourReached` |
| A value that must be observed but may be `undef` or `poison` | `freeze` before the observation |

No level ever gives `undef` a value it does not have: a pass may choose any value for an `undef` use
(that is what it means), but must not assume that two uses see the same one unless they share a
`freeze`.

## Example: two 6502 byte additions

```
CLC
LDA lo1
ADC lo2
STA lo3
LDA hi1
ADC hi2
STA hi3
```

At level 2 these are SSA values: `A`, `C`, `N`, `V`, `Z` per instruction, two loads, one add with carry
per byte, two stores. Level 4 may replace them by one `AddWrapping<u16>` of the two byte pairs only if
all of these hold:

1. **Decimal mode is off, or modelled.** `ADC` adds in BCD when `D` is set. Either the code proves
   `D == 0` (a `CLD` that dominates and nothing that sets `D` in between), or recovery builds the guard
   of [ADR 0200](../adr/0200-fact-confidence.md): `if (D == 0) { AddWrapping<u16> } else { the original ADC sequence }`, where
   `D == 0` is `Guarded` in the then-arm only.
2. **The bytes do not alias other observed state.** `lo3`/`hi3` do not overlap `lo1`, `hi1`, `lo2`,
   `hi2` in a way that the first store changes an operand of the second add, and none of the six
   addresses is a device register.
3. **The carry and the flags are unobservable afterwards.** No later instruction, exit or interrupt
   handler reads `C`, `N`, `V` or `Z` as these instructions left them ([#2223](https://github.com/Hawkynt/Polypiler/issues/2223) removes them when
   that is shown).
4. **No interrupt or device observes the intermediate state.** Between the two stores memory holds a
   half-updated 16-bit value; that is invisible only when interrupts are off over the sequence or no
   handler reads the bytes, and no device watches them.

When all four hold the result is `AddWrapping<u16>` ([#2224](https://github.com/Hawkynt/Polypiler/issues/2224)). When the flags are observable but the
rest holds, it is `AddWithCarry` per byte with the carry as a value. Otherwise the original loads, adds
and stores stay, at level 2.
