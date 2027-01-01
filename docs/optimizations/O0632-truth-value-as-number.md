# O0632 — Use a comparison as the number 0 or 1 instead of choosing between two constants

<!-- status: implemented -->
> **Status: implemented.** The rule `O0632TruthValueAsNumber` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` for the JavaScript and C++ targets ([#4631](https://github.com/Hawkynt/Polypiler/issues/4631)). Switched off with `--disable-opt O0632`.

## What it does

`if (x > 0) ++count;` and `count += x > 0 ? 1 : 0` add a truth value. Written as an addition there is no branch
left to mispredict.

It runs where the target says that is cheaper (`RuleTarget.TruthValues`), and only in a loop: a branch that runs
once costs nothing and is easier to read.

- **JavaScript** converts with `Number(c)`, for numbers of 32 bits. V8 keeps the branch of both other forms. In
  node 24.22.2 on an x86-64 desktop, counting the positive elements of 65,536 random numbers took 2.8 ns an element
  with `if`, 3.3 ns with `? 1 : 0` and 0.5 ns with the truth value. Where the branch is predictable, `if` took
  0.48 ns and the truth value 0.55 ns. A distance of a power of two is a shift, one below zero a subtraction or a
  negation.
- **C++** converts on its own, so `n += a[i] > 0` is the shorter form. GCC and Clang make the same code of both from
  `-O1` on; no gain in speed is claimed. Only a variable that keeps the sum is rewritten, by one at a time.

Every other target keeps the choice. In Python the sum is slower than the branch (29 ns against 20 ns an element in
the same loop). C#, Java, Kotlin and Go have no such conversion.

## Example

`polypiler translate Snippet.cs --from csharp` on

```csharp
public static uint Up(int[] a) { uint n = 0; for (var i = 0; i < a.Length; ++i) if (a[i] > 0) ++n; return n; }
```

### Before

With `--disable-opt O0632 --to cpp`:

```cpp
for (std::int32_t i = 0; i < static_cast<std::int32_t>(a.size()); ++i) {
  if (a[i] > 0) {
    ++n;
  }
}
```

### After

```cpp
for (std::int32_t i = 0; i < static_cast<std::int32_t>(a.size()); ++i) {
  n += a[i] > 0;
}
```

and in JavaScript

```js
n = (n + Number($get(a, i) > 0)) >>> 0;
```

A signed `n` in C++ is written `n += static_cast<std::uint32_t>(a[i] > 0)`, as the sum of two `int`s may overflow.

## When it applies

- `if (c) n = n + k;`, `c ? n + k : n`, `n + (c ? k : 0)` and each with the branches the other way round, in a loop.
- `k` is 1; for JavaScript also −1 and every power of two with either sign.
- `n` is a variable of the function, an integer of at least 32 bits.
- The condition is one comparison or a variable. It may trap: it runs once and before the sum, as it did.

## How it is proven

An SMT solver proves the choice and the sum equal for either truth value and every number (`smt-bitvector`); without
that proof the rule does not fire. `TruthValueAsNumberTests` also runs 5,000 random functions with and without it.

## When it must not fire

- `c ? n + 1 : f()`: the other branch is a call.
- `c ? a[i] + 1 : a[i]`: the number is no variable of the function, and reading it may fail.
- `c ? n + 3 : n`: a multiplication would be needed.
- A `long` in JavaScript: a `BigInt` takes no `Number`.
- A floating-point `n`: adding 0 to −0 gives 0.
- A condition with an effect, or one of several comparisons, which branches anyway.

## Switching it off

`--disable-opt O0632`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs in the pass pipeline of `translate` after the other rules, so that a minimum, a maximum or a sign is
recognized first.
