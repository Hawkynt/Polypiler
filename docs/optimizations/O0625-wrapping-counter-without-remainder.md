# O0625 — Advance a ring index with a comparison instead of a remainder

<!-- status: implemented -->
> **Status: implemented.** The rule `O0625WrappingCounter` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript and C++ targets ([#4625](https://github.com/Hawkynt/Polypiler/issues/4625)). Switched off with `--disable-opt O0625`.

## What it does

`head = (head + 1) % size` divides at every step, and the quotient is 0 at all but one of them. With the index below
the size, the sum is the result, or the size itself, which becomes 0.

It runs where the target says that a comparison is cheaper (`RuleTarget.WrapByComparisonBits`): 64 bits for C++, 32 for
JavaScript. Time for one step of an index, each step waiting for the one before, on an x86-64 desktop:

| | `(h + 1) % n` | comparison | `(h + 1) % 100` | comparison |
| --- | --- | --- | --- | --- |
| node 24.22.2, `n` = 100 | 13.6 ns | 2.4 ns | 10.3 ns | 2.2 ns |
| GCC `-O2`, `n` = 100 | 13.6 ns | 1.7 ns | 11.8 ns | 2.4 ns |

In Python the choice took 130 ns and the remainder 122 ns, so Python keeps the remainder.

## Example

`polypiler translate Ring.cs --from csharp --to javascript` on

```csharp
if (size <= 0 || size > data.Length) return -1;
var head = 0;
for (var i = 0; i < steps; ++i) {
  sum = sum * 3 + data[head];
  head = (head + 1) % size;
}
```

### Before

```js
let dividend = (head + 1) | 0;
if (size === 0) {
  throw new DivideByZeroError("divide by zero");
}
if ((size === (-1)) && (dividend === (-2147483648))) {
  throw new OverflowError("integer overflow");
}
head = (dividend % size) | 0;
```

### After

```js
head = (((head + 1) | 0) === size) ? 0 : ((head + 1) | 0);
```

Of two constants the comparison is computed here: `(hour + 7) % 24` is `hour >= 17 ? hour - 17 : hour + 7`.

## When it applies

- `(i + k) % n` of 32 or 64 bits, `n` and `k` each a variable or a constant.
- `n` is above 0, and `k` is from 0 to `n`.
- `i` is from 0 to below `n`. Either the flow of the function shows it, by a condition or by its range; or `i` is a
  variable that only ever holds 0, a start below `n` and its own steps, and `n` never changes.
- `i + k` does not overflow. For a step of 1 that follows from `i < n`.

## How it is proven

The bounds are facts of the range and the relational analysis at that place; without them the rule does not fire. With
`0 ≤ i < n` and `0 ≤ k ≤ n` the sum is below `2n`, so its remainder is the sum itself or the sum less `n`.
`WrappingCounterTests` also runs 5,000 random functions with and without it, some of them with a guard that is
missing or wrong.

## When it must not fire

- An index that may start outside: for `i` = 10 and `n` = 10 the remainder is 1, and the comparison would give 11.
- A size that may be 0: the remainder fails, and the comparison would hide it.
- A size that changes, or is declared again in a loop: the index may be above the new one.
- An index a closure, a reference or an increment within an expression changes.
- A size that is a power of two: the remainder is a mask.
- `(i + n - 1) % n` and a size written `data.Length` are not recognized.

## Switching it off

`--disable-opt O0625`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It asks the flow of the function as the rules before it left it. A range test written as one comparison (O0633) still
bounds its variable for the range analysis.
