# O0633 — Test a value against two constant bounds with one unsigned comparison

<!-- status: implemented -->
> **Status: implemented.** The rule `O0633RangeTest` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript target ([#4632](https://github.com/Hawkynt/Polypiler/issues/4632)). Switched off with `--disable-opt O0633`.

## What it does

`c >= 48 && c <= 57` is two comparisons and often two branches. Below 48 the difference `c - 48` wraps to a
large unsigned number, so `(uint)(c - 48) <= 9` is the same test with one comparison.

It runs where the target's capability table says that is cheaper (`RuleTarget.RangeByOneComparison`).
JavaScript says so: V8 keeps both comparisons and both branches. In node 24.22.2 on an x86-64 desktop,
counting the matches in an array of mixed values took 2.2 ns an element with the pair and 0.5 ns with one
comparison (2.6 ns and 1.2 ns on a `Uint8Array`).

Every other target keeps the pair. The compilers of C++ and Rust fold it themselves. PowerBASIC has no
cheap wrap to an unsigned number: the difference would go through two functions on extended numbers, which
cost far more than the second comparison. Batch has no unsigned comparison at all.

## Example

`polypiler translate Snippet.cs --from csharp --to javascript` on

```csharp
public static bool Digit(int c) => c >= 48 && c <= 57;
public static bool NoDigit(char c) => c < '0' || c > '9';
```

### Before

With `--disable-opt O0633`:

```js
export function Digit(c) {
  return (c >= 48) && (c <= 57);
}
```

### After

```js
export function Digit(c) {
  return ((c - 48) >>> 0) <= 9;
}

export function NoDigit(c) {
  return ((c - 48) >>> 0) > 9;
}
```

## When it applies

- Two comparisons of one integer of up to 32 bits with constants, joined by `&&`, or the complement joined
  by `||`. The value may stand on either side and either comparison may be strict.
- The lower bound is not above the upper one.
- The value has no effect and cannot trap, so that reading it once is the same.

## How it is proven

An SMT solver proves every replacement equivalent for all values of the operand (`smt-bitvector`); without
that proof the rule does not fire. `RangeTestTests` also compares both forms on every 8- and 16-bit value and
at the edges of the wider ones.

## When it must not fire

- Bounds that are not constants: with `lo = 5` and `hi = 3` no value passes the pair, while nearly every one
  passes the single comparison.
- Constant bounds in the wrong order.
- Two different values, or a second test that only runs after the first (`p != null && p.n < 5`).
- An array element that may be out of range, or a call.
- A bound at an end of the type the value is compared in, where one comparison decides already.

## Switching it off

`--disable-opt O0633`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs in the pass pipeline of `translate` with the other rules, in the order of their numbers.
