# O0015 — Remove bounds checks proven redundant and attach a reusable bounds proof

<!-- status: planned -->
> **Status: planned.** Not implemented yet — tracked in [#502](https://github.com/Hawkynt/Polypiler/issues/502). Once implemented it is switched off with `--disable-opt O0015`.

The C++ backend has a part of it of its own ([#4128](https://github.com/Hawkynt/Polypiler/issues/4128),
[#4522](https://github.com/Hawkynt/Polypiler/issues/4522),
[#4589](https://github.com/Hawkynt/Polypiler/issues/4589),
[#4692](https://github.com/Hawkynt/Polypiler/issues/4692),
[#4763](https://github.com/Hawkynt/Polypiler/issues/4763),
[#4863](https://github.com/Hawkynt/Polypiler/issues/4863),
[#4878](https://github.com/Hawkynt/Polypiler/issues/4878),
[#4927](https://github.com/Hawkynt/Polypiler/issues/4927),
[#5029](https://github.com/Hawkynt/Polypiler/issues/5029),
[#5032](https://github.com/Hawkynt/Polypiler/issues/5032)), described in [C++](#c).

## What it does

Safe source languages check every index; C targets and assembly check none. Translating C# to C must not
lose the checks that can fail, and translating C to C# must not gain a check per byte where the loop bound
already proves safety. PRD §6.3 makes this the first proof-driven optimization scenario: the optimized IR
"carries a reusable bounds proof", the backend "may emit unchecked pointer/array accesses where legal", and
an unknown call that may shorten the collection invalidates the facts.

## Example

### Before

```
// guard already executed: %g = ICmp.ule.u32 %n, Length(%dst); Br %g, loop, fail      (and %n = Length(%src))
loop:
  %i = Phi.u32 [pre: 0], [loop: %i2]
  %v = Load.u8[bounds] %src, %i
  Store.u8[bounds] %dst, %i, %v
  %i2 = Add.u32[wrap] %i, 1
  %c = ICmp.ult.u32 %i2, %n
  Br %c, loop, exit
```

### After

```
loop:
  %v = Load.u8[inbounds #1] %src, %i        // #1: 0 <= %i < %n = Length(%src)
  Store.u8[inbounds #2] %dst, %i, %v        // #2: 0 <= %i < %n <= Length(%dst)
```

## C++

`CppListStores` walks every function once and tells of each element whether `i < length` holds: by a condition, also against a
variable that was given the length or the smaller of two, by an access in an earlier statement, and by the length the container was made with.
`CppProvenRanges` tells whether `0 <= i`, unless a comparison without a sign or the earlier access says so. Where both hold,
the element is a subscript of its `std::vector`, which g++ can read several at a time; anywhere else it is `ply_at`, which throws.

```cpp
// before
for (std::int32_t i = 0; i < static_cast<std::int32_t>(a.size()); ++i) {
  ply_at(r, i) = static_cast<std::uint8_t>(ply_at(a, i) ^ ply_at(b, i));
}
// after
for (std::int32_t i = 0; i < static_cast<std::int32_t>(a.size()); ++i) {
  r[i] = static_cast<std::uint8_t>(a[i] ^ ply_at(b, i));
}
```

An array keeps its length, so only a write of the variable, field or global that holds it ends what is known; a list loses it where one of its type
may get shorter as well. A view, `std::span`, has one length until its variable is given another view, and a table of the module has one
whatever runs. The order of the operands of C++ is open: of `a[n] * a[n]` both keep the test. So does `i <= a.Length`,
an index only known to be below the length, `if (n < a.Length) a[n]`, and `a[i + 1]` below `i < a.Length`.
A test of `(int)n` with an `n` of 64 bits tells of its low 32 bits alone: the subscript stays `a[static_cast<std::int32_t>(n)]`, unless
the range of `n` is known to fit.
The check of a number read from bytes counts for each of them: behind `ply_load_endian<std::uint32_t, true>(a, n)` the elements `a[n]` to
`a[n + 3]` are subscripts ([#4714](https://github.com/Hawkynt/Polypiler/issues/4714)).

What the callers of a function know goes on into it ([#4927](https://github.com/Hawkynt/Polypiler/issues/4927)): where only calls of the
module reach it, each parameter starts with the least number of elements any of them passes.

```cpp
// every call passes an array of 4 elements or more: before
static void turn(std::vector<std::int32_t>& s, std::int32_t k) { std::int32_t t = ply_at(s, 0); … ply_at(s, 3) = t; }
// after
static void turn(std::vector<std::int32_t>& s, std::int32_t k) { std::int32_t t = s[0]; … s[3] = t; }
```

A public function, a function used as a value, one with default values, a constructor and a virtual method keep their tests, as other code may call
them; so do the functions of a circle of calls through others, and the body of a sequence, which runs later. One call with an array of an
unknown length, or `null`, is enough to keep them. A function that calls itself has what all of its calls pass.
A variable keeps its length where it is given another array as long: `acc = Mix(acc, x)`, also in a loop, where every array the loop gives
it has to be. A function that gives back a new array on one path and a parameter on another gives the shorter of both.

A view that is all of new memory is the array itself ([#5029](https://github.com/Hawkynt/Polypiler/issues/5029)), so its length is known,
here and in the functions it is given to:

```cpp
// Span<uint> state = stackalloc uint[16]; state[12] = counter; Core(state); - before
std::array<std::uint32_t, 16> ply_sa1{};
std::span<std::uint32_t> state(ply_sa1.data(), ply_sa1.size());
ply_at(state, 12) = counter;
core(state);
// after
std::array<std::uint32_t, 16> state{};
state[12] = counter;
core(state);
```

So is a `Span<T>` of a new array. The memory has a known length and room in the frame, its elements are numbers, and the variable is never
given another view; one a reference to an element is taken of, `ref state[1]`, stays a `std::span`.

The integers every call passes go into the function as well ([#5032](https://github.com/Hawkynt/Polypiler/issues/5032)): it starts with the smallest
and the largest number of all calls.

```cpp
// every call is one like quarter_round(x, 0, 4, 8, 12), x of 16 elements: before
static void quarter_round(std::span<std::uint32_t> x, std::int32_t a, …) { ply_at(x, a) += ply_at(x, b); … }
// after
static void quarter_round(std::span<std::uint32_t> x, std::int32_t a, …) { x[a] += x[b]; … }
```

A sum that cannot overflow with these numbers and a shift by one of them lose their conversions, `8 * column` for
`static_cast<std::int32_t>(8u * static_cast<std::uint32_t>(column)) & 31`. The functions named above keep their tests here too, and so does
one that calls itself: one call with any number, or one in a closure, is enough.

A number read or written at the start of a part of a buffer is read at the offset of the part, so that one check is left of two:

```
ReadUInt32LittleEndian(data[pos..])     ply_load_endian<std::uint32_t, true>(ply_view_slice(data, pos), 0)     before
                                        ply_load_endian<std::uint32_t, true>(data, pos)                        after
```

The check that is left finds every offset the other one does, with the same exception. A part with a length counts where that is the
length of the number, `data[8..12]`: a longer one may not fit where the number does. A write keeps its part where the value may trap or
write, as the part is checked before the value is computed. `--disable-opt O0015` switches this part off.

A test of an index against the length is a constant where the same facts answer it ([#4763](https://github.com/Hawkynt/Polypiler/issues/4763)).
JavaScript ignores a write behind the end of a typed array, so its frontend tests the index of each:

```
result = new Uint8Array(16)             std::uint8_t t4 = v;                                                   before
result[15] = v                          if (result.size() > 15u) { result[15] = t4; }
                                        result[15] = v;                                                        after
```

The index has to be from 0 on and below the length where the test stands. So the test stays for `result[16]`, for a counter that may
reach 16, for an array that one path replaces by a shorter one, and for an array somebody else made. The variable `t4` of the frontend goes
where nothing else reads it; it stays where its value reads an element, unless the length the array was made with is the proof, as C++ leaves
open which side of an assignment is looked up first. `--disable-opt O0015` switches this part off.

The units of a text go by the same facts ([#4863](https://github.com/Hawkynt/Polypiler/issues/4863)). `charCodeAt` is `NaN` outside of it, so the
frontend of JavaScript tests both ends of the index:

```
for (let i = 0; i < s.length; i++)      bytes.push_back(static_cast<std::uint8_t>((((i >= 0) && (i < …size())) ? … ply_str_at(s, i) : 0) & 127));      before
  bytes.push(s.charCodeAt(i) & 127);    bytes.push_back(static_cast<std::uint8_t>(static_cast<std::uint8_t>(s[i]) & 127));                              after
```

A text never changes, so what is known of it lasts until its variable, field or global is given another one. `i >= 0` is answered by the range
of `i` alone. A unit at an index nothing shows to be inside is `ply_str_at(s, i)`, which throws.

An index that counts down stays below the length it started below ([#4878](https://github.com/Hawkynt/Polypiler/issues/4878)):

```
for (let i = a.length - 1; i >= 0; i--) sum += a[i];      sum += (i < …a.size()) ? a[i] : 0;      before
                                                          sum += a[i];                            after
```

Every write to `i` in the loop has to take a constant from it, and the ranges have to show that none of them wraps: one step below the least
number is the largest one. The loop may not give the array's variable another value, nor shorten the list. A loop from `a.length` whose step
stands in front of the access is the same, as is `a[i - 1]` behind a condition `i > 0`; one from `n` keeps its test, and so does
`while (i--)`, whose step is part of the condition.

## When it applies

At the access, [#88](https://github.com/Hawkynt/Polypiler/issues/88) must prove `0 ≤ index` and `index < Length(array)` for the index *value as
used* — after any wrapping arithmetic — where `Length(array)` is the length at the access. Length stability:
between the point where the length relation was established and the access there is no instruction that may
change the array's length or replace the array: fixed-length arrays are always stable; resizable collections
are invalidated by any call or store whose effect set ([#114](https://github.com/Hawkynt/Polypiler/issues/114)) may write the collection header,
including unknown calls when the collection has escaped ([#82](https://github.com/Hawkynt/Polypiler/issues/82)). Index arithmetic must be shown not
to wrap: `i + 1 < n` proves `i + 1` in range only if `i + 1` did not overflow. Signed indices need the lower
bound explicitly. An answer of `Unknown` keeps the check.

## How it is proven

`range-facts+smt-bitvector`: each `BoundsProof` lists the facts used (with their defining instructions) and is discharged by [#71](https://github.com/Hawkynt/Polypiler/issues/71) with a work budget; out of work the check stays (a `not applied (proof)` remark with the detail `proof work limit`).

## When it must not fire

- `for (i = 0; i <= n; i++) a[i]` with `n = Length(a)`: the last iteration is out of range.
- `a[i + 1]` inside `for (i = 0; i < n; i++)`: `i + 1` reaches `n`.
- A call to an unknown function inside the loop may shorten a list that has escaped (PRD §6.3).
- `u32` index arithmetic `a[i * 4]` with `i` up to 2^30: `i * 4` wraps to 0 — in range by accident for some values, out of range for others; the fact must be about the wrapped value.
- A signed index proven `< n` but possibly negative.
- `n ≤ Length(src)` proven, but the access is to `dst`.

## Switching it off

`--disable-opt O0015`; active at `--opt balanced`, `speed`, `size` and `memory`, off at `--opt none`.

## Interactions with other passes

runs in phase `optimize` after [#508](https://github.com/Hawkynt/Polypiler/issues/508) (hoisted lengths), [#160](https://github.com/Hawkynt/Polypiler/issues/160) (which calls can resize) and range analysis; enables [#510](https://github.com/Hawkynt/Polypiler/issues/510), [#511](https://github.com/Hawkynt/Polypiler/issues/511) and [#513](https://github.com/Hawkynt/Polypiler/issues/513), which require trap-free loop bodies, and unchecked emission in the backends.
