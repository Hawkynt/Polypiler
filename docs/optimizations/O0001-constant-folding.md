# O0001 — Fold operations on constants and integer neutral/absorbing elements

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** `O0001ConstantFolding` runs among the passes over the legalized module ([#1353](https://github.com/Hawkynt/Polypiler/issues/1353)), over the library functions and every function a helper was inlined into. Folding everywhere, with floating-point results and the full table of identities, stays its target state. Switched off with `--disable-opt O0001`.

## What it does

An operation whose operands are all constants becomes its value - an integer or a truth value - as the
interpreter computes it; one that traps stays, so the trap happens where the program has it. A choice
on a constant becomes its branch, `true && c` becomes `c`, `false || c` becomes `c`. An operation with a
neutral operand becomes the other operand: `x + 0`, `x - 0`, `x | 0`, `x ^ 0`, shifts by 0, `x * 1` and
`x & ~0` in the width of the type; `x & 0` and `x * 0` become 0 where `x` may go unevaluated. A
conversion back to the type a value had before it was widened is the value; a mask that keeps every bit
a wrapping conversion keeps goes, and so does one that keeps every bit a widening from an unsigned type
can set. A wrap under a narrower wrap goes - `(int)(uint)x` of a `long x` is `(int)x` - and `x == x`
of an integer read twice, or of its double, is true: it is the NaN test of a value that cannot be NaN.
The Perl backend runs the pass once more after its legalization, where the float narrowing (O0030)
leaves such wraps and tests behind ([#3526](https://github.com/Hawkynt/Polypiler/issues/3526)).
`&`, `|` and `^` work bit by bit, so the wrap of their result to as many bits or fewer goes through to
operands that are wraps of values of the target type, or constants: `(uint)((int)a ^ (int)b)` of two
`uint` is `a ^ b`, which `(a ^ b) >>> 0` of two `Uint32Array` elements imports as
([#3648](https://github.com/Hawkynt/Polypiler/issues/3648)). An operand of another type, a shift,
arithmetic, an enum and a target the IR has no bitwise operator on (a byte, a short) stay.

## Example

`ushort.RotateLeft(x, 3)` for `net2.0` after inlining and propagation.

### Before

With `--disable-opt O0001`:

```csharp
uint mask = (1u << 16) - 1u;
uint value = (uint)x & mask;
int count = 3 & (16 - 1);
return (ushort)(((value << count) | (value >> (16 - count))) & mask);
```

### After

```csharp
uint value = (uint)x;
return (ushort)((value << 3) | (value >> 13));
```

### In C++

`CppClamps` leaves out the clamps of a slice that do nothing ([#4469](https://github.com/Hawkynt/Polypiler/issues/4469)):
`min(0, n)` is 0 and `max(n, 0)` is `n` where the form of `n` says that it is not negative, as a length, a clamped
position and what is left behind one.

```cpp
// a.slice(0, 4), before
ply_view_of<std::span<const std::uint8_t>>(a, std::min<std::int32_t>(0, static_cast<std::int32_t>(a.size())), std::max<std::int32_t>(…, 0))
// after
ply_view_of<std::span<const std::uint8_t>>(a, 0, std::min<std::int32_t>(4, static_cast<std::int32_t>(a.size())))
```

`a.slice(4, 2)` keeps its `max`: the end may stand in front of the start.

A choice between two texts compared with a text is its condition or the negation of it ([#4880](https://github.com/Hawkynt/Polypiler/issues/4880)),
which the `typeof` of a value that may be missing is made of. `CppDecidedConditions` does it, switched off with `--disable-opt O0005`.

```cpp
// typeof x !== 'string', before
!((!x.has_value() ? std::string("object") : std::string("string")) == "string")
// after
!x.has_value()
```

`(f() ? "a" : "b") == "c"` stays: `f()` still has to run.

## When it applies

- Every operand of a unary, binary, conversion or integer intrinsic node is a constant and the result is
  an integer or a truth value.
- The other forms above, matched node by node from the bottom up.

## When it must not fire

- `1 / 0`, `checked(int.MaxValue + 1)`: the operation traps; folding would remove the trap.
- `f() & 0`: the operand has an effect and must still run.
- A floating-point result: the prototype leaves rounding to the backend's own forms.
- `(int)(ushort)x`: the inner wrap is narrower and drops bits the outer one keeps; a saturating or
  trapping conversion in between is no wrap either.
- `d == d` of a `double d`, or of a `float` made from one: it is false for NaN.
- `checked((int)x) == checked((int)x)` of a `long x`: the conversion may trap.

## Switching it off

`--disable-opt O0001`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

After [O0003](O0003-sccp.md), which puts the constants in, before [O0005](O0005-dead-code-elimination.md),
which removes the branches a folded condition decides.

## How it is proven

`IrPassTests` folds constants, keeps a division by zero, checks every neutral and absorbing operand, the
choices on constants, the widening undone and the masks a conversion makes redundant;
`HelperEquivalenceTests` checks every helper after all passes against its intrinsic, trap kind included.
