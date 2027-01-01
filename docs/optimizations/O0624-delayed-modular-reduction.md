# O0624 — Reduce a sum modulo a constant once per block

<!-- status: implemented -->
> **Status: implemented.** The pass `DelayedModularReduction` in `Polypiler.Core.Optimize` runs in the pass pipeline of `translate` for the targets C#, Go, JavaScript and Rust ([#4624](https://github.com/Hawkynt/Polypiler/issues/4624)). Switched off with `--disable-opt O0624`.

## What it does

`s = (s + x) % 65521` divides in every pass, although the sum fits its word for thousands of them. The pass makes
the loop one over blocks of passes: in a block the variables are only summed, and behind it each is reduced
once. Fast implementations of Adler-32 are written that way by hand; no general compiler does it.

Adler-32 as `polypiler` writes it from C#, without and with the pass, in nanoseconds per byte on an x86-64
desktop:

| Target | 9 bytes | 1,000 bytes | 100,000 bytes |
|---|---:|---:|---:|
| C# on .NET 10 | 1.06 / 0.61 | 1.93 / 0.31 | 1.89 / 0.30 |
| Go | 1.04 / 0.54 | 1.89 / 0.40 | 1.91 / 0.39 |
| JavaScript in node 24.22.2 | 1.94 / 1.62 | 2.22 / 1.02 | 2.28 / 1.21 |
| Rust, release | 0.99 / 0.44 | 1.85 / 0.22 | 1.88 / 0.21 |

In Python the block was not faster than the `for i in range(...)` it replaces, so Python keeps that. The other
targets were not measured and keep the remainder in every pass.

## Example

`polypiler translate Snippet.cs --from csharp --to go` on

```csharp
public static uint Adler(byte[] data) {
  uint a = 1, b = 0;
  for (var i = 0; i < data.Length; i++) {
    a = (a + data[i]) % 65521;
    b = (b + a) % 65521;
  }
  return b << 16 | a;
}
```

### Before

With `--disable-opt O0624`, the two remainders stay in the loop.

### After

```go
for i < int32(len(data)) {
	var stop int32
	if 5552 < int32(len(data))-i {
		stop = i + 5552
	} else {
		stop = int32(len(data))
	}
	for ; i < stop; i++ {
		a += uint32(data[i])
		b += a
	}
	a %= 65521
	b %= 65521
}
```

Where the loop has a known number of passes that fit one block, it stays one loop with the remainders behind it.

## When it applies

- The loop counts up by 1 from a number not below zero to a constant, a variable or the length of an array that
  the loop does not write.
- Every update of the variables is a sum, or a product with a constant, of the variables and of values that are
  not below zero, followed by the same remainder. They are integers of 32 or 64 bits.
- Nothing else in the loop names the variables.
- No `break`, `continue`, `return` or `yield` is in the loop, and no `try` in the function, so nobody sees a sum
  that is not reduced yet.

The passes of a block are the greatest number for which every partial sum still fits the word, computed from the
intervals the range analysis knows of what is added and of the variables in front of the loop. Adler-32 gives
5552 in an unsigned word of 32 bits, the number of RFC 1950, and 3854 in a signed one. No block has more than
65,536 passes, and a loop whose sums fit for fewer than 8 stays.

## How it is proven

The remainder of a sum is the remainder of the sum of the remainders as long as no sum wraps around and none is
below zero, which is what the intervals show. `DelayedModularReductionTests` compares 5000 random sums (seed 624)
with and without the pass for 32 inputs each, with moduli up to the edge of the word, and Adler-32 with the
values of zlib for 5551, 5552, 5553 and 11104 bytes of 255.

## When it must not fire

- A loop that stores or compares the reduced value of a pass.
- A dividend that may be below zero, whose remainder has the sign the language gives it.
- `s = (s * 31 + x) % m`, where the sum grows so fast that only a few passes fit.
- Two sums that are reduced by different constants.
- Sums that are floating-point numbers, as those of untyped JavaScript: not implemented.

## Switching it off

`--disable-opt O0624`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs once, after the rules and before legalization, so the remainder by a constant that is left becomes the
multiplication of [O0009](O0009-strength-reduction.md) where a target asks for that.
