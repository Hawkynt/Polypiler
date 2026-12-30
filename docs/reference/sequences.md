# Sequences

C#'s iterator methods and JavaScript's generators produce values on demand. They look alike and
differ in exactly the places a naive translation breaks: the result of a C# iterator method can be
enumerated **again** and runs its body afresh each time, a JavaScript generator object is
**single-pass** and yields nothing the second time; both run nothing until the first value is asked
for; both run their `finally` blocks when the consumer leaves early (`Dispose`, `return()`). The IR
states all of it, so a translation keeps the values, the order of the side effects and the cleanup.
Related: [repository README](../../README.md) · [collections](collections.md) ·
[exceptions](exceptions.md) · [functions and closures](functions-and-closures.md) ·
[sequence operations](sequence-operations.md).

## The model

- **Type.** `IrType.Sequence(T, restartable)` (`seq<T>` or `seq<T, single-pass>`): a reference that is
  never `null`. An element is a scalar, a string, a struct, a class reference, a collection, an array
  or a function - no view, no optional value, no sequence.
- **Iterator function.** An `IrFunction` whose result is a sequence. Calling it evaluates the
  arguments and returns the sequence **without running the body**.
- **Restartable** (`Restartable = true`, C#'s `IEnumerable<T>` of an iterator method, an array as a
  sequence): every enumeration runs the body anew from the argument values of the call.
- **Single-pass** (`Restartable = false`, a JavaScript generator object): one cursor. A second
  enumeration continues where the first stopped; after a finished or abandoned enumeration it yields
  nothing.
- **Closing.** However a loop over a sequence ends - at the end, by `break`, by `return` or by an
  exception leaving its body - the cursor is closed before control goes on: the pending `finally`
  blocks of the iterator run, innermost first, exactly once. An exception thrown by the body reaches
  the consumer after the values already produced.

