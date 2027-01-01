# O0615 — Call the single-precision math function when only a single-precision result is kept

<!-- status: implemented -->
> **Status: implemented.** The rule `O0615MathCallNarrowing` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the C#, MSIL, C++ and Rust targets ([#4615](https://github.com/Hawkynt/Polypiler/issues/4615)). Switched off with `--disable-opt O0615`.

## What it does

`(float)Math.Sqrt(x)` of a `float` widens `x`, takes the root in double precision and rounds it. `MathF.Sqrt(x)` gives
the same bits without the two conversions.

It runs for the targets that say they have these functions in single precision (`RuleTarget.NarrowMathCalls`). Time
per element of a loop over 16,384 numbers, on an x86-64 desktop:

| .NET 10 | wide | narrow |
| --- | --- | --- |
| square root | 23.2 ns | 11.1 ns |
| floor | 9.1 ns | 3.0 ns |

GCC, Clang and rustc narrow these calls themselves, so C++ and Rust gain the shorter text and no speed. JavaScript has
no single-precision functions, and removing the one `Math.fround` around a floor gained nothing in node.

## Example

`polypiler translate Root.cs --from csharp` on

```csharp
public static float Length(float x, float y) => (float)Math.Sqrt(x * x + y * y);
```

### Before

```cpp
return static_cast<float>(std::sqrt(static_cast<double>((x * x) + (y * y))));
```

```rust
f64::from(x * x + y * y).sqrt() as f32
```

### After

```cpp
return std::sqrt((x * x) + (y * y));
```

```rust
(x * x + y * y).sqrt()
```

A C# profile without `MathF` writes `(float)Math.Sqrt(x)`, which leaves the widening to the compiler.

## When it applies

- The argument is a widened `float` and the result is rounded to `float` at once.
- The function is the square root, the floor, the ceiling, the truncation or the rounding to even.
- The absolute value, of a sum, a difference, a product, a quotient or a converted integer.

## How it is proven

The double result has 53 significant bits, at least 2 · 24 + 2, so that a square root rounded twice is the root rounded
once (Figueroa 1995). The integers next to a `float` are `float`s. A C++ program compared both forms for all
2³² arguments: the root and the four roundings differ for none.

The absolute value differs for the 8,388,606 signalling NaNs: the conversions make them quiet, and the sign alone goes
without. A computed number is never one. `MathCallNarrowingTests` also runs 5,000 random functions with and without the rule.

## When it must not fire

- `(float)Math.Sin(x)`: `MathF.Sin(x)` may differ in the last bit. [ADR 0005](../adr/0005-floating-point-tolerance.md)
  has no measured bound for the `f32` functions yet, so no function that is not exact is narrowed, at any `--float`.
- `(float)(Math.Sqrt(x) * 2.0)`: the double root is used before it is rounded.
- `(float)Math.Abs((double)x)` of a parameter: it may hold a signalling NaN.

## Switching it off

`--disable-opt O0615`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

O0375, which narrows the arithmetic between a widening and a rounding, is not implemented yet.
