# O0011 — Remove stores that are overwritten or never read

<!-- status: planned -->
> **Status: planned.** Not implemented yet — tracked in [#504](https://github.com/Hawkynt/Polypiler/issues/504). Once implemented it is switched off with `--disable-opt O0011`.

## What it does

Initialise-then-assign is everywhere: `Dim x = 0` followed by `x = f()`, zero-filled buffers that are fully
written next, struct fields set twice by inlined constructors. Each dead store is a memory write the target
performs for nothing. It is also the optimization PRD §17.5 warns about most: a store into unknown memory,
to MMIO or under an exception handler is *not* dead. PRD §4.8 lists DCE; dead stores are its memory half.

## Example

### Before

```
Store.u32 %p, 0
%v = Call.u32 @pure_compute(%x)        // no effects
Store.u32 %p, %v
```

### After

```
%v = Call.u32 @pure_compute(%x)
Store.u32 %p, %v
```

## When it applies

`S1` (address `A1`, size `n1`) is dead iff (1) its effect is exactly `Memory.Write` to a classified,
non-volatile program-storage region ([#121](https://github.com/Hawkynt/Polypiler/issues/121)); (2) on every path from `S1` to a function exit or to
the killing store there is no instruction that may read any byte of `[A1, A1+n1)`: loads that may alias
([#82](https://github.com/Hawkynt/Polypiler/issues/82) answers `MayAlias` or `Unknown`), calls whose effect set ([#114](https://github.com/Hawkynt/Polypiler/issues/114)) contains a read of
the region or `Memory.Unknown`, and — because handlers and callers can read memory — any instruction that
may raise ([#115](https://github.com/Hawkynt/Polypiler/issues/115)) while the location is visible to a handler or outlives the function; (3) either a
store `S2` with `MustAlias` address and size ≥ `n1` post-dominates `S1` within the function, or the location
is a non-escaping local allocation dead at every exit. Atomic and synchronized stores are never dead.

## How it is proven

`alias-facts+effect-facts`: no execution can observe the value written by `S1`. No solver, no timeout path.

## When it must not fire

- `Store %p, 0; %t = Load %q; Store %p, 1` with `%q` possibly equal to `%p`: the load observes 0.
- `Store.u8[volatile] 0xD020, 0; Store.u8[volatile] 0xD020, 1` — two writes to the C64 border colour register are two visible events.
- `Store %g, 1; Call.void @may_throw(); Store %g, 2` with `%g` global: if the call throws, the caller sees 1.
- A store through a pointer of unknown provenance (it may be the stack slot of a return address or MMIO) — PRD §17.5.
- `Store.u32 %p, 0; Store.u8 %p, 1`: the second store overwrites one of four bytes; the first is not dead.

## Switching it off

`--disable-opt O0011`; active at `--opt balanced`, `speed`, `size` and `memory`, off at `--opt none`.

## New arrays that are filled in C++

The general rule is still to come. The C++ backend does a part of it at the end of its legalization
(`CppFills`, [#4443](https://github.com/Hawkynt/Polypiler/issues/4443)). JavaScript makes an array with
`new Array(n).fill(v)`, which a frontend writes as a call of a function that fills its parameter and gives it back:

```cpp
std::shared_ptr<std::vector<std::uint8_t>> c = fill0(std::make_shared<std::vector<std::uint8_t>>(ply_new_array<std::uint8_t>(n)), 7u);
```

Nothing reads the zeros the array is made with, so it is made with the value,
`std::vector<std::uint8_t> c = ply_filled_array<std::uint8_t>(n, 7u);`, or `std::vector<std::uint8_t> c(16, 7u);` for a length that is
never negative. A fill with zero is a store of what is there: only the new array is left, and nothing shares it any more. It does not
fire where the array is not new, where the value may trap or has an effect, or where only a part is filled; `-0.0` is not zero.

The same in two statements ([#4710](https://github.com/Hawkynt/Polypiler/issues/4710)), as C# and hand-written JavaScript have it,
`var head = new int[4096]; Array.Fill(head, -1);`, was two passes:

```cpp
std::vector<std::int32_t> head(4096);
std::fill(head.begin(), head.end(), -1);
```

It is `std::vector<std::int32_t> head(4096, -1);` now. The array may be given to a variable or a field of a variable, and is
filled by itself, by a view of it, or by a view from 0 on with the length it is made with. It does not fire where a statement stands
between the two, where the value reads the array, as in `Array.Fill(a, a.Length)`, or for elements other than numbers and `bool`.
A variable with an array of a known length of up to 4096 bytes keeps both statements, unless the value is zero: such an array may stand in
the frame of its function, `std::array<std::int32_t, 4> a{}; std::fill(a.begin(), a.end(), 7);`, which asks for no memory.

A loop that writes one value to every element is such a fill as well (`CppFilledLoops`, [#4847](https://github.com/Hawkynt/Polypiler/issues/4847)). Every
Cipher file with `createArray(length, value)` had one:

```cpp
std::vector<std::uint8_t> arr = ply_new_array<std::uint8_t>(length);
for (std::int64_t i = 0LL; i < length; ++i) {
  ply_at(arr, i) = 0u;
}
```

Only the first line is left, and for another value than zero it is `ply_filled_array<std::uint8_t>(length, value)`. The loop has to
stand right behind the new array, count by one from zero on, and end at the number the array was made with or at its length. A parameter
that is zero in every call of a private function counts as zero. It does not fire where the counter is used behind the loop, where the
value is computed in each pass, where the length is a float that may have a fraction, as `new Array(2.5)` throws but a loop up to 2.5
has three passes, or for an array of `true`, which the IR has no fill of.

## Interactions with other passes

runs in phase `optimize` after [#503](https://github.com/Hawkynt/Polypiler/issues/503), [#160](https://github.com/Hawkynt/Polypiler/issues/160) and alias analysis; enables [#156](https://github.com/Hawkynt/Polypiler/issues/156) (the stored values) and [#500](https://github.com/Hawkynt/Polypiler/issues/500).
