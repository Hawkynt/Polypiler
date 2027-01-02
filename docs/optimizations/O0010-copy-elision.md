# O0010 — Elide aggregate and buffer copies whose source stays unchanged

<!-- status: planned -->
> **Status: planned.** Not implemented yet — tracked in [#503](https://github.com/Hawkynt/Polypiler/issues/503). Once implemented it is switched off with `--disable-opt O0010`.

## What it does

Value-semantic languages copy: a C# struct passed by value, a PowerBASIC UDT assigned to a temporary, a
JavaScript `slice()` taken only to iterate. When neither the copy nor the original is modified while both
are alive, the copy is pure cost — 64 KiB of it per call on some fixtures. PRD §4.8 (copy elision).

## Example

### Before

```
%t = Alloc.u8 16
Memory.Copy %t, %src, 16
%x = Load.u8 %t, 3
%y = Load.u8 %t, 7
```

### After

```
%x = Load.u8 %src, 3
%y = Load.u8 %src, 7
```

## When it applies

For `Memory.Copy dst, src, n` with constant or symbolic `n`: (1) `dst` is an allocation that does not
escape ([#82](https://github.com/Hawkynt/Polypiler/issues/82) escape fact) and whose only writes are this copy; (2) every read of `dst` lies within
`[0, n)` and is dominated by the copy; (3) on every path from the copy to each such read there is no write
that may alias `src[0, n)` — unknown calls and `Memory.Unknown` writes count as such writes
([#114](https://github.com/Hawkynt/Polypiler/issues/114)); (4) `src` is live (not freed, not out of scope) at every redirected read; (5) the copy is
a plain bitwise copy of [#121](https://github.com/Hawkynt/Polypiler/issues/121)/[#110](https://github.com/Hawkynt/Polypiler/issues/110), not a call. For forwarding, additionally `t` has no
reader other than the second copy and `a` is unmodified between the two copies. Identity of `dst` must be
unobservable: no pointer comparison or address-to-integer conversion on it.

## How it is proven

`alias-facts+effect-facts`: under (1)–(4) `dst[i] = src[i]` holds at every redirected read. No solver, no timeout path.

## When it must not fire

- `t = copy(a); a[3] = 9; return t[3]` — the copy exists precisely to keep the old value; eliding it returns 9.
- `f(a, a)` where the callee copies its first parameter and writes through the second: the two parameters alias.
- An unknown call between copy and read may write `src` (PRD §17.5).
- `src` is a stack buffer of a callee frame or is freed before the last read of the copy.
- The copy's address is compared with the source's address (`t == a`): after elision the comparison changes.

## Switching it off

`--disable-opt O0010`; active at `--opt balanced`, `speed`, `size` and `memory`, off at `--opt none`.

## Copies that are converted in C++

The general rule is still to come. The C++ backend does a part of it at the end of its legalization
(`CppElementCopies`, [#4365](https://github.com/Hawkynt/Polypiler/issues/4365)). A frontend writes
`Uint32Array.from(bytes)` as a copy of the bytes, a loop that converts each and a copy of the result:

```cpp
std::vector<std::uint8_t> t0 = std::vector<std::uint8_t>(*block);
std::vector<std::uint32_t> t1 = ply_new_array<std::uint32_t>(static_cast<std::int32_t>(t0.size()));
for (std::int32_t t2 = 0; t2 < static_cast<std::int32_t>(t0.size()); ++t2) {
  ply_at(t1, t2) = static_cast<std::uint32_t>(ply_at(t0, t2));
}
std::vector<std::uint32_t> b = std::vector<std::uint32_t>(t1);
```

It is `std::vector<std::uint32_t> b = std::vector<std::uint32_t>(block->begin(), block->end());`. The first copy is read by the
loop alone, which runs right behind it, so nothing can change the source between the two. A part of a join
([O0451](O0451-multi-concatenation.md)) that is a copy is read where the original is, unless a part behind the first one
may write anything. It does not fire where the copy or the counter is read again, where the loop leaves elements out, or where a
conversion traps or saturates.

A loop over a variable that is read elsewhere as well is such a copy too
([#4765](https://github.com/Hawkynt/Polypiler/issues/4765)). `const result = Uint8Array.from(block)` came as

```cpp
std::vector<std::uint8_t> t0(block.size());
for (std::int32_t t1 = 0; t1 < static_cast<std::int32_t>(block.size()); ++t1) {
  t0[t1] = block[t1];
}
std::vector<std::uint8_t> result = std::move(t0);
```

and is `std::vector<std::uint8_t> result = std::vector<std::uint8_t>(block.begin(), block.end());`, which sets no element to zero
first. It does not fire for a source in a field, a loop to another number than the length, or an array of anything but numbers.

The length may have a name right in front of the loop, and a text may take the copy
([#4774](https://github.com/Hawkynt/Polypiler/issues/4774)). `String.fromCharCode(...bytes)` came as

```cpp
std::int32_t n = static_cast<std::int32_t>(a.size());
std::vector<std::uint16_t> u = ply_new_array<std::uint16_t>(n);
for (std::int32_t i = 0; i < n; ++i) {
  u[i] = static_cast<std::uint16_t>(a[i]);
}
return ply_str_of_units(u);
```

and is `return std::u16string(a.begin(), a.end());`. It does not fire where a statement stands between the length and the loop, as a
list may grow there. Elements that are no integers stay a loop over `ToUint32`, and the text is made of its units.

A slice of a whole list is such a copy too (`CppListCopies`, [#4401](https://github.com/Hawkynt/Polypiler/issues/4401)).
`a.slice()` is a call of the function that slices from any position to any other, which clamps both:

```cpp
std::vector<std::uint8_t> c = slice0(a, 0, 2147483647);
```

It is `std::vector<std::uint8_t> c = std::vector<std::uint8_t>(a);`, and a join or a converted copy that takes it reads `a`
itself. The function is found by its body. It does not fire where a variable gives a position, where the constants leave an element
out, `a.slice(1)`, or for lists of objects.

## Texts of one unit that are units in C++

JavaScript has no character: `String.fromCharCode(b)` and `s[i]` are texts, and a test for a digit compares texts. `CppUnitTexts`
([#5035](https://github.com/Hawkynt/Polypiler/issues/5035)) runs ahead of O0030 and makes the variable the unit:

```cpp
std::string char_ = std::string(1, static_cast<char>((*data)[i]));
if ((ply_str_cmp(char_, std::string("0")) >= 0) && (ply_str_cmp(char_, std::string("9")) <= 0)) {
```

becomes

```cpp
std::uint16_t char_ = static_cast<std::uint16_t>((*data)[i]);
if ((static_cast<std::int32_t>(char_) >= 48) && (static_cast<std::int32_t>(char_) <= 57)) {
```

`char.charCodeAt(0)` is the variable and its length 1, a pattern of one class is asked about the unit, and a character that may be
missing, `s.charAt(i) === 'y'`, is compared where it is there: it is less than any unit and equal to none. One place may still need the
text, which is made there. It does not fire where the variable is written again, where a closure or a reference knows it, or where two
places or one in a loop need the text.

## Copies that are moves in C++

A container with one name is a value in C++, so giving it to another variable copies all its elements. `CppLastUses`
([#4588](https://github.com/Hawkynt/Polypiler/issues/4588)) finds the uses no later statement follows, and the writer moves there:

```cpp
// before
left = next;
this->h = std::make_shared<std::vector<std::uint32_t>>(t);
return std::vector<std::uint8_t>(t);
// after
left = std::move(next);
this->h = std::make_shared<std::vector<std::uint32_t>>(std::move(t));
return t;
```

The second and the third are copies the source asks for, `[...t]`, of numbers or truth values, that nothing could tell from `t` itself.
A use is no last one where the statement names the variable twice, where a statement behind it, another part of a `try` or a `switch`
around it or the next round of a loop may read it, or where a closure, a view, a sequence or a row still reads the elements. It does not fire for parameters, tables
and shared containers.

A variable that is given another container before anything reads it shows the old one to nobody either
([#4673](https://github.com/Hawkynt/Polypiler/issues/4673)):

```cpp
// before
left = right;
right = std::move(next);
// after
left = std::move(right);
right = std::move(next);
```

It stays a copy where a `break` or a `continue` between the two goes to a statement that reads `right`, and in a `try` whose handler,
`finally` block or what follows it reads `right`, as the new value may throw.

A round that copies a half before it computes the new one needs the copy in that order only. `CppKeptHalves`
([#4674](https://github.com/Hawkynt/Polypiler/issues/4674)) computes first:

```cpp
// before
std::vector<std::uint8_t> temp = std::vector<std::uint8_t>(right);
right = this->xor_bits(left, this->feistel_function(right, key));
left = std::move(temp);
// after
std::vector<std::uint8_t> temp = this->xor_bits(left, this->feistel_function(right, key));
left = std::move(right);
right = std::move(temp);
```

It does not fire where the round, or a function it calls, writes into the half or replaces it before that, where the copy is named once
more, or where a closure captures one of the two.

## Slices that are views in C++

A block of a message is mostly a slice that is only looked into. `CppReadSlices`
([#4592](https://github.com/Hawkynt/Polypiler/issues/4592)) makes its variable a view of the elements where they are:

```cpp
// before
std::vector<std::uint8_t> block = slice0(data, i, i + 16);
// after
std::span<const std::uint8_t> block = slice0_view(ply_view_of<std::span<const std::uint8_t>>(data), i, i + 16);
```

`slice0_view` clamps the positions as `slice0` does. Every use of the variable reads an element or the length, or copies them.
From the slice to the last of these uses nothing writes the elements or changes the length of the list, in the function or in what it
calls, and nothing gives the variable, field or global that holds the list another one. What follows the last use counts no longer, and
an array or a list the function makes itself is none it was given
([#4670](https://github.com/Hawkynt/Polypiler/issues/4670)): `const tag = this.buffer.slice(-16)` is a view where `this.buffer = []` ends the
function, and so is a block beside which `const out = []` is filled. It does not fire
where the slice is kept, captured by a closure or shown by a view that lasts longer, for slices of rows and of results of calls, or where a write goes through a
view or a second name that may show the same elements:

```js
const c = d.slice(0, 2);
d[0] = 9;
return c[0]; // the element before the write: a copy
```

A block that is passed on is one as well where the function only reads it
([#4664](https://github.com/Hawkynt/Polypiler/issues/4664)). `CppReadParameters` finds the parameters of functions and methods that only
read an element or the length, copy or slice what they are given, or pass it to such a parameter, and those a view is passed to become views:

```cpp
// before
std::vector<std::uint8_t> encrypt_block(const std::vector<std::uint8_t>& block);
std::vector<std::uint8_t> block = slice0(*this->input_buffer, i, i + 16);
std::vector<std::uint8_t> out = this->encrypt_block(block);
// after
std::vector<std::uint8_t> encrypt_block(std::span<const std::uint8_t> block);
std::span<const std::uint8_t> block = slice0_view(*this->input_buffer, i, i + 16);
std::vector<std::uint8_t> out = this->encrypt_block(block);
```

All methods of a slot change together. The block stays a copy where the function, or anything it calls, writes the block or what it is taken
from, keeps it, gives it back, tests it for `null` or walks it by `foreach`, where a list it may be taken from changes its length meanwhile,
and for constructors, function values, iterators and functions a caller of the module can name that are no methods:

```js
function hit(c, d) { d[0] = 66; return c[0]; }
return hit(d.slice(0, 2), d); // the element before the write: a copy
```

A slice that is made for a join or a conversion of elements is read where it is
([#4669](https://github.com/Hawkynt/Polypiler/issues/4669)). `[...a.slice(n), ...a.slice(0, n)]` allocates the result alone:

```cpp
// before
return ply_join<std::uint8_t>(slice0(a, n, 2147483647), slice0(a, 0, n));
// after
return ply_join<std::uint8_t>(slice0_view(a, n, 2147483647), slice0_view(a, 0, n));
```

It is copied where another part writes the elements, `[...a.slice(0, 2), ...change(a)]`.

## Names of fields that are references in C++

A variable that only looks into the list of a field or a global is no second owner of it. `CppRowReferences`
([#4780](https://github.com/Hawkynt/Polypiler/issues/4780)) makes it a reference to the place, as it does with a row of an array of
arrays ([#4075](https://github.com/Hawkynt/Polypiler/issues/4075)):

```cpp
// before
std::vector<std::shared_ptr<KeySize>> sizes = this->key_sizes;
std::shared_ptr<std::vector<std::uint8_t>> t2 = this->input_buffer;
t2->push_back(value);
// after
const auto& sizes = this->key_sizes;
auto& t2 = this->input_buffer;
t2.push_back(value);
```

In the second case the field owned its list together with the variable, and was a `std::shared_ptr<std::vector<T>>` in every function for it.
It is a `std::vector<T>` where no other name is left. Nothing behind the declaration, nor anything called there, may give the field, the
global, or a field or variable on the way to it another value:

```js
const t = this.items;
this.reset(); // this.items = []
return t[0];  // the list before: both names stay
```

It does not fire either where the variable is given another list, returned, kept or captured by a closure, for a field of an object that a call
gives or that is an element of a list, for a volatile field or global, and in iterators and asynchronous functions.

## Interactions with other passes

runs in phase `optimize` after [#160](https://github.com/Hawkynt/Polypiler/issues/160) and alias analysis; enables [#500](https://github.com/Hawkynt/Polypiler/issues/500), [#504](https://github.com/Hawkynt/Polypiler/issues/504) and [#507](https://github.com/Hawkynt/Polypiler/issues/507).
