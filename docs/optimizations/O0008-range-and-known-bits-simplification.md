# O0008 — Simplify operations decided by range and known-bit facts

<!-- status: planned -->
> **Status: planned.** Not implemented yet — tracked in [#163](https://github.com/Hawkynt/Polypiler/issues/163). Once implemented it is switched off with `--disable-opt O0008`.
>
> Five parts run in the Go backend. The first ([#3334](https://github.com/Hawkynt/Polypiler/issues/3334)): `min` and `max` of integers whose answer the intervals of the operands or a test in front of the statement give are written as the operand, `int32(i)` for `min(int32(i), length)` in a loop up to `length`. An operand that calls or may trap is never left out. The second ([#3670](https://github.com/Hawkynt/Polypiler/issues/3670)): clamps around the conversion of a floating-point number whose bounds come to the limits of an integer type are left out, since the conversion to that type saturates: `plyFloatToUint8Sat(x)` for `(byte)Math.Clamp(x, 0, 255)`; with the upper bound 254 or 256, or in a `checked` conversion, they stay. The third ([#3856](https://github.com/Hawkynt/Polypiler/issues/3856)): a signed division whose dividend is never the smallest value of its type, or whose divisor is never -1, is Go's own operator, `8 / bits`, without the helper that traps where Go wraps. The fourth ([#3920](https://github.com/Hawkynt/Polypiler/issues/3920)): a checked conversion, sum, difference, product or negation of integers of at most 64 bits whose number always fits is Go's own, `x + 12` behind a test of `x`, `a[i+12]` in a loop; one that stands in several places only where it fits in all of them. The fifth ([#4066](https://github.com/Hawkynt/Polypiler/issues/4066)): a part of an array whose clamps show that it lies in the array is Go's slice expression, `data[:min(6, len(data))]` for `data.slice(0, 6)`, without the helper that checks the range; a part whose start may be negative, or whose end is clamped to another array, keeps it. `--opt none` switches all five off; `--disable-opt` does not know the number yet ([#3348](https://github.com/Hawkynt/Polypiler/issues/3348)).
>
> Another part runs in the JVM backend ([#3666](https://github.com/Hawkynt/Polypiler/issues/3666)): a comparison with the [length of a local array or list](#known-lengths-on-the-jvm) that is always the same. `--opt none` switches it off too.
>
> The Go backend asks the same of arrays ([#3923](https://github.com/Hawkynt/Polypiler/issues/3923)): `state[i] = t` for `if uint32(len(state)) > uint32(i) { state[i] = t }` of an array made with 16 elements in a loop up to 16. The length of a parameter follows from the calls where nothing else reaches the function. Lists, and arrays and lists in fields, count as well ([#3927](https://github.com/Hawkynt/Polypiler/issues/3927)), up to the next statement that may replace or resize them, itself or in a function it calls. The comparison stays where the array or the list may be `null`. `--opt none` switches it off as well. A store into a list, which appends at its length, loses its test where the list never grows, `w[i] = t`, or is filled from its start, `w = append(w, t)` ([#4154](https://github.com/Hawkynt/Polypiler/issues/4154)), also where the length is a variable, where the list only gets longer, and where a function makes it as long as it is told ([#4432](https://github.com/Hawkynt/Polypiler/issues/4432)).
>
> It leaves out tests of an index the loop has answered as well ([#4246](https://github.com/Hawkynt/Polypiler/issues/4246)): `i >= 0 && i < length`, which `s.charCodeAt(i)` asks for its `NaN`, and `i < length` for a held length. Each side is asked alone, so `s.charCodeAt(i + 1)` keeps the end. The condition of a loop, and a test whose operands call or may trap, stay.

## What it does

Dynamic and legacy sources guard everything: `& 0xFF` after a value that is already a byte, `if (i < n)`
inside a loop that already runs to `n`, checked additions that cannot overflow. The analyses know these
facts; this pass is what turns a fact into less code. It is also what makes overflow checks disappear from
C# `checked` code and PowerBASIC range checks from generated output. PRD §4.4, §4.8 ("range/known-bit
propagation"), §8 P1.

## Example

### Before

```
// facts: %x in [0, 15]; %a, %b in [0, 1000]
%m = And.u32 %x, 255
%c = ICmp.ult.u32 %m, 16
%s = Add.i32[checked] %a, %b
```

### After

```
%c = true                       // %m replaced by %x, comparison decided
%s = Add.i32[wrap] %a, %b
```

## When it applies

Every rewrite quotes the fact it uses, and the fact must hold **at the instruction**: [#88](https://github.com/Hawkynt/Polypiler/issues/88) is
queried for the value at that program point, so a fact established by a dominating branch is usable only in
the region that branch dominates. A query answering `Unknown` blocks the rewrite. Per rule:
comparisons — the two ranges are disjoint in the direction decided, or equal singletons; `And` — `known-zero(x)
⊇ ~m`; `Or` — `known-one(x) ⊇ m`; `URem` — `max(x) < c`; extension round trip — `range(x)` fits the narrow
type under the extension's signedness; `[checked]` → `[wrap]` — the mathematically exact result range of the
operation over the operand ranges lies inside the result type; `[mask]` → `[strict]` — `0 ≤ min(n)` and
`max(n) ≤ width − 1`; `[sat]` → `[wrap]` as for `[checked]`.

## How it is proven

`range-facts+smt-bitvector`: each rule is proven once per width class (8, 16, 32, 64) as a parametric obligation by [#71](https://github.com/Hawkynt/Polypiler/issues/71) with a work budget; running out of work disables the rule at that width (a `not applied (proof)` remark with the detail `proof work limit`).

## When it must not fire

- `ICmp.ult.u32 %x, 16` with `x` in `[0, 16]`: 16 is not below 16 — the boundary value decides.
- `Add.i32[checked] %a, %b` with `a` in `[0, 2147483647]`, `b` in `[0, 1]`: the sum reaches 2147483648 and the trap is real.
- A fact `x < 16` from `if (x < 16) { … }` used after the join of both arms: outside the guarded region `x` may be 4000000000.
- `And.u32 %x, 0xFF` with `x` in `[0, 256]`: `256 & 0xFF = 0`, not 256.
- Signedness: `x` in `[−1, 1]` as `i8` zero-extended is 255 for −1; `ZExt(Trunc)` round trip is not the identity, `SExt` is.
- `Shl.u32[mask] %x, %n` with `n` in `[0, 32]`: at 32 the masked shift yields `x`, the strict shift is a verifier error.

### Known lengths on the JVM

A store into a JavaScript array appends where the index is the length, and a typed array ignores a store
outside, so the translation asks for the length at every store. `JvmKnownLengths` decides these
comparisons for arrays and lists a method makes itself. The end of `_encryptBlock` of
`block/rijndael.js`, decompiled, before and after:

```java
for (int i = 0; i < 16; ++i) { if (i == result.size()) result.add(b); else result.set(i, b); }
for (int i = 0; i < 16; ++i) result.set(i, b);
```

The range and relational analyses know variables, no lengths. They look at a copy of the function in
which each length is a variable: `new Array(n)` writes `n` to it, an append adds one. An append behind
`index == length` is first assumed never to run; the assumption stays only where each such test is then
decided, as the first append that ran would need a test that is true before any has run.

It does not fire

- for a list that is a parameter, a field or a global: other code knows it by another name.
- behind the first use that lets other code change the list - it is stored, captured, passed to a
  function that does more than read it and write its elements, or removed from - and in a loop around it.
- for the condition of a loop, and in a statement that writes a variable inside an expression.
- for an array that may be `null`: the comparison has to trap.
- in a function the analyses give up on: over 20,000 statements visited, or a block value inside.

## Switching it off

`--disable-opt O0008`; active at `--opt balanced`, `speed`, `size` and `memory`, off at `--opt none`.

## Interactions with other passes

runs in phase `optimize` after [#164](https://github.com/Hawkynt/Polypiler/issues/164) and [#158](https://github.com/Hawkynt/Polypiler/issues/158); its contract relaxations enable [#156](https://github.com/Hawkynt/Polypiler/issues/156) of formerly trapping instructions, [#165](https://github.com/Hawkynt/Polypiler/issues/165), [#161](https://github.com/Hawkynt/Polypiler/issues/161) and the recognition rules that require `[strict]` shifts. It invalidates facts only for the values it replaces.