## Nodes and verifier rules

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrYield(Value)` | produce the next value and suspend | in the body of an iterator function, of its element type; not inside a catch clause, a finally block or a try that has a catch clause (C# has no form for them: CS1626, CS1625, CS1631); not inside a lambda |
| `IrYieldBreak` | end the sequence; `IrReturn` without a value means the same | in an iterator function |
| `IrYieldFrom(Sequence)` | produce every value of another sequence; closing the outer cursor closes the inner one first | a sequence of the element type |
| `IrForEachSequence(Element, Sequence, Body)` | a loop over a sequence, closed however it ends | the element a local of the function of the element type, in scope in the body only |
| `IrArraySequence(Array)` | the elements of an array as a restartable sequence, each read when it is reached | of an array |
| `IrCursor(Op, Type, Arguments)` | an operation on a cursor ([Cursors](#cursors)) | the operands `IrCursors.Signature` takes, and the type it gives |

An iterator function has no `IrReturn` with a value. The interpreter runs the body of every
enumeration as a coroutine on a thread of its own, which the consumer and the body hand control to
in turn; closing a cursor throws at the yield it waits at, which runs its pending finally blocks.

## Construct table

| Construct | IR | C# | JavaScript |
| --- | --- | --- | --- |
| iterator method returning `IEnumerable<T>` | iterator function, restartable | supported, also of a class and generic | - |
| `function*`, generator method of a class | iterator function, single-pass | - | supported |
| `yield return e` / `yield e` as a statement | `IrYield` | supported | supported |
| `yield break` / `return;` in a generator | `IrYieldBreak` / `IrReturn` | supported | supported |
| `foreach (var v in s) yield return v;` / `yield* s` | `IrYieldFrom` | the idiom is recognised | of a generator object or an array |
| `foreach` / `for…of` over a sequence | `IrForEachSequence` | supported, converting the element where the source does | over a generator object |
| array as a sequence | `IrArraySequence` | `T[]` converted to `IEnumerable<T>` | an array in `yield*` |
| `const x = yield 1`, `yield;`, `return v` in a generator, a nested or async generator | - | - | `PLY1102` naming it |
| an enumerator used by hand (`GetEnumerator`, `MoveNext`, `Current`), `.next()` outside a `for…of` | - | `PLY1002` | `PLY1102` |
| an iterator local function or lambda, a method returning `IEnumerable<T>` without being an iterator, a `List<T>` as `IEnumerable<T>`, the non-generic `IEnumerable` | - | `PLY1002` naming it | - |
| a variable holding a generator object and a number, a generator yielding values of two kinds | - | - | `PLY1105` |

## C# backend

| IR | every profile, net2.0 (C# 2) to net10.0 (C# 14) |
| --- | --- |
| iterator function, restartable | an iterator method returning `IEnumerable<T>` with `yield return` and `yield break` |
| iterator function, single-pass | the same iterator method; at the call the helper `SinglePass(f(…).GetEnumerator())`, an iterator over the one enumerator of the call that disposes it when the first enumeration ends, after which every enumeration yields nothing |
| `IrForEachSequence` | `foreach`; below C# 5 the element is copied into a variable of the pass where a closure captures it |
| `IrYieldFrom` | `foreach (T value in s) yield return value;` |
| `IrArraySequence` | the array cast to its `IEnumerable<T>`, the array itself in a `foreach` |

Rows: `iterator (yield)` (C# 2), `IEnumerable<T>` (net2.0), the helper of single-pass sequences
(net2.0). No profile lacks any of them, so `PLY1053` is unreachable for every construct of this page.

## JavaScript backend

| IR | es5 (with or without `--typed-arrays`) | es2015, es2017, es2020, es2022 |
| --- | --- | --- |
| iterator function, single-pass | a state machine: its variables in the closure of the function, a labelled loop over a `switch` of resume points, returning the cursor of `$generator` - `next()` gives `{ value, done }`, `"return"()` runs the pending finally blocks innermost first and ends it | `function*` |
| iterator function, restartable | `{ $iterator: function () { return $make(a, b); } }`, `$make` the state machine | `{ [Symbol.iterator]: () => $make(a, b) }`, `$make` the `function*` of the body; a method calls it with `.call(this, …)` |
| `IrForEachSequence` | `var $it = $iterate(s), $r = null; try { while (!($r = $it.next()).done) { var v = $r.value; … } } finally { if ($r && !$r.done) $it["return"](); }` | `for (const v of s)` |
| `IrYieldFrom` | a resume point that loops over the inner cursor, which a pending finally block closes | `yield*` |
| `IrArraySequence` | `$arrayIterator(a)` | the array |
| exported function returning a sequence | the cursor, or the object of `$iterator()` | the generator object or the iterable |

In the state machine a statement that suspends is cut into resume points: a yield sets the next one
and returns its value, a loop, a switch and a conditional become jumps between them - a loop over a
list walks it by an index the machine keeps, one over a map or a set the slots of its `$Keyed`,
comparing the count of changes before every step where it is checked - and a try's
finally block becomes a function the cursor keeps (`enter`) while the body is inside the try, which
leaving it (`leave`), closing the cursor and an exception run. Every other statement is written as
it is; a `break`, `continue` or `return` that leaves it becomes a jump of the machine
(`$s = n; continue $machine;`), through a resume point that leaves the finally blocks it crosses.
A closure made in a pass of a loop that suspends keeps the variables of that pass - a variable the
body declares, the element of a loop over a sequence or a collection, a variable of every pass of a
`for (let …)` - in the environment object the pass makes anew, as everywhere else at ES5. A checked
loop over a list, a map or a set whose body suspends counts the changes of the collection, since the
consumer may change it while the iterator waits.

Rows: `function*` (2015, "state machine"), `for-of` (2015, "next loop"), `Symbol` and
`Symbol.iterator` (2015, `$iterator`), `yield*` (2015, "nested resume point"); the helpers
`$generator`, `$closeAll`, `$iterate`, `$arrayIterator`.

## Rust backend

An iterator function is a struct implementing `Iterator`, a state machine cut the way the ES5 one
above is: its state number, its parameters and the variables named in more than one state are fields,
`next` loops over a `match self.state` until a `yield` returns `Some(v)` or the end returns `None`. A
loop over a sequence that suspends and a `yield from` keep a cursor field `Option<S>`. A `finally`
around a `yield` runs where the body leaves the `try`, and from the struct's `impl Drop` when the
consumer drops it while suspended there, innermost first. The struct in its first state is the
sequence: a variable is enumerated through a clone (restartable), a single-pass one named once is
moved. A sequence parameter is `impl Iterator<Item = T> + Clone`, or a generic of the iterator's
struct; an array or a string an iterator takes is borrowed for the struct's lifetime. Other forms are
refused with `PLY1558` naming them ([the Rust backend](../architecture/RUST-BACKEND.md#lazy-sequences)).

## Go backend

An iterator function returns an iterator of Go: a function that hands every value to `yield` and stops where
`yield` gives `false`. It runs its body anew each time it is called.

| IR | from `go1.23` | below |
| --- | --- | --- |
| `seq<T>` | `iter.Seq[T]` | `func(yield func(T) bool)` |
| `IrYield(v)` | `if !yield(v) { return }`; `yield(v)` where nothing follows | the same |
| `IrYieldFrom(s)` | a loop that yields every value; `s(yield)` where nothing follows | the same |
| `IrForEachSequence` | `for v := range s` | `s(func(v T) bool { … return true })`: `continue` is `return true`, `break` is `return false`, a `return` sets a flag that is read behind the call |
| `IrArraySequence(a)` | `for _, v := range a`; as a value `slices.Values(a)` | the same loop; `plyValues(a)` |
| a generator object that is kept or passed on | `plySinglePass(s)`, one enumeration by `iter.Pull` for all loops over it | `PLY2151` |

A generator object that a loop goes over where it is made needs no state. A `finally` around a `yield` is a `defer`,
which runs when the consumer leaves, since `yield` then gives `false`. A parameter the body writes is copied inside the
returned function, so every enumeration starts with the arguments of the call. A checked loop over a list that yields
is `PLY2160` where a consumer or another iterator of the module may change a list of the type; a caller outside the
package that changes the list while it ranges is not noticed, where .NET throws
([the Go backend](../architecture/GO-BACKEND.md#lazy-sequences)).

## JVM backend

A sequence is an `Iterable` with a method `cursor()`, so Java can write `for` over what an exported function returns. A
cursor is an `Iterator` with `advance()`, which gives whether there is a further value, the value in the field `current`,
and `close()`. Loops of the module use these three and box nothing.

| IR | every profile |
| --- | --- |
| iterator function | a class that is the sequence and its own cursor; a call makes an object from the arguments |
| restartable, single-pass | `cursor()` gives a new object from the arguments of the call; `cursor()` gives the object itself |
| `IrYield(v)` | stores `v` and the number of the yield and returns; the next `advance()` jumps behind the yield |
| `IrYieldFrom(s)` | a loop that yields every value |
| `IrForEachSequence` | `while (cursor.advance())`, with `close()` where the loop is left by a `break`, a `return` or an exception of its body |
| `IrArraySequence(a)` | a loop over the array by index; as a value a class that reads an element when it is reached |

A local becomes a field at a yield only where the code behind the yield reads it; everywhere else it stays a local of the
JVM. `close()` at a yield inside a `try` with a `finally` lets `advance()` run once more, which leaves through the pending
finally blocks; at any other yield it only marks the end. A base call in an iterator or a lambda goes through a static
method of the class, since the JVM lets nobody else name the method of its base. Java closes nothing: a `for` of Java that
breaks leaves the finally blocks unrun. A step or an open of a cursor (`IrCursor`) is refused.

## Cursors

A cursor (#1870), `cursor<T>` (`IrTypeKind.Cursor`), is a reference to one position in a sequence
that stays where the last step left it. A loop over a single-pass sequence closes its cursor however
it is left, as `for…of` closes a generator. A cursor is never closed: a loop over `Rest` that breaks
leaves the cursor after the last value it took. That is Python's iterator, which `iter` makes and
`next` steps. `IrCursor` has six operations (`IrCursorOp`), which evaluate their arguments first:

| Operation | Type | Meaning |
| --- | --- | --- |
| `Open` | `seq<T> → cursor<T>` | A new cursor before the first value; of a single-pass sequence, its one cursor. |
| `MoveNext` | `cursor<T> → bool` | Goes on to the next value; `false` at the end and at every step after it. |
| `Current` | `cursor<T> → T` | The value the last `MoveNext` that gave `true` reached. |
| `Next` | `cursor<T> → T` | The next value. At the end it throws `InvalidOperationException` "Sequence contains no more elements", at every call. |
| `NextOr` | `(cursor<T>, T) → T` | The next value, or the fallback at the end. |
| `Rest` | `cursor<T> → seq<T, single-pass>` | The values still ahead, each pulled when it is reached. Closing it leaves the cursor open. |

A cursor holds the elements a sequence holds. Sequence fusion lowers the chains inside the operations
and turns `Next`, `NextOr` and `Rest` into functions of the module over `MoveNext` and `Current`
(`$cursorNext`, `$cursorNextOr`, the iterator `$cursorRest`), so a backend writes only the first three.

- **C#:** a cursor is the sequence's `IEnumerator<T>`, which nothing disposes. `Open` is
  `GetEnumerator()`, and the steps are `MoveNext()` and `Current`.
- **JavaScript:** a cursor is `{ it, value }`. Its iterator is `s[Symbol.iterator]()` from
  ECMAScript 2015, and below that the cursor `$iterate` opens. `$moveNext` keeps the value of a step,
  and nothing calls `return()` on the iterator.
- **Go:** a cursor is a `*plyCursor[T]`; the steps are `c.moveNext()` and `c.current`. `Open` of an
  array is `plyOpenSlice(a)`, and of any other sequence `plyOpenCursor(s)`, a coroutine of `iter.Pull`,
  which is `PLY2151` below `go1.23` ([the Go backend](../architecture/GO-BACKEND.md#lazy-sequences)).
- **Every other backend** refuses a function that keeps or steps a cursor: "a stateful iterator cannot
  be expressed in X", with the backend's code for an unsupported construct.

## A yield inside a try with handlers

C# cannot yield inside a `try` that has a catch clause, so the verifier refuses it. A frontend whose
language can do it (Python, #1883) lowers its iterator functions with `IteratorTries.Lower` first. Each
`try` with catch clauses whose body yields becomes catch-free code:

- **The body** runs inside `do { … } while (false)`. Each run of statements without a yield sits in a
  `try` whose one catch keeps the exception in a local `caught` and breaks out. The run's declarations
  move in front of that `try`.
- **A statement that yields** is rebuilt so that everything that can throw is guarded:
  - The condition of an `if`, a `while` and a counted `for` (a step that adds or subtracts a constant)
    is computed into a guarded temporary. The loop becomes `while (true)` with a guarded test.
  - A yielded value is computed into a guarded temporary unless it is a constant or a local.
  - A loop over a sequence and a `yield from` step a cursor (`Open`, `MoveNext`, `Current`), each step
    guarded.
  - A nested `try` with only a `finally` keeps it. Its `finally` runs guarded, and a check after the
    `try` leaves when it threw.
  - After each rebuilt loop, a check leaves when `caught` is set.
- **Jumps**: a `break` or `continue` that leaves the `try` sets a flag, leaves the wrapper and is taken
  after the dispatch.
- **The dispatch**: when `caught` is set, `try { throw caught; }` runs with the original catch clauses,
  which only select a handler and bind its variable. The selected handler then runs outside any
  `try`, so it can yield. A bare rethrow in a handler becomes `throw caught`.

The lowering leaves a `try` alone, and the verifier still refuses it, when it has an exception filter,
a yield in its `finally`, or a yield inside a `switch`, a loop over a collection, a do-while other
than `while (false)`, or a `for` with any other step. The rewrite uses cursors, so only the
interpreter, C# and JavaScript run the result; every other backend refuses it as it refuses a cursor.

## Known differences

- An exception a `finally` block of the iterator throws while the cursor is closed by an exception of
  the consumer replaces that exception, as `Dispose` does in .NET; JavaScript's `for…of` keeps the
  consumer's exception.
- An iterator method returning `IEnumerator<T>`, used by a class's `GetEnumerator`, is refused with
  the enumerator used by hand.
