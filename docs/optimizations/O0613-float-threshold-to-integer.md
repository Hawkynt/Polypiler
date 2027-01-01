# O0613 — Compare an integer with an integer threshold instead of its float image with a float constant

<!-- status: implemented -->
> **Status: implemented.** The rule `O0613FloatThreshold` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript, C++ and Python targets ([#4613](https://github.com/Hawkynt/Polypiler/issues/4613)). Switched off with `--disable-opt O0613`.

## What it does

`i * 0.1 < 5` converts an integer, multiplies and compares in floating point, and yet its value changes at one integer
only. The rule looks that integer up and writes `i < 50`.

It never solves the comparison for `i`. It evaluates the source's own operations, in their own formats and roundings,
for about 64 integers of a binary search. `i * 0.1 > 0.3` is true for 3, as the product is 0.30000000000000004, and
becomes `i > 2`, where algebra would say `i > 3`.

It runs where the target says up to which width the integer comparison is cheaper (`RuleTarget.FloatThresholdBits`): 64
bits for C++ and Python, 32 for JavaScript. Time per element of a loop that counts `x * 0.1 < 5` over 65,536
integers, on an x86-64 desktop:

| | `x * 0.1 < 5` | `x < 50` |
| --- | --- | --- |
| node 24.22.2 | 2.7 ns | 2.0 ns |
| GCC `-O3` | 1.1 ns | 0.3 ns |
| Clang `-O2` | 0.9 ns | 0.2 ns |
| Python 3, the comparison alone | 147 ns | 48 ns |

## Example

`polypiler translate Level.cs --from csharp` on

```csharp
public static int Warm(int celsius) => celsius * 1.8 + 32 >= 77 ? 1 : 0;
public static bool Rounded(int i) => (float)i == 16777216f;
```

### Before

```cpp
return (((static_cast<double>(celsius) * 1.8) + 32.0) >= 77.0) ? 1 : 0;
return static_cast<float>(i) == 16777216.0f;
```

### After

```cpp
return (celsius >= 25) ? 1 : 0;
return (i >= 16777216) && (i <= 16777217);
```

An equality is an interval, as several integers may round to one number. Python loses the helper that rounds to single
precision with it.

## When it applies

- One side of `<`, `<=`, `>`, `>=`, `==` or `!=` is a constant, and the other a chain of operations on one integer of 32
  or 64 bits.
- Each operation is monotone: a conversion between `float` and `double`, a negation, a sum or a difference with a finite
  constant, a product with or a quotient by a finite constant other than 0.
- The range analysis bounds the search. A threshold beyond the bounds makes the comparison a constant.

## How it is proven

A chain of monotone operations is monotone, each rounding included, and none of them makes a NaN. A monotone comparison
changes its value once at most, and the binary search finds where with the operations themselves. `FloatThresholdTests`
also runs 5,000 random chains with and without it, around their thresholds and at the ends of the type.

## When it must not fire

- `i * i < 10.0` and `5.0 / i < 10`: not monotone.
- `i * x < 5.0` with a variable `x`: its sign is not known.
- `i * 0.0`, and an infinite or a NaN constant.
- `i < 5.5`: an exact conversion alone costs nothing.
- An integer that may fail or has an effect, where the comparison would be a constant.
- An interval of anything but a variable, which would be computed twice.

## Switching it off

`--disable-opt O0613`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

In JavaScript the interval becomes one comparison, `((i - 16777216) >>> 0) <= 1` (O0633).
