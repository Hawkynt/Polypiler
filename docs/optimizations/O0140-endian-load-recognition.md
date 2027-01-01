# O0140 — Recognize little- and big-endian loads from byte loads combined by shifts

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** The rule `O0140EndianLoad` in `Polypiler.Core.Recognize` runs in the pass pipeline of `translate` ([#1307](https://github.com/Hawkynt/Polypiler/issues/1307)); the full target state stays tracked in [#275](https://github.com/Hawkynt/Polypiler/issues/275). Switched off with `--disable-opt O0140`.

## What it does

Portable code reads a multi-byte integer one byte at a time and joins the bytes with shifts. The rule
replaces 2, 4 or 8 such loads by `LoadLittle` or `LoadBig` of the IR, which the C# backend writes as
`BinaryPrimitives.ReadUInt32LittleEndian` and its siblings from .NET Standard 2.1 on and as a helper
before, and the JavaScript backend as the `$load` helper.

## Example

`polypiler translate Snippet.cs --from csharp --to csharp --profile net10.0` on

```csharp
public static uint F(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
```

### Before

With `--opt none`:

```csharp
public static uint F(byte[] b, int i) => unchecked((uint)(((b[i] | (b[i + 1] << 8)) | (b[i + 2] << 16)) | (b[i + 3] << 24)));
```

### After

By default; `--explain-opt` prints `O0140 endian load from byte loads: 'F' statement 1`:

```csharp
public static uint F(byte[] b, int i) => unchecked(global::System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(new global::System.ReadOnlySpan<byte>(b, i, 4)));
```

## When it applies

The expression is evaluated as weighted bits (`WeightEvaluator`) whose atoms are the byte loads. Each
byte must land, all eight bits in order, on its own byte slot, and the slots must fill the whole width of
the expression - so a pair of bytes inside a 32-bit sum waits for the whole sum. The bytes come from one
`byte[]` variable at one base index plus consecutive constants (`i`, `i + 1`, …, constant indices from
0), joined by `|`, `+` or `^`; the slot of offset `k` is `k` for little-endian and `n - 1 - k` for
big-endian. The combined load traps, before reading anything, exactly when one of the byte loads would,
with the same kind of trap, and the byte loads have no effect that the earlier trap could skip. An index
computed in JavaScript's doubles traps with an overflow where it passes the largest `int32`; such indices
are accepted only when the load at the base itself is evaluated first and no offset is negative, so
that an index that large has already failed as out of range.

The Go backend also asks the rule about functions that pack the bytes they are given (`GoWordCalls`, #3360):
`pack32BE(b[i], b[i + 1], b[i + 2], b[i + 3])` is `binary.BigEndian.Uint32(b[i:])` where the rule finds one load
in the body with the loads in the place of the parameters. Bytes that fill only a part of the result are
asked about as the word they are, and the load is converted (#4179): `pack16LE(b[2], b[3])` of an `i32` is
`int32(binary.LittleEndian.Uint16(b[2:]))`. That holds only where the body is at most the largest such word,
as constants, bytes, `&`, `|`, `^`, `+` and shifts to the left by a constant show; a function that puts two
bytes 16 bits apart stays called. The bytes may be those of a list. An index may be
an `i64` cut to 32 bits, or one that has to fit them; the lowest byte is then loaded first, so that the
kind of trap stays. The backend does this after `--explain-opt` has reported and does not know the contract
of `--compat hardware` ([#3361](https://github.com/Hawkynt/Polypiler/issues/3361)): with it, `--disable-opt O0140` keeps the byte loads in Go.

The C++ backend does the same (`CppWordCalls`, [#4714](https://github.com/Hawkynt/Polypiler/issues/4714)), with the same limits and the same
switch, for the bytes of a view as well:

```cpp
// before
std::uint32_t w = pack32_le(static_cast<std::uint32_t>(ply_at(block, 0)), static_cast<std::uint32_t>(ply_at(block, 1)), static_cast<std::uint32_t>(ply_at(block, 2)), static_cast<std::uint32_t>(ply_at(block, 3)));
// after
std::uint32_t w = ply_load_endian<std::uint32_t, true>(block, 0);
```

The calls stay where the bytes are those of a constant table, of which the IR has no whole, and, for a list or a view, in a module that
names `IndexOutOfRangeException` or `ArgumentOutOfRangeException`: a byte outside throws the one, a word the other.

## How it is proven

The rule decides on the exact meaning of the IR, not on a likely one. Its fixtures `tests/fixtures/prototype/recognize/RecognizeEndianLoad.cs` and `endianload.js` hold every listed pattern and the near misses below, each function marked with the applications it expects; `RecognitionFixtureTests` checks that the rule fires exactly there, that switching it off with `--disable-opt` keeps it from firing while the other rules still do, and that the IR interpreter computes the same on the IR before and after - result, kind of trap and the arrays a trap leaves behind - for every value of every 8- and 16-bit parameter, and for every combination of the edges plus 10 000 random tuples (seed 2026) of the wider ones. The optimized C# fixture is also compared with the C# compiler's build of the original, and every optimized fixture is written by every profile of both backends. What the full target state adds - SSA graph matching, SMT bit-vector proof obligations, range and known-bits facts (issue [#276](https://github.com/Hawkynt/Polypiler/issues/276)) - is not part of the prototype.

## When it must not fire

- A gap (`i + 3` after `i + 1`), a byte out of order, or the same byte twice.
- Bytes of two arrays.
- Signed bytes (`sbyte[]`), which the idiom masks.
- Fewer bytes than the width of the expression: `b[i] | b[i + 1] << 8` as an `int`.
- In JavaScript, the highest byte loaded first (`b[i + 3] << 24 | … | b[i]`): its index could overflow
  before the base fails.
- Under a compatibility contract that keeps the width of every memory access, `--compat hardware`
  ([ADR 0014](../adr/0014-compatibility-contract.md)): the byte loads stay as written, and
  `--explain-opt` prints `O0140 not applied (contract): 'F' statement 1: the hardware compatibility
  contract keeps the width of every memory access`.

## Switching it off

`--disable-opt O0140`; on at `--opt default`, off at `--opt none`. `--compat hardware` keeps it from firing as well.

## Interactions with other passes

Runs in the pass pipeline of `translate` (`Polypiler.Core.Optimize`), between the frontend and the
backend, with the other rules in the order of their numbers, until a pass changes nothing or eight
passes have run.
