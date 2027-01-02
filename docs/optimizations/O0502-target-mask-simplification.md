# O0502 — Drop the conversions and masks a wider mask makes redundant in Python

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** The target pass `PythonMaskSimplification` runs between the
> Python backend's syntax tree and its printer, before [O0501](O0501-target-unused-declaration-removal.md)
> ([#2558](https://github.com/Hawkynt/Polypiler/issues/2558)). Switched off with `--disable-opt O0502`.

## What it does

Python's integers have no width, so the backend writes every wrapping operation of the IR as the
exact result followed by a mask: an unsigned result of 32 bits is `x & 0xFFFFFFFF`, a signed one
`((x & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000`. Code that wraps at every step - a cipher's
`(a + b) | 0` before an `^` and a final `>>> 0` - pays for a conversion per operator, although only
the last mask decides the result.

The low `n` bits of `+`, `-`, `*`, `&`, `|`, `^`, `~`, unary `-` and of the left operand of `<<`
depend only on the low `n` bits of their operands. So under a mask `e & m` whose value is `2^n - 1`
(or any non-negative mask, which demands its bit length), the pass walks the operands of those
operators and removes

- a signed conversion of width `w >= n`: its low `w` bits are the operand's own;
- a mask `e & c` whose low `n` bits are all ones: it clears none of the demanded bits.

Nested constant masks `(x & c1) & c2` fold to `x & (c1 & c2)` first.

A signed conversion `(v ^ 2^(w-1)) - 2^(w-1)` of a value `v` that a chain of constant masks keeps below
`2^(w-1)` is `v` itself: it has no sign bit to read. The bit lzma's decoder takes as `(d >>> s) & 1`
stays `(d >> s) & 1` ([#3648](https://github.com/Hawkynt/Polypiler/issues/3648)); a mask that reaches
the sign bit, a value that is no mask and a sign that is no power of two stay.

## Example

```javascript
function mix(a, b) {
  a = a | 0;
  b = b | 0;
  return ((a + b | 0) ^ (a << 3)) >>> 0;
}
```

### Before

With `--disable-opt O0502`:

```python
def mix(a: int, b: int) -> int:
    return (((((a + b) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000) ^ ((((a << 3) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000)) & 0xFFFFFFFF
```

### After

By default; `--explain-opt` prints `O0502 mask simplification: 1 masked expressions`:

```python
def mix(a: int, b: int) -> int:
    return ((a + b) ^ (a << 3)) & 0xFFFFFFFF
```

## When it applies

Under a mask by a non-negative integer constant, through any depth of the operators above. With the
operator wrappers the IR inlines at their calls (`IrWrappers`, shared with the Perl backend), the
Cipher corpus's `OpCodes.Add32(a, b)` and friends reach the pass as plain operators, `OpCodes.Not32(a)`
(a complement, #3355) among them. The complement of a constant, `OpCodes.Not32(7)`, stays a call
until [O0002](O0002-partial-evaluation.md) puts its value there.

## When it must not fire

- A conversion narrower than the mask (`((x & 0xFF) ^ 0x80) - 0x80` under `0xFFFF`): its sign bits
  are demanded.
- Through `>>`, `//`, `%`, a comparison or a call: higher bits of the operand reach the low bits of
  the result. The right operand of `<<` is a count, not bits of the result.
- A mask that clears a demanded bit (`x & 0xFE` under `0xFF`), and a negative mask or a mask that is
  no constant.
- A near miss of the conversion: another flip or sign constant, or a mask that is no `2^w - 1`.

## Switching it off

`--disable-opt O0502`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

Runs first of the Python target passes, so that [O0501](O0501-target-unused-declaration-removal.md)
sees the module after it.

## How it is proven

`PythonMaskSimplificationTests` checks every operator, every case where it must not fire, and with
an evaluator of the syntax tree that the value before and after agrees on operands around the
boundaries of 32 bits, negative ones and wider ones. The Cipher corpus (`docs/corpus/cipher.md`) runs its known
answers through the Python translations with the pass on.
