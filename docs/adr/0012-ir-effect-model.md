# ADR 0012 — The effect model of the IR: places, resources, volatile access and ordering

Area: foundation

| | |
| --- | --- |
| Status | proposed |
| Index | [decision records](README.md) |
| Date | 2026-12-05 |
| Issue | [#1995](https://github.com/Hawkynt/Polypiler/issues/1995) |
| Builds on | [ADR 0009](0009-structured-tree-ir.md) decision 2 (effects are per-function summaries, not tokens), [ADR 0010](0010-ir-host-layer.md) (the host operations) |

## Question

Every optimization that moves, merges, duplicates or deletes code asks one question: what does this
code touch? Today `IrEffects` in `Polypiler.Core.Optimize/Passes` answers it with:

- reads and writes of four kinds of place: a local a closure shares, a global, a field of any object,
  and the elements of every array of one element type;
- three flags: allocates, may trap, may not terminate.

The model has three gaps:

1. **The world outside the program is one "unknown".** `IrHost`, `IrWriteLine`, an invoke, an await and
   a foreign call all fall to `Worst()`, which reads and writes everything. A line written to standard
   output is as opaque as an arbitrary native call. Nothing can say that two prints must stay in order
   while a read of the platform name may go.
2. **No resources and no volatility.** The model has no console, file system, clock, process, random
   source, memory region or device, and no access that must happen exactly as written. These are what
   #146 (volatile and memory-mapped I/O), #369 (address spaces), the retro targets (VGA, VIC-II) and
   machine lifting need. MachineIR already names effect channels (`Memory:<name>`,
   `Device:mmio.<range>`, `Memory.Unknown`), but nothing connects them to the IR.
3. **It lives in the optimizer.** The verifier, the interpreter and `Polypiler.Core.Verification`
   cannot use it. Each pass builds the table again (`IrEffects.Of` in O0002, O0005, O0463, O0464 and
   `ModuleReachability`). A table is kept only as long as the list of functions it was built for.

What is the vocabulary of effects, where is it computed, and how do host operations and machine
channels enter it?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Extend the places | add place kinds for the console, the file system and so on, and keep everything else | The smallest change, but a place has only read and write. It cannot say "this read may not be repeated" (the clock) or "this access must happen exactly as written" (a device register), and the summary stays in the optimizer. |
| B. Places plus resources, with access, volatility and stability, in `Core.IR` behind one cached query | the summary keeps its places and gains resources, each access marked read, write or both, volatile or not; every resource kind states whether reading it twice gives the same value; the summary moves to the IR with a cache per function | One vocabulary for the optimizer, the verifier, the interpreter, Verification and MachineIR. Host operations declare their effect next to their definition. The passes stop building tables. |
| C. Effect tokens | a token threaded through every effectful operation, as in an SSA IR | ADR 0009 withdrew tokens: the tree's evaluation order already orders a function, and tokens would need a dialect the tree does not have. |

## Decision

**B.**

### 1. The vocabulary

A summary (`IrEffects`) holds a set of **accesses**, together with the three flags it has today:
`Allocates`, `MayTrap` and `MayNotTerminate`.

**An access** has three parts:

- a **target**: a place or a resource;
- a **mode**: `Read`, `Write` or `ReadWrite`;
- **volatile** or not.

**Places** stay as they are: `Local`, `Global`, `Field` and `Elements`, named as now. They are storage
of the program itself.

**Resources** are storage outside the program. Each has a kind and, where the kind has more than one,
an identity:

| Kind | Identity | Stable | Notes |
| --- | --- | --- | --- |
| `ConsoleOut` | — | — | standard output: `IrWriteLine`, `HostWrite` to standard output |
| `ConsoleErr` | — | — | standard error |
| `ConsoleIn` | — | no | standard input; a read consumes, so it is `ReadWrite` |
| `FileSystem` | — | no | every file and directory; see the note on distinct files below |
| `Clock` | — | no | the time; reading it twice gives two values; a read is `Read` |
| `Random` | — | no | the state of a random source; a draw or a reseed is `ReadWrite` |
| `Environment` | — | yes | arguments, environment variables, platform name: fixed for the run |
| `Process` | — | — | the process itself: its exit and its exit status |
| `Memory` | region name, or `unknown` | yes, unless volatile | memory outside the program's own storage: a machine region, an external buffer |
| `Device` | name and range | no | device registers; every access is volatile |

**Stable** means that two reads with no write between them give the same value. A read of a stable
resource may be merged with another read or computed once outside a loop. A read of an unstable
resource never may: a clock read is never merged, hoisted or folded at compile time.

`Memory unknown` overlaps every `Memory` region. This is the IR form of MachineIR's `Memory.Unknown`.

### 2. The rules a pass applies

Two pieces of code **commute** when no target is shared with a write on either side. Today's rule
also holds for resources, with three additions:

- **Console.** `ConsoleIn`, `ConsoleOut` and `ConsoleErr` count as one target for ordering. The output
  streams often reach the same terminal, so their writes keep their relative order. A prompt written
  before a read of a line must stay before it, because the user answers what they see.
- **Process exit.** A `Process` write is a barrier. It conflicts with every access to every resource,
  so nothing observable moves across an exit.
- **Volatile.** A volatile access conflicts with every other access of its target, reads included,
  and with every other volatile access, whatever its target: a command written to one device register
  and a status read from another never swap. It is never removed, merged or duplicated, and two
  identical volatile stores both stay. It may move only across non-volatile accesses of other
  targets. *Narrowed by [ADR 0016](0016-effect-dependencies.md) §2 (#2216): observable events form one
  ordered trace, so a volatile access no longer moves across an access of a console stream or a write of
  the file system, the process or a device either.*

A call whose value is not used **may go** when the call:

- writes nothing;
- cannot trap;
- ends;
- makes no volatile access.

That is today's `IsRemovable`, plus the volatile condition. An unused clock read therefore goes.
A print stays, and so does a random draw, because its `ReadWrite` changes the source.

A call **may be evaluated at compile time** (O0002, constant folding) only when it touches no resource
at all. That rules out reads of `Environment` too, though it is stable within a run: the arguments,
the environment variables and the platform name are facts of the target's run, not of the
compiler's. A platform fact is never constant-folded.

**Distinct files.** In this decision every file and directory is one `FileSystem` target, so no two
file writes are ever reordered. That meets the issue's criterion that two writes to different files
stay in order unless the files are proven distinct. Telling files apart by handle (two `HostWrite`s
through handles from different `HostOpen`s whose paths are distinct constants) is a later
refinement of the identity column. Even then, distinct constant paths are not proof, because of links,
so that refinement needs its own evidence.

### 3. Where it is computed

The summary types and their computation move to `Polypiler.Core.IR` (folder `Effects`, namespace
`Polypiler.Core.IR` as the rest of the IR), so that the verifier, the interpreter and Verification can
use them. The facts the computation needs from `IrShape` (which nodes have an effect, which may trap)
move with it as `IrPurity`; `IrShape` forwards to it.

One query, `IrEffectQuery.Of(IrModule)`, gives every function's summary. It keeps two caches:

- **local summaries**, one per `IrFunction` instance. A local summary is what the function's own
  statements touch, with each call recorded by name. `IrFunction` is an immutable record, so a pass
  that leaves a function alone also leaves its cached local summary valid.
- **joined summaries**, one per module function list. They come from the local summaries by the
  existing bottom-up fixpoint over the call graph.

When a pass rewrites one function, only that function's local summary and the joins that depend on it
are computed again. No pass builds its own table. The `IrEffectTable` type stays as the result of the
query.

### 4. Host operations declare their effects

Every `IrHostOp` states its accesses in one table next to the operation's definition:

| Operation | Accesses |
| --- | --- |
| `Arguments`, `Environment`, `Platform` | `Environment` read |
| `WriteOutput` / `WriteError`, `IrWriteLine` | `ConsoleOut` / `ConsoleErr` write |
| `Exit` | `Process` write (a barrier); never completes |
| `Open` | `FileSystem` read for reading modes, `ReadWrite` for writing, appending and exclusive creation; may trap |
| `Read`, `ReadLine` | `FileSystem` `ReadWrite` (the handle's position moves); may trap |
| `WriteFile`, `Close`, `Remove` | `FileSystem` write; may trap |
| `Exists` | `FileSystem` read |

A host operation added later must declare its row. The verifier refuses an operation with no row, so
`Worst()` is no longer the default for anything the IR defines.

What stays unknown is what the IR cannot see into:

- an `IrForeignCall`, unless its contract declares its accesses;
- an `IrInvoke` of a value the analysis cannot resolve;
- an await.

These stay the worst case and block every reordering around them.

### 5. MachineIR's channels map onto resources

| MachineIR channel | IR target |
| --- | --- |
| `Memory:<allocation>` (proven local) | a `Local`-like place of the lifted function |
| `Memory:<name>`, `Memory:ext.<name>` | `Memory` with that region name |
| `Memory.Unknown` | `Memory unknown` |
| `Device:mmio.<range>` | `Device` `mmio` with the range; volatile |
| `Device:console` (a trap service) | `ConsoleOut` write |
| `Memory.ExecutableWrite:<range>` | `Memory` of the range, and a barrier: the code changes |
| `Runtime.State:<runtime>` | `Process` |

Registers and flags (`Machine.Registers:<isa>/<root>`, `Machine.Flags:<isa>/<flag>`) are `Machine`
places, as [ADR 0016](0016-effect-dependencies.md) §3 decides (#2216).

The machine lifter emits these targets on the IR operations it makes. The mapping is one table in
`Polypiler.Core.MachineSemantics`, so a channel without a row there fails the lifter's own tests.

## Consequences

- The work is three steps, each its own pull request:
  1. Move the summary and the query into `Core.IR`, with the caches. Behaviour is unchanged: every
     pass reads the query and none builds a table. Golden files are unchanged. This record is the
     first commit of that pull request.
  2. Add the resources and the host-operation table. Writes stay ordered. Dead-code elimination may
     now remove an unused stable read such as the platform name, and an unused clock read once a
     clock operation exists. The golden fragment states each translation that newly loses a dead
     read.
  3. Add volatile accesses and the MachineIR mapping, together with #146. Volatile is a qualifier of
     the pointer and view types, as C's `volatile int*` is: every load and store through such a type is
     a volatile access of its elements, recorded in the summary's `Volatile` set besides its read and
     write. `VolatileContract` answers what a transformation may do with one, the verifier refuses bulk
     and resized accesses (`PLY4023`, `PLY4024`), and `MachineChannelTargets` in
     `Polypiler.Core.MachineSemantics` is the table of §5. The first producer is C++'s `volatile` on a
     pointer.
- `Clock` and `Random` are in the vocabulary, with their rows above, before the IR has an operation
  that reads them; the operations of #1885 (`Timer`, `Rnd`) add their rows to the host table when they
  land: `Timer` a `Clock` read, `Rnd` and `Randomize` a `Random` `ReadWrite`.
- The `print(a); x = clock(); print(b)` criterion of #1995 becomes testable once a clock operation
  exists. Until then, the same rule is tested with `Platform`, a stable `Environment` read that may go
  when unused, between two `WriteOutput`s that must stay in order.
- ADR 0009 decision 2 stands: these are summaries, not tokens.
