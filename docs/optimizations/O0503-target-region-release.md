# O0503 — Release a call's allocations when it returns, where none of them outlives it, in PowerBASIC

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** The PowerBASIC backend's writer releases regions while it builds
> the syntax tree, from the whole-module analysis `AllocationEscape` (`Polypiler.Core.IR/Analysis`)
> ([#3815](https://github.com/Hawkynt/Polypiler/issues/3815)). Switched off with `--disable-opt O0503`.

## What it does

The PowerBASIC backend keeps objects and lists in append-only pools: the records of a class hierarchy
in `PlyObj<Root>` up to `PlyTop<Root>`, the elements of lists and shared arrays in `PlyE<Type>` up to
`PlyE<Type>Top`, and the table of sequences up to `PlySeqTop`. Nothing lowered a top, so a program that
makes a temporary object per call - a cipher's instance per test vector - filled a 64 KiB array and
stopped with error 7, where .NET's or JavaScript's collector would have reclaimed it.

A function is a **region** when it allocates, directly or through a call, returns no reference, is not
async, and nothing allocated during a call of it can outlive the call. Its procedure copies each top it
reaches into a `LOCAL` mark of a `LOCAL` line of its own after its declarations and the call of the initializer, and sets those tops back
before each `EXIT FUNCTION`/`EXIT SUB` and at its end:

- an object pool through `PlyFree<Root>(mark)`, which zeroes each released record and empties its
  strings, so that the allocator hands out a zeroed record again and the string heap is released;
- a store of strings through `PlyLFree<Type>(mark)`, which empties each released string;
- a store of numbers or references through the same procedure, which sets each released element to 0,
  where the module makes an array of that store by its length alone (`new uint[n]`): such an array takes
  its elements as they are, so the space above a top has to read as 0;
- any other store of numbers or references and the table of sequences by assigning the mark.

Rolling back frees what callees allocated too, so the analysis looks at the whole call subtree. A value
is *young* - allocated during the current call - only where that is proven: an allocation, `null`, a
local that is assigned nothing else and whose address is never taken, a call whose every result is
young, or a field of a young object that every store anywhere fills with a young value (greatest
fixpoint). A function's *sinks* (least fixpoint over the call graph) are where it lets allocations
reach: anywhere, or objects reachable from some of its parameters. An allocation escapes, and the
function is no region, when it is

- returned (the result type carries a reference);
- stored into a field, an element or a list of an object that is not young, or into a global;
- stored through a `ref` parameter, or a variable that holds a reference has its address taken;
- captured or passed by a lambda, a function reference, a bound method or an invocation;
- passed to a function outside the module, to a constructor outside the module, or to an operation
  whose effect on it is not known (a foreign call, a host call, an intrinsic, a sequence, a cursor);
- thrown inside an exception whose arguments carry a reference, disposed by `using`, or yielded.

A virtual or interface call counts every implementation in the module; one outside the module escapes.
A recursive function is solved by the fixpoint; every level of a recursive region releases its own
allocations.

## Example

```csharp
public sealed class Table {
  public uint[] Entries = new uint[256];
  public List<int> Fed = new List<int>();
  public Table(uint seed) { for (var i = 0; i < 256; ++i) this.Entries[i] = seed + (uint)i; }
  public void Feed(int value) { this.Fed.Add(value); }
  public int Result() => (int)this.Entries[this.Fed.Count];
}
public static class Demo {
  public static int Instance(uint seed) { var t = new Table(seed); t.Feed(3); return t.Result(); }
}
```

### Before

With `--disable-opt O0503`, every call of `Instance` leaves a record, 256 DWORDs and a list behind;
the 64th call raises error 7:

```basic
FUNCTION Instance&(BYVAL seed AS DWORD)
  LOCAL t AS LONG, tmp3 AS LONG
  ...
  Instance& = TableResult&(tmp3)
END FUNCTION
```

### After

By default; `--explain-opt` prints `O0503 region release: region: Instance released PlyTopTable, PlyEStrTop, PlyELongTop, PlyEDwordTop, PlySeqTop`:

```basic
FUNCTION Instance&(BYVAL seed AS DWORD)
  LOCAL PlyMarkTopTable AS LONG, PlyMarkEStrTop AS LONG, ...
  LOCAL t AS LONG, tmp3 AS LONG
  IF NOT PlyReady THEN
    CALL PlyInit
  END IF
  PlyMarkTopTable = PlyTopTable
  ...
  Instance& = TableResult&(tmp3)
  CALL PlyFreeTable(PlyMarkTopTable)
  CALL PlyLFreeStr(PlyMarkEStrTop)
  PlyELongTop = PlyMarkELongTop
  PlyEDwordTop = PlyMarkEDwordTop
  PlySeqTop = PlyMarkSeqTop
END FUNCTION
```

A function that allocates and is no region gets the report line `region: <function> kept: <the first
escape found>`, for example `region: Make kept: returns a reference`.

## When it applies

To every function of a module the PowerBASIC backend writes that the analysis proves a region. A
region marks only the tops that its procedure, or a procedure it reaches through the names it calls,
names - its own code, the pools' allocators, the list procedures and the dispatchers. A top nothing on
the way names cannot grow during the call, and a rollback for it would be code PB-Compiler builds for
nothing: marking every top of the module made the pb36 build of the collections fixture take about a
third more time. A region that reaches no top, one that only allocates native arrays, is left as it is.

## When it must not fire

- A function that returns an object, a list or an array, or stores one into anything older than the
  call, a global included, directly or through any function it calls.
- A function that makes or calls a function value, calls outside the module with a reference, or
  hands a reference to an operation whose effect is not known. The procedure a lambda is
  lifted to (#3744) is a function of its own, and may be a region.
- A function that allocates nothing: it gets no marks, and its text is what it was without the pass.

## Error paths

A procedure with a `try` (an `ON ERROR GOTO` handler) leaves through its end on every way, the one an
error passes to its caller included, so it sets its tops back there too. A region without a handler
that an error leaves does not set them back: its allocations stay until a region that called it
returns - a leak, never a release of something live. Releasing on that path as well needs a handler
in every region; it is not done.

## Switching it off

`--disable-opt O0503`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs while the tree is built, before the target passes; [O0501](O0501-target-unused-declaration-removal.md)
keeps the release procedures, which the regions call. PB-Compiler's `REDIM PRESERVE` of an array
that is not the last block of its heap still leaves the old block behind
([PB-Compiler#954](https://github.com/Hawkynt/PB-Compiler/issues/954)); a store's capacity only grows,
so after the release a loop reuses its blocks instead of growing them.

## How it is proven

`AllocationEscapeTests` checks a region and every reason a function is none on C# shapes: lists, objects
with array and list fields, calls through objects, parameters and holders, globals, arrays, `ref`,
lambdas, virtual calls, throws, catches, generators and recursion. `PowerBasicRegionTests` checks the
marks, the rollback before an early exit, at the end and on the way an error leaves a procedure with a
handler, the release procedures, the report, both dialects and the switch.
The steps of `be-pb-region-release.feature` (`PowerBasicRegionScenarioSteps`) run the translation under the pinned PB-Compiler and DOSBox-X: 400
calls that each make a table of 256 DWORDs give the C# result under pb35 and pb36, the same loop runs
out of array space with the pass off, and a list a function returns or stores into an older list stays
readable.
