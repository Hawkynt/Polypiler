# O0623 — Run a nest over consecutive elements as one loop

<!-- status: implemented -->
> **Status: implemented.** The pass `LoopNestFlattening` in `Polypiler.Core.Optimize` runs in the pass pipeline of `translate` for the targets C#, C++, Go, JavaScript, Python and Rust ([#4623](https://github.com/Hawkynt/Polypiler/issues/4623)). Switched off with `--disable-opt O0623`.

## What it does

`for y < h, for x < w: p[y * w + x]` visits the elements 0 to `h * w - 1` in order. One loop does the same
without the product and without starting the inner loop again for every row, which matters most where the rows
are short.

Setting the elements of such an array of bytes on an x86-64 desktop, in nanoseconds per element, the nest and
the one loop:

| Target | 480 × 640 | 1000 × 3 | 4 × 4 |
|---|---:|---:|---:|
| C# on .NET 10 | 0.59 / 0.71 | 0.65 / 0.36 | 1.17 / 0.66 |
| C++, g++ -O2 | 0.28 / 0.26 | 0.37 / 0.26 | 0.74 / 0.65 |
| C++, clang++ -O2 | 0.25 / 0.34 | 0.52 / 0.22 | 0.49 / 0.42 |
| Go | 0.49 / 0.31 | 0.40 / 0.31 | 1.12 / 0.73 |
| JavaScript in node 24.22.2 | 0.97 / 0.88 | 1.94 / 0.82 | 1.29 / 0.82 |
| Python | 49 / 42 | 75 / 26 | 42 / 24 |
| Rust, release | 0.06 / 0.02 | 1.03 / 0.02 | 0.87 / 0.36 |

The two higher numbers, of C# and clang++ with long rows, are about a tenth of a nanosecond. The other targets
were not measured and keep the nest.

## Example

`polypiler translate Snippet.cs --from csharp --to rust` on

```csharp
public static void Clear(byte[] p) {
  for (var y = 0; y < 480; y++)
    for (var x = 0; x < 640; x++)
      p[y * 640 + x] = 0;
}
```

### Before

With `--disable-opt O0623`, the two loops of the source.

### After

```rust
pub fn clear(p: &mut [u8]) {
    for index in 0i32..307200 {
        p[index as usize] = 0;
    }
}
```

Where the bounds are variables, the number of elements is computed once in front of the loop.

## When it applies

- Both loops count from 0 by 1 with counters of one type of 32 or 64 bits, and nothing stands between them.
- The bounds are constants or variables the nest does not write.
- The counters are named in `y * w + x` only, its operands in any order. The index may be computed in a type
  that is wider than the counters or in a `double`, as the numbers of JavaScript are.
- `h * w` fits the type of the counters: by the constants, or by the intervals the range analysis knows of the
  variables in front of the nest, which also have to show that neither is below zero.

## How it is proven

By the form and by those intervals. `LoopNestFlatteningTests` compares 5000 random nests (seed 623) with and
without the pass, for 32 inputs each: bounds at the edges of the type, and arrays that end inside the nest.

## When it must not fire

- Unknown bounds: for h = w = 65536 in 32 bits the product is 0, and the one loop would not run. The report
  says `h * w may overflow`.
- A body that uses `x` or `y` alone: getting it back costs a division.
- A triangular nest, `x < y`.
- A `break` of the inner loop, which goes on with the next row.
- A counter that is read behind the nest.

## Switching it off

`--disable-opt O0623`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs once, after the rules and before legalization, so unrolling (O0023) sees the one loop.
[O0326](O0326-parallel-loop-collapse.md) collapses a nest to share it among threads and is not implemented yet.
