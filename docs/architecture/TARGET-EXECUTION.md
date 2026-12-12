# Target execution: the decisions that place a program on a target

**Status:** architecture contract; TIR is not yet a checked legality set. Today each backend takes the
decisions below inside its emitter. [#2237](https://github.com/Hawkynt/Polypiler/issues/2237) (storage
slots from liveness) is the first to move into the middle end, and
[#2234](https://github.com/Hawkynt/Polypiler/issues/2234) moves the integer arithmetic of the DOS Batch
profile. No target is described here as supporting anything it does not support on `main`.

[ADR 0015](../adr/0015-ir-levels.md) names the Target IR (TIR): the module after the target's execution
decisions are taken. It is a legality set over the semantic tree and DIR, not a dialect: the operations
keep their meaning, and TIR only promises which operations, types and storage a module contains. This
guide states which decisions TIR fixes, in which order, what each one reads, and what a backend has to
declare for it. It adds the *how* to the backend contract of [ADR 0301](../adr/0301-runtime-synthesis.md):
a backend declares primitives, representations, costs and output conventions. The middle end takes the
decisions from those declarations, and the backend prints the result.

The worked example at the end describes MS-DOS 6.22 `COMMAND.COM` as a virtual architecture. A target
without registers, memory or arithmetic is described with the same six decisions as a CPU.

```mermaid
flowchart TB
  M["Optimized module (SIR or DIR)"] --> I["Integer representation:<br/>native width, limbs"]
  I --> S["Storage:<br/>slots, cells, heap, allocation"]
  S --> V["Invocation:<br/>frames, arguments, return"]
  V --> E["Exceptions:<br/>native, tagged result, handler stack"]
  E --> P["Parallelism:<br/>threads, lanes, or sequential"]
  P --> A["Memory access:<br/>addressing, widths, ordering"]
  A --> T["TIR: legal for the profile"]
  T --> F{"Feasible?<br/>limits of the profile"}
  F -- "yes" --> B["Backend prints"]
  F -- "no" --> R["Refused with the limit named"]
  C["Inputs: capability levels,<br/>cost profile, limits"] -.-> I & S & V & E & P & A
```

## The inputs of every decision

Each decision chooses among forms using three inputs and nothing else:

- **Capability levels** ([ADR 0302](../adr/0302-capability-levels.md)). *Native*, *Legalizable* and
  *Observable* decide which forms are legal. *Representable* decides whether any form exists. The
  capability query ([#2200](https://github.com/Hawkynt/Polypiler/issues/2200)) answers them from the
  backend's declared primitives.
- **Cost** (*Profitable*). The profile's `ICostModel`, from `spec/targets/<language>/<profile>/cost.yaml`
  ([TARGETS.md](TARGETS.md#target-profile-is-a-tuple)), ranks legal, feasible forms. It never decides
  legality.
- **Limits** (*Feasible*). The *Resource limits* dimension of the profile (RAM, ROM, stack, table size,
  line length, environment space; [#2202](https://github.com/Hawkynt/Polypiler/issues/2202)) removes a
  form before ranking. No amount of speed buys an infeasible form back.

The semantics are fixed before any decision is taken: the compatibility contract
([ADR 0014](../adr/0014-compatibility-contract.md)) says what a run must keep. A decision chooses how
to keep it, never whether to.

## The order of the decisions

The decisions are taken in the order of the sections below. Each depends only on those before it:

1. **Integer representation** comes first, because every other decision stores, passes or compares
   integers: a frame slot, an address, an exception tag and a lock word are integers.
2. **Storage** needs the representation to know how many cells a value takes.
3. **Invocation** needs storage for its frames, arguments and return address.
4. **Exceptions** need invocation, because unwinding leaves frames.
5. **Parallelism** needs all four: a parallel region has its own frames, storage and first exception
   ([PARALLELIZATION.md](PARALLELIZATION.md)).
6. **Memory access** comes last, because its ordering rules depend on whether parallelism left more
   than one agent touching memory, and its widths on the representation.

A later decision never revises an earlier one. If a later decision finds no feasible form, the
module is refused with the limit named (the backend's capability code today, PLY0518 once
[#2202](https://github.com/Hawkynt/Polypiler/issues/2202) lands), and nothing is written.

## Integer representation

Fixes the representation of every integer type of the module on the target: native at its width, or
as limbs of a narrower native integer, and with which sign and overflow behaviour.

- **Inputs:** the widest integer the profile computes natively (*Native*); the limb libraries that
  cover what is missing (*Legalizable*): O0075's 32-bit limbs and the narrow limbs of
  [ADR 0303](../adr/0303-batch-runtime-primitives.md) at 8 or 4 bits; the cost of a library call
  against inlining; the size limits.
- **Decided by:** legalization (`IntegerLibrary`, `WideIntegerLibrary`, `NarrowIntegerLibrary`) from
  the backend's declaration of its representation (ADR 0301 §2). The arithmetic is synthesized as IR
  and keeps the IR's wrap, trap and shift rules ([ADR 0002](../adr/0002-numeric-contracts.md)).
- **TIR promises:** every integer operation that remains is one the profile computes natively; every
  wider one is a call of, or inlined from, the library.
- **COMMAND.COM:** no arithmetic at all. A value of up to 32 bits is eight hexadecimal digits, and every
  operation on digits is a table lookup (worked example below).

## Storage

Fixes where each value lives (a register, a named slot, a stack frame, a cell of addressable memory, a
heap object) and how storage is allocated and released.

- **Inputs:** the storage classes the profile has and their capacities (*Feasible*: registers, RAM,
  stack, environment space); which values escape or have their address taken (escape analysis,
  [ADR 0013](../adr/0013-storage-references.md)); the cost of a slot against a memory cell.
- **Decided by:** the backend's representations together with slot allocation from liveness
  ([#2237](https://github.com/Hawkynt/Polypiler/issues/2237)), under the profile's slot budget. Heap
  allocation is runtime family 5 of ADR 0301: a generated allocator over the target's storage, and
  reference counting or tracing per profile.
- **TIR promises:** every local, temporary, global and object has a storage class and a place within
  the profile's capacity. Two values share a slot only where liveness proves they are never live
  together.
- **COMMAND.COM:** environment variables are the only storage. Every slot is a group of variables,
  and the whole program shares one environment space.

## Invocation

Fixes how a function is entered and left: the calling convention, where arguments and the return
value travel, where the return address is kept, and how recursion gets a fresh frame.

- **Inputs:** the call and return primitives of the profile; the ABI dimension of the profile where a
  boundary must keep a foreign convention (*Observable* for the boundary, `PreserveABI` of ADR 0302);
  the stack limit (*Feasible*); which functions are recursive (the call graph).
- **Decided by:** legalization, from the backend's declaration of its call primitives and conventions.
  A non-recursive function may take static frames. A recursive one needs a frame per activation, and
  its depth is a limit of the profile.
- **TIR promises:** every call names its convention, every recursive function has a frame strategy,
  and the maximum depth is stated where the target bounds it.
- **COMMAND.COM:** a batch file cannot call a label of its own. A call is a `GOTO`, with the return
  label kept in a variable.

## Exceptions

Fixes how a trap or a thrown exception travels from where it is raised to its handler, and what a
handler and a `finally` see.

- **Inputs:** whether the profile has native exceptions (*Native*); the traps the contract keeps
  (*Observable*: kind, order, memory at effect points; ADR 0014); the cost of checking a tag after
  each call against a handler stack.
- **Decided by:** runtime synthesis, family 4 of ADR 0301: native where the target has exceptions,
  otherwise a tagged result checked after each call or a handler stack, with cleanup edges for
  `finally` and `using`. An exception that cannot be kept exactly is refused, never turned into an
  exit.
- **TIR promises:** every operation that may trap has a handler path that ends at its handler or at
  the program's trap exit, with the trap's kind kept.
- **COMMAND.COM:** no exceptions. A trap sets state variables, and every call site tests them.

## Parallelism

Fixes whether a region runs on more than one agent (threads, SIMD lanes, a device) and how its parts
are joined.

- **Inputs:** the agents and memory model of the profile (*Native*); the six conditions of
  [PARALLELIZATION.md](PARALLELIZATION.md), proven or guarded; the cost of forking against the
  region's work; the limits of the device.
- **Decided by:** the parallelizing and placing passes under PARALLELIZATION.md. A region that does not
  meet every condition stays sequential, which is always correct.
- **TIR promises:** every parallel region has a sequential fallback, and every atomic keeps its
  ordering on the target's memory model.
- **COMMAND.COM:** one process, one agent. Every region stays sequential, and an atomic is an ordinary
  access.

## Memory access

Fixes how an address becomes a place: how wide an address is, which access widths the target has, how
a wider or narrower access is split or merged, and which orderings each access keeps.

- **Inputs:** the address width and access widths of the profile (*Native*); the effects of
  [ADR 0012](../adr/0012-ir-effect-model.md) and the dependences of
  [ADR 0016](../adr/0016-effect-dependencies.md); the contract on volatile access (*Observable*): a
  volatile access keeps its width and is never split, merged or removed; the size of addressable memory
  (*Feasible*).
- **Decided by:** legalization, from the backend's representation of memory. Where the target has no
  addressable memory, the memory is synthesized over its storage. That is the emulated rung of
  [#2241](https://github.com/Hawkynt/Polypiler/issues/2241) and never counts as native.
- **TIR promises:** every load and store has a width the target has, every split access is one the
  contract allows, and every volatile access is kept or the module is refused.
- **COMMAND.COM:** no addressable memory. A cell is a group of environment variables named after its
  address, and volatile access is not representable.

## Worked example: MS-DOS 6.22 COMMAND.COM

The `dos622` profile of the Batch backend runs on the command interpreter of MS-DOS 6.22. Described as
a virtual architecture, `COMMAND.COM` has no registers, no addressable memory and no arithmetic. It
has a handful of commands, an environment of named strings, and a line reader. Source: the MS-DOS 6.22
command reference (`HELP` of MS-DOS 6.22: `SET`, `IF`, `GOTO`, `CALL`, `FOR`, `COMMAND /E`); the
behaviour below is the one `DosBatchEmitter` relies on and its feature
[be-batch-dos622.feature](../../tests/features/lang/batch/be-batch-dos622.feature) runs.

### Primitives

| Primitive | What it does | What the profile builds from it |
| --- | --- | --- |
| `SET` | assigns a string to an environment variable; `%NAME%` expands it once, when the line is read | every move of a value; string concatenation (`SET C=%A%%B%`) |
| `IF` | compares two strings for equality (`IF A==B`), tests `EXIST` and `ERRORLEVEL` | every branch; a table lookup tests its result |
| `GOTO` | jumps to a label; the label may be computed (`GOTO A%X%%Y%`) | calls, returns, and every table lookup: a computed `GOTO` into a table of labels is the profile's arithmetic |
| `CALL` | runs another batch file and returns; there is no `CALL` of a label in the same file | a second expansion: a generated file `_PLY.BAT` that reads a variable whose name is itself computed |
| `FOR` | runs one command for each item of a list (`FOR %%D IN (0 1 2) DO ...`); cannot be nested | clearing and copying groups of digit variables |
| `ECHO` with `>` and `>>` | writes a line to a file | writing `_PLY.BAT`; the program's output |

There is no subtraction, no substring and no `SETLOCAL`. All arithmetic is a primitive of the profile
made of these commands, not of the interpreter: the nibble tables of ADR 0303 (adder with carry,
complement, compare, shift by one, increment and decrement, the bitwise crumb tables). One table
lookup costs a `SET` of the continuation, a computed `GOTO` and a `SET` of the result, and is the unit
of the profile's cost.

### Storage

Every value is a group of environment variables. The environment is one string block of the
interpreter, sized when `COMMAND.COM` starts (`COMMAND /E:32768`, the most it accepts). The program
shares those 32 768 bytes of environment space with what it inherits (the backend reserves 1 024
bytes for that). Each variable costs its name, its value and two bytes. The backend counts every
variable it reserves while it writes the script, and a program whose variables would exceed the
environment space is refused with `PLY2851`. Slots are therefore the scarce resource that
[#2237](https://github.com/Hawkynt/Polypiler/issues/2237) allocates from liveness.

### Limits

- **127 characters per line:** the longest command `COMMAND.COM` reads. A longer generated line is
  refused, never split silently.
- **Labels:** only the first eight characters are significant, so every generated label is distinct in
  them.
- **Environment space:** 32 768 bytes, shared as above.
- **Text:** printable ASCII with CR LF line ends. A literal `%` is written `%%`; `<`, `>`, `|` and `"`
  cannot be written safely in a command, and a string that holds them is refused.

### The six decisions for `dos622`

| Decision | Today on `main` | Under runtime synthesis |
| --- | --- | --- |
| Integer representation | A value of up to 32 bits is eight variables of one hexadecimal digit each, most significant first. A 64-bit value is two such groups. `u8` and `u16` are stored the same way. | Unchanged representation. The arithmetic comes from the limb library at 4-bit limbs over the nibble tables ([#2234](https://github.com/Hawkynt/Polypiler/issues/2234), ADR 0303). |
| Storage | Locals, temporaries and globals are named slots, one group of variables each, assigned per function by the emitter. Heap objects are cells (see memory access). | Slots from liveness under the environment budget ([#2237](https://github.com/Hawkynt/Polypiler/issues/2237)). The allocator synthesized (ADR 0301, family 5). |
| Invocation | A call sets the return label in `PLYRA`, puts arguments in argument slots and `GOTO`s the function. The function returns with `GOTO %retreg%`. A recursive function saves its slots to a frame table of 16 frames, and restores them through `_PLY.BAT` and `CALL`. | The same convention, declared by the backend as its call primitive. Frame depth is a limit of the profile. |
| Exceptions | A trap sets `PLYEX`, the class id (`ET0`, `ET1`) and the trap name `PLYTR`. Each call site tests `PLYEX` and branches to its handler or the function's exit. The program's trap exit prints `PLYTRAP=` and the name. | A tagged result, synthesized (ADR 0301, family 4), over the same variables. |
| Parallelism | none: one agent | none: every region stays sequential |
| Memory access | 64 cells (240 when the program uses collections), addressed by the two low digits of a 32-bit address. A cell is eight variables `M<hi><lo><digit>`. A write expands the computed name on the left of `SET`; a read goes through `_PLY.BAT` and `CALL`, because a name is expanded only once per line. Volatile access is refused. | The same cells as the emulated rung (#2241), never reported as native memory. |
