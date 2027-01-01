# O0627 — Test divisibility by a constant with one multiplication

<!-- status: implemented -->
> **Status: implemented.** The rule `O0627DivisibilityByInverse` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript target ([#4627](https://github.com/Hawkynt/Polypiler/issues/4627)). Switched off with `--disable-opt O0627`.

## What it does

`x % 3 == 0` needs no remainder. Multiplied by the inverse of 3 modulo 2^32, a multiple of 3 becomes its
quotient, which is at most ⌊(2^32 − 1) / 3⌋, and every other number becomes something larger. One wrapping
multiplication and one unsigned comparison are left.

It runs where the target's capability table says that is cheaper (`RuleTarget.DivisibilityByProduct`).
JavaScript says so. V8 computes a remainder by a constant from a reciprocal, with two multiplications and a
subtraction. In node 24.22.2 on an x86-64 desktop, one test of an array element took, the loop included:

| Divisor | `v % d === 0` | with the inverse |
| --- | --- | --- |
| 3 | 2.8 ns | 2.4 ns |
| 7 | 1.8 ns | 1.4 ns |
| 10 | 1.5 ns | 1.3 ns |
| 12 | 1.3 ns | 1.2 ns |

An engine at ECMAScript 5 has no `Math.imul`, so the remainder stays there (`target-capability`). The
compilers of C++ and Rust do the rewrite themselves, and the readable `%` stays for them and for the other
targets.

## Example

`polypiler translate Snippet.cs --from csharp --to javascript` on

```csharp
public static bool Three(uint x) => x % 3 == 0;
public static bool Twelve(uint x) => x % 12 == 0;
public static bool Signed(int x) => x % 3 == 0;
```

### Before

With `--disable-opt O0627`:

```js
export function Three(x) {
  return ((x % 3) >>> 0) === 0;
}
```

### After

```js
export function Three(x) {
  return (Math.imul(x, 2863311531) >>> 0) <= 1431655765;
}

export function Twelve(x) {
  return (((x & 3) >>> 0) === 0) && ((Math.imul(x, 2863311531) >>> 0) <= 1431655765);
}

export function Signed(x) {
  return ((Math.imul(x, -1431655765) + 715827882) >>> 0) <= 1431655764;
}
```

## When it applies

- A 32-bit remainder by a constant from 3 that is no power of two, compared with `==` or `!=`.
- **Unsigned:** compared with 0 or with any other remainder `c` of the divisor, which is subtracted first.
- **Signed:** compared with 0. The offset moves the multiples from both sides of zero into one range.
- **An even divisor:** its power of two is tested by a mask in front, for a variable compared with 0.

## How it is proven

That the odd part of the divisor times its inverse is 1 modulo 2^32 is computed in exact integers and is
the certificate (`validated-rule`; Granlund and Montgomery 1994, section 9; Warren, *Hacker's Delight*,
10-17). `DivisibilityByInverseTests` compares the rewritten comparison with the remainder for every divisor
from 3 to 1000 at the edge values and random ones, and for chosen divisors on every 32-bit value.

## When it must not fire

- The remainder is used for anything else (`var r = x % 3; if (r == 0) …; return r;`).
- A signed remainder compared with another value than 0: −3 read as unsigned is no multiple of 3.
- A power of two, which a mask tests, and the divisors 0, 1 and those below 0.
- An even divisor of a computed value, which the mask would compute again.
- 64-bit integers, whose product JavaScript has only as a `BigInt`.

## Switching it off

`--disable-opt O0627`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs after O0126 and O0127, in the order of the numbers. A remainder that O0127 computes from a quotient
is a subtraction and no longer matches.
