# O0062 — Specialize Python arbitrary-precision int to fixed-width integers or keep it exact

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** `PyIntSpecialization` (`Polypiler.Core.Optimize/Specialize`) narrows
> the IR's arbitrary-precision integer `bigint` to `i32`, `u32`, `i64` or `u64` where masks and ranges prove
> it, and keeps it exact everywhere else ([#494](https://github.com/Hawkynt/Polypiler/issues/494)). It is
> required: `translate` runs it at every level, `--opt none` included, unless `--disable-opt O0062` switches
> it off. Its range facts are its own, intra-procedural ones; the facts of
> [#253](https://github.com/Hawkynt/Polypiler/issues/253) and [#94](https://github.com/Hawkynt/Polypiler/issues/94)
> and run-time range guards on parameters ([#778](https://github.com/Hawkynt/Polypiler/issues/778)) stay open.

## What it does

A Python `int` never overflows. Algorithm code relies on that in two opposite ways: hashes emulate 32- and
64-bit registers by masking (`(h * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF`), and number-theoretic code needs
hundreds of bits. The Python frontend imports every `int` as `bigint`, which is exact at every magnitude
(PRD §6.2: "arbitrary precision is preserved or translation fails explicitly; no silent truncation
occurs"); this pass gives the first kind its native arithmetic back:

- **Range facts.** A variable of a function is held in the narrowest of `i32`, `u32`, `i64` and `u64` that
  holds every value assigned to it: constants, a mask `e & m` (which lies in `[0, m]` for an `m` that is not
  negative, whatever `e` is), arithmetic of bounded values, the counter of a loop whose test bounds it. The
  ranges are joined until nothing grows. A result is narrowed the same way when every `return` of its
  function bounds it, and each call widens it back. A parameter stays `bigint`: no contract bounds its callers.
- **The exact-range form.** An expression whose result and operands lie in one fixed-width type is computed
  in it: no operation can wrap there.
- **The mask form.** `e & m` with a mask below 2^64 computes `e` modulo 2^32 (a mask of up to 32 bits) or
  2^64 when `e` is built from `+ - *`, `& | ^`, negation, the complement and `<<` by a constant: their low
  bits depend only on the low bits of their operands. A leaf of any range - also a parameter - enters as
  its low bits. Negative intermediates are fine: `&` works on the infinite two's complement, which the
  wrapped value equals.
- **The conversion form.** A conversion of `e` that wraps to an integer of at most 64 bits is a mask too: it
  computes `e` modulo 2^32 or 2^64 by the same closure ([#3326](https://github.com/Hawkynt/Polypiler/issues/3326)).
  The JavaScript frontend writes one where it holds a masked `BigInt` in `u64`:
  `state = (state + 0x9E3779B97F4A7C15n) & 0xFFFFFFFFFFFFFFFFn` is the native sum `state + 0x9E3779B97F4A7C15`.

What is none of these stays `bigint`.

## Example

### Before

```python
def splitmix64(seed: int) -> int:
    z = (seed + 0x9E3779B97F4A7C15) & 0xFFFFFFFFFFFFFFFF
    z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & 0xFFFFFFFFFFFFFFFF
    z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & 0xFFFFFFFFFFFFFFFF
    return z ^ (z >> 31)
```

imports as `bigint` arithmetic throughout.

### After

```csharp
public static ulong splitmix64(global::System.Numerics.BigInteger seed) {
  unchecked {
    ulong z = 0;
    z = (ulong)(seed & ulong.MaxValue) + 11400714819323198485UL;
    z = (z ^ (z >> 30)) * 13787848793156543929UL;
    z = (z ^ (z >> 27)) * 10723151780598845931UL;
    return z ^ (z >> 31);
  }
}
```

`z` is proven in `[0, 2^64 - 1]` and held in `u64`; the masked multiplications are wrapping `u64`
multiplications; the parameter enters once as its low 64 bits. FNV-1a 32 becomes `Math.imul(h, 16777619) >>> 0`
in JavaScript.

## When it applies

- `e & m`, `m` a constant in `[1, 2^64 - 1]`: always - the low bits of `e` are computed in `u32` or `u64` as
  far as `e` is low-bit closed, and what is not (a right shift, a division, a remainder, a call) is computed
  exactly, in a fixed width where its own range proves that, and cut.
- `e % 2^k` and `e // 2^k`: the frontend writes them as `e & (2^k - 1)` and `e >> k`, which are exact floor
  semantics for every sign, so they take part.
- A variable, an expression or a result whose proven range fits 64 bits.

## How it is proven

`range-facts`: exact-range containment of interval arithmetic over `BigInteger` bounds, and the low-bit
closure of the listed operations (the lemma of demanded-bits narrowing). Validated against CPython 3.14:
FNV-1a 64 and 32, SplitMix64, xorshift64 and xorshift32 written the idiomatic way
(`tests/fixtures/optimize/o0062/hashes.py`) agree with CPython on the original source in the interpreter,
the emitted Python and the C# compiler's build, on arguments from 0 to beyond 2^70 and negative; node agrees
with the interpreter on the emitted JavaScript. No solver, no timeout path.

## Words across functions, in C++ and Go

The pass sees one function at a time. The C++ backend goes on over the whole module (`CppWords`,
[#3626](https://github.com/Hawkynt/Polypiler/issues/3626)). It first writes the functions of `bigint` that
are one operator where they are called, `AndN(a, b)` as `a & b`, by the rules of
[O0006](O0006-inlining.md#functions-that-are-one-operator-in-go-and-c). Then a variable, a parameter or
result of a function only the module calls, and an array a function makes for itself hold `std::uint64_t`
where either

- every value they are given is in `[0, 2^64)`: masks, types without a sign, `|`, `^`, shifts, sums, products
  and quotients of such, and what a counted loop gathers, eight times `value = value << 8 | next`; or
- every read needs their low 64 bits alone, the closure of the mask form, also through another such place.

A shift to the right by at most `k` needs `k` bits more than its result ([#4477](https://github.com/Hawkynt/Polypiler/issues/4477)): `(x >> 8n) & 0xFFFFFFFFn` reads
40 bits of `x`, a word is enough; `(x >> 33n) & 0xFFFFFFFFn` reads 65, `x` stays `PlyBigInt`, as it does where the
count is not bounded. A constant, a mask, the counter of a loop and the constants every call gives a parameter bound
a count, and so does a remainder by a constant ([#4487](https://github.com/Hawkynt/Polypiler/issues/4487)): `(i % 8) * 8` is at most 56,
also where the loop of `i` ends at a variable, as long as `i` begins at zero or above and only goes up. The round of SHA-512 as Cipher writes it, before and after:

```cpp
PlyBigInt s1 = xor_n(xor_n(rot_r64n(e, 14), rot_r64n(e, 18)), rot_r64n(e, 41));
PlyBigInt temp2 = and_n(s0 + maj, ply_big_mask64);
```

```cpp
std::uint64_t s1 = (rot_r64n(e, 14) ^ rot_r64n(e, 18)) ^ rot_r64n(e, 41);
std::uint64_t temp2 = s0 + maj;
```

`x >> n | x << 64 - n` in `rot_r64n` is `std::rotr(x, n)`. `--opt none` and `--disable-opt O0062` switch it off.

A counted loop that takes a number apart reads no more of it than its passes move down
([#4815](https://github.com/Hawkynt/Polypiler/issues/4815)). After `k` passes that move `c` bits each, a word still has the low `64 - k * c` bits of the
number, so eight passes over bytes are right. Before and after:

```cpp
PlyBigInt word = ply_at(words, i);
for (std::int32_t j = 0; j < 8; ++j) {
  bytes.push_back(static_cast<std::uint8_t>(word.low() & 255ULL));
  word = word >> 8;
}
```

```cpp
std::uint64_t word = ply_at(words, i);
for (std::int32_t j = 0; j < 8; ++j) {
  bytes.push_back(static_cast<std::uint8_t>(word & 255ULL));
  word >>= 8;
}
```

It stays `PlyBigInt` with a ninth pass, where a read needs more bits than are left in the last pass, where something reads
the variable behind the move or behind the loop, and where the loop can be reached again without a new number in it.
The other direction, `value = value << 8 | next`, takes as `next` also a variable of the pass and what a mask cuts out of another number.

A variable is judged in parts ([#4478](https://github.com/Hawkynt/Polypiler/issues/4478)): writes that reach a common read, through branches and loops, are one part
(the webs of Chaitin, SIGPLAN 1982). The parts that are words become one variable, the others keep the name:

```cpp
PlyBigInt x = PlyBigInt(static_cast<std::int64_t>(n)) * ply_big_value;
std::uint32_t high = static_cast<std::uint32_t>((x >> 64).low() & 4294967295ULL);
std::uint64_t x_2 = static_cast<std::uint64_t>((x.low() ^ 4660ULL) & 18446744073709551615ULL);
x_2 = static_cast<std::uint64_t>((x_2 ^ (x_2 >> 29)) & 18446744073709551615ULL);
```

A variable stays whole where a closure, a `try` or a `switch` names it, where a wide value comes around the loop to
its first read, and where each read of the word would only make a `PlyBigInt` of it again.

The same rules hold for more places than variables
([#3748](https://github.com/Hawkynt/Polypiler/issues/3748)):

- **a field** that is private or internal in the source, or whose name begins with an underscore, as JavaScript
  marks what others leave alone. Its class is no record and has no property for it. Fields of one name are one place;
- **a global** that is no static field of a class;
- **a method** that is private, internal or named with an underscore, and neither virtual nor an implementation of
  an interface nor used as a value: its parameters and its result.

The state of a 64-bit generator, and the step it makes, before and after:

```cpp
PlyBigInt state{};
PlyBigInt next();

this->state = PlyBigInt(static_cast<std::uint64_t>((this->state.low() + 11400714819323198485ULL) & ply_c_m));
return mix(this->state);
```

```cpp
std::uint64_t state{};
std::uint64_t next();

this->state = static_cast<std::uint64_t>((this->state + 11400714819323198485ULL) & ply_c_m);
return mix_words(this->state);
```

An exported function keeps its signature. Where the module itself calls it, the calls go to a private copy
`<name>Words` whose parameters or result are words; so do those of a public method that is not virtual and does not
use its object. A copy is made only where one of its parameters or its result is a word. A shift by a count is known where a counted loop bounds it: `state | b << i * 8` with a byte `b`
and `i` below 8 is a word, with `i` below 9 it is none.

An array or a list of words is a `std::vector<std::uint64_t>` also where it goes to another function, into such a
field or into a global ([#4006](https://github.com/Hawkynt/Polypiler/issues/4006)). All places between which the
module carries a reference are one group: a number that is no word, stored through one of them, keeps
`PlyBigInt` for all. The state of SipHash, before and after:

```cpp
void round(std::vector<PlyBigInt>& v);

ply_at(v, 1) = ply_at(v, 1) ^ ply_at(v, 0);
```

```cpp
void round(std::vector<std::uint64_t>& v);

ply_at(v, 1) = ply_at(v, 1) ^ ply_at(v, 0);
```

A helper every call shares, as `slice` and `fill` of JavaScript are, has a copy for the calls that give it words
where another one does not. A named constant, an element of a table of constants and `And32(x, 255)` are known to
be as wide as their values.

An exported function has its copies by the call as well ([#4750](https://github.com/Hawkynt/Polypiler/issues/4750)): a call that
gives words gets one of words, whatever another exported function passes on from outside. Copies that hold the same
places as words are one. The round of Kalyna, whose `SetKey_22` takes a key of any numbers, before and after:

```cpp
std::vector<PlyBigInt> t1 = add_key(msg, std::vector<PlyBigInt>{rw[0], rw[1]});
t1 = g128(t1, std::vector<PlyBigInt>{ply_at(rw, r), ply_at(rw, r + 1)});
```

```cpp
std::array<std::uint64_t, 2> t1 = add_key_words4(msg, std::vector<std::uint64_t>{rw[0], rw[1]});
t1 = g128_words2(t1, std::vector<std::uint64_t>{ply_at(rw, r), ply_at(rw, r + 1)});
```

A function of more than 2000 nodes has no copy. Where the copies of a module would pass 40000 nodes together, and for
methods, a function of at most 200 nodes has one copy for all its calls.

It does not fire where something else can reach the array: a closure, a reference, a loop over the collection, a
search in it, or a caller of the module. Fields, methods and functions such a caller may name keep their types.

The Go backend does the same with `uint64` and `*big.Int` (`GoBigWords`,
[#3924](https://github.com/Hawkynt/Polypiler/issues/3924)), and further through lists, parameters that are arrays,
and methods no other type can see or override; all arrays that may be one object change together. The module calls a
copy of a public function, `rotR64nWords`, whose own signature stays. Unexported fields and globals are words too
([#3936](https://github.com/Hawkynt/Polypiler/issues/3936)): the state of a generator is `s0, s1, s2, s3 uint64`.
An exported method has a copy as well ([#3979](https://github.com/Hawkynt/Polypiler/issues/3979)), unless something else
than its name may select it, and the public one of the two is a call of the copy
([#3980](https://github.com/Hawkynt/Polypiler/issues/3980)):

```go
func (c *City) Mix(v *big.Int) *big.Int {
	return new(big.Int).SetUint64(c.mixWords(plyBigLow(v)))
}
```

It keeps a body of its own where the copy would give another result for a number beyond 64 bits.

A read needs as many low bits as reach its result ([#3944](https://github.com/Hawkynt/Polypiler/issues/3944)): `n` bits of `x >> k` are `n + k` of `x`, and `x & m` needs
no more of `x` than `m` has. A variable that is assigned again in its own block has a type for each value
([#3945](https://github.com/Hawkynt/Polypiler/issues/3945)), and the counter of a loop bounds the counts of its shifts
([#3946](https://github.com/Hawkynt/Polypiler/issues/3946)). It does not fire where the bits needed pass 64, where a
count may be negative or 64, or where a lambda or a reference sees the variable.

A rotation is `bits.RotateLeft64(x, -n)`:

```go
s1 := bits.RotateLeft64(e, -14) ^ bits.RotateLeft64(e, -18) ^ bits.RotateLeft64(e, -41)
```

A shift of a word by a count that may be negative, or 64 and more, is no shift of the pass. Where only the low bits
of the result are read, the writer still needs no `*big.Int` ([#4307](https://github.com/Hawkynt/Polypiler/issues/4307)):
`(x >> BigInt(n)) & 0xFFn` is `plyShr64(x, n) & 255`, and `x >> n & 255` where `n` is never negative.

What a counted loop gathers may have a name in Go's pass, or come from a function of one operator
([#4330](https://github.com/Hawkynt/Polypiler/issues/4330)): a variable that is declared with its value and never
written again has the interval of that value.

```js
for (let i = 0; i < 8; i++) { const next = And32(b[i], 0xFF); v = (v << 8n) | BigInt(next); }
```

```go
for i := int32(0); i < 8; i++ {
	next := b[i] & 255
	v = v<<8 | uint64(next)
}
```

A `number` that becomes a `BigInt` on the way to a word or a count goes there at once
([#4329](https://github.com/Hawkynt/Polypiler/issues/4329), `GoNumberConversions`): `x << BigInt(n)` is
`plyBigLsh(x, plyFloatToInt32Checked(n))`, `BigInt(n) & 0xFFn` is `plyFloatLow64(n) & 255`. Read whole, as in
`x + BigInt(n)`, it stays a `*big.Int`.

## When it must not fire

- `2 ** n` for an unbounded `n` stays exact: `2 ** 64` is 18446744073709551616, not 0.
- `(a // b) & 0xFFFFFFFF`: the low 32 bits of a quotient depend on the high bits of the dividend - the
  division stays exact (`O0062 not applied (shape): 'F' statement 1: masked expression contains a call of 'PyFloorDivideInt'`);
  `(2**40 // 2) & 0xFFFFFFFF` is 0.
- `(a >> 3) & 0xFF` for an unbounded `a`: the shift pulls in bits above the mask and stays exact
  (`... contains >>`).
- `x << n` under a mask with a count that may reach the width: not narrowed (`shift count may reach
  width`); `(1 << 40) & 0xFFFFFFFF` is 0.
- A conversion that traps, `u64(a * b)` of a checked language: it needs the exact product to know that it
  does not fit. One of a right shift, a division, a remainder or a call keeps its exact operand.
- A value used unmasked as well as masked (`p = a * b; return (p & 0xFFFFFFFF) + p`): `p` stays exact.
- `-7 // 2` is -4 and `-7 % 2` is 1: the floor operations are the frontend's, which the pass keeps.
- The result of a method, of a function used as a value, of a function with a lambda in it and of a
  function the initializer of a global calls (`P = [q(5n), q(7n)]`, #2629) stays exact: only a direct
  call in a function is widened back. A variable a closure captures or a walrus (`:=`) assigns
  stays exact too: the closure and the binding name the variable itself.

## Switching it off

`--disable-opt O0062`. Every `int` then stays `bigint`; a target without an arbitrary-precision integer
refuses it with its own diagnostic - C# `net2.0` and `net3.5` with PLY1053, JavaScript below ES2020 with
PLY1152 - rather than with PLY0505 of the plan. `--explain-opt` writes each decision as a note:
`O0062 applied: & 0xFFFFFFFF -> u32 [wrap] (mask) [proof: range-facts]`, `O0062 applied: 'h' held in u64,
its values proven in [0, 18446744073709551615] [proof: range-facts]`, `O0062 applied: 'n' kept as
arbitrary-precision integer, ...`, `O0062 not applied (shape): 'F' statement 1: <reason>`.

## Interactions with other passes

Runs first, before the rules of the optimizer, on the module as the frontend made it; it touches only
`bigint`, so a module without one passes unchanged. What it narrows every later integer
pass sees as ordinary fixed-width arithmetic.
