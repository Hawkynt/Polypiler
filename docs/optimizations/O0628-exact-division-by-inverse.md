# O0628 — Divide with a multiplication when the remainder is known to be zero

<!-- status: implemented -->
> **Status: implemented.** The rule `O0628ExactDivision` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript and C++ targets ([#4628](https://github.com/Hawkynt/Polypiler/issues/4628)). Switched off with `--disable-opt O0628`.

## What it does

A byte offset divided by the size of a record leaves no remainder. The quotient is then the product of the offset
with the inverse of the size modulo two to the width: `12 = 3 · 4`, so `offset / 12` is `(offset >> 2) * 0xAAAAAAAB`,
as `3 · 0xAAAAAAAB` is 1 modulo 2³². No high half of a product and no correction of the sign is needed, and a power of
two is a shift alone.

The compiler of the target cannot do this itself, as it does not see that the remainder is zero. It runs where the
target says how wide its cheap product is (`RuleTarget.ExactDivisionBits`): 64 bits for C++, 32 for JavaScript, whose
64-bit integers are BigInts. The fastest of several runs, for one division in a loop over 65,536 numbers, on an x86-64 desktop:

| | `x / 12` | product | `x / 8` | shift |
| --- | --- | --- | --- | --- |
| node 24.22.2, 32 bits | 3.2 ns | 2.0 ns | 2.5 ns | 1.7 ns |
| Clang `-O2`, 32 bits | 1.6 ns | 1.2 ns | 1.8 ns | 1.4 ns |
| Clang `-O2`, 64 bits | 2.4 ns | 1.3 ns | | |

An unsigned division gains nothing in C++ and stays. Python was measured, too, and is slower with either form.

## Example

`polypiler translate Snippet.cs --from csharp` on

```csharp
public static int Records(int first, int last) {
  if (first < 0 || first > 1000 || last < 0 || last > 1000) return 0;
  var start = first * 12;
  var end = last * 12;
  return (end - start) / 12;
}
```

### Before

```cpp
return (end - start) / 12;
```

```js
return (((end - start) | 0) / 12) | 0;
```

### After

```cpp
return static_cast<std::int32_t>(static_cast<std::uint32_t>((end - start) >> 2) * 2863311531u);
```

```js
return Math.imul(((end - start) | 0) >> 2, -1431655765);
```

## When it applies

- A signed division by a constant other than 0, 1 and −1, of 32 or 64 bits.
- The flow of the function proves the dividend a multiple of the divisor: a product with it, a counter that steps by
  it, and sums and differences of such numbers, each where its bounds show that it does not overflow.

## How it is proven

That nothing remains is a fact of the congruence and the range analysis at that place ([#84](https://github.com/Hawkynt/Polypiler/issues/84));
without it the rule does not fire. For a multiple `q · o · 2^k` the shift gives `q · o` exactly, and the product with
the inverse of `o` gives `q` modulo two to the width (Granlund and Montgomery 1994, section 9). `ExactDivisionTests`
also runs 5,000 random functions with and without it.

## When it must not fire

- `length / 12` with `length` from outside: for 40 the product is 2,863,311,534 and not 3.
- `n * 12 / 12` with any `n`: the product may have wrapped, and is no multiple then.
- A dividend the same statement changes.
- The condition of a `while` whose body holds a `continue`: what holds at the end of the body need not hold there.

## Switching it off

`--disable-opt O0628`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It asks the flow of the function as the rules before it left it. A range test written as one comparison (O0633) still
bounds its variable for the range analysis. A division with a remainder is left to the target's compiler (O0009).
