# O0648 — Give a growing sequence its final size when the number of elements is known

<!-- status: implemented -->
> **Status: implemented.** The pass `ReserveKnownSize` in `Polypiler.Core.Optimize` runs in the pass pipeline of `translate` for the targets C#, Visual Basic .NET, MSIL and Rust ([#4648](https://github.com/Hawkynt/Polypiler/issues/4648)), and in the legalization of the JVM backend ([#4941](https://github.com/Hawkynt/Polypiler/issues/4941)). Switched off with `--disable-opt O0648`.

## What it does

A list filled in a loop grows by doubling: it is allocated about log2(n) times and its elements are copied
up to twice. Where the bounds of the loop tell how many elements it appends, the list is made with room for
all of them: `ListNew` gets the number as its operand.

C++ and Go have the same from their backends and keep it: C++ writes a `reserve` in front of the loop, from the
same recognizer (`ListReserves`), and Go counts the appends in its own tree (#3900). The JVM backend runs the pass
itself, last of all, when the counters of JavaScript are integers. The lists of the other
targets take no capacity, or have not been looked at.

Filling a list with `i * i` and copying it into an array, on an x86-64 desktop:

| n | C# on .NET 10, grown | C#, with its size | Rust, grown | Rust, with its size |
|---:|---:|---:|---:|---:|
| 5 | 27 ns | 17 ns | 27 ns | 13 ns |
| 1,000 | 1,050 ns | 760 ns | 435 ns | 394 ns |
| 20,000 | 37 µs | 15 µs | | |
| 100,000 | 118 µs | 204 µs | 45 µs | 44 µs |
| 1,000,000 | 2.7 ms | 1.1 ms | | |

The Rust function returns the list itself. The one slower row is a matter of .NET's collector: both the list
and the array are then large objects, and how often it runs depends on their sizes.

On the JVM (jdk 27), the list returned, a list of numbers and one of strings:

| n | numbers, grown | numbers, with the size | strings, grown | strings, with the size |
|---:|---:|---:|---:|---:|
| 3 | 24 ns | 32 ns | 35 ns | 28 ns |
| 10 | 70 ns | 21 ns | 77 ns | 58 ns |
| 100 | 487 ns | 100 ns | 806 ns | 503 ns |
| 1,000 | 4.5 µs | 1.0 µs | 8.0 µs | 5.0 µs |
| 20,000 | 98 µs | 15 µs | 148 µs | 92 µs |

A list that never leaves its function and holds no more than eight elements is slower with its size (4 ns against
9 ns at 5 numbers): HotSpot can do without the array of a fixed length, and not without one of a given length.

## Example

`polypiler translate Snippet.cs --from csharp --to rust` on

```csharp
public static int[] Squares(int n) {
  var l = new List<int>();
  for (var i = 0; i < n; i++)
    l.Add(i * i);
  return l.ToArray();
}
```

### Before

With `--disable-opt O0648`:

```rust
let mut l: Vec<i32> = Vec::new();
```

### After

```rust
let mut l: Vec<i32> = Vec::with_capacity(n.max(0) as usize);
```

and in C# `new List<int>(Math.Max(n, 0))`.

## When it applies

- The list is new, and nothing names it between its declaration and the loop.
- The loop counts from 0 up to an end, or from one constant to another, and nothing leaves a pass early.
- Every pass appends at least a known number of elements: what stands in the pass, what a loop between
  constants in it appends, and the smaller number of two branches.
- The end is known where the list is made.

| The end | The room |
|---|---|
| a constant up to 65,536 | the number of elements |
| the length of an array, a view, a list or a string | that length |
| a number the program is given, in a loop that can do nothing but append | that number, or 0 if it is below zero |
| a number the program is given, in any other loop | the same, but at most 65,536 |

Two appends in a pass double the room, and a step of 3 divides it by 3. A product is taken of at most 65,536,
so it cannot overflow.

## How it is proven

By the form: the room of a list is nothing a program sees, and the number is read where its variables have
the values they have in front of the loop. `ReserveKnownSizeTests` compares 5000 random loops (seed 648) with
and without the pass, for 32 inputs each. The reference interpreter throws on a room below zero.

## When it must not fire

- A length read from a file that is wrong: the program ends where the file does, so no more than 65,536
  elements are asked for in front of it.
- A `continue`, a `break` or a `return` in the loop, or a branch that appends nothing.
- A loop that clears the list, takes elements out of it or gives the variable another list.
- An end that is computed or changed after the list is made.
- Up to 4 elements: a list has room for them after its first append.
- More than 256 elements in a pass of a loop whose end is no constant.

A list that only becomes an array stays a list; an array in its place is not made.

## Switching it off

`--disable-opt O0648`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs once, after the rules and before legalization. A loop recognized as a map
([O0150](O0150-index-loop-map-recognition.md)) or a filter
([O0151](O0151-conditional-append-filter-recognition.md)) will have no list to make room for; neither is
implemented yet.
