# O0065 — Specialize Perl scalars: undef, numeric/string duality, references and tied variables

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** The Perl frontend imports a scalar whose kind the source does not fix
> as the IR's `variant` and every operator on one as a call of a helper of Perl's semantics table
> (`PerlHelpers`, `PerlSemantics` in `Polypiler.Core.Frontends.Perl/Semantics`, [#1595](https://github.com/Hawkynt/Polypiler/issues/1595)).
> The shared de-dynamicization ([ADR 0300](../adr/0300-static-types-first.md), `DeDynamicize` in
> `Polypiler.Core.Optimize/Specialize`) then types every place it can prove and leaves the rest dynamic with
> perl's meaning. `translate` runs it at every level, `--opt none` included, for every module whose
> `DynamicSemantics` is `perl`; it has no `--disable-opt` switch of its own yet. An integer `+ - *` is
> typed where ranges prove it stays in the IVs: those of constants, of typed operands and of counted loops.
> The general range facts of [#253](https://github.com/Hawkynt/Polypiler/issues/253) and
> [#94](https://github.com/Hawkynt/Polypiler/issues/94) are still open, so any other integer `+ - *` stays
> dynamic outside `use integer`.

## What it does

A Perl scalar is a number and a string at once, may be `undef`, may be a reference, and may be *tied* so
that every read and write runs user code. Numeric code in Perl leans on all of it: `"10" + 1`, integers
that silently become floats on overflow, `undef` counting as 0. A typed target needs to know which scalars
are plain integers, which are floats, which are text — and must be told when the answer is "it depends".

- **Import.** A parameter or a result without a contract, `arg{i}` of `$_[i]`, a signature's scalar and a
  lexical scalar (`my $x = …`, `my $x;`) are variants; arrays, hashes and objects stay typed. A value enters
  a variant as perl holds it: an IV (`I64`), a UV above the IVs (`U64`), an NV (`F64`), a string, a
  comparison's result, `undef`. Where the source fixes a kind — an index, a count, a typed parameter, a
  `--perl-contract` — the variant leaves through `SvIV` (`PlyPlIv`: an NV truncated, one above the IVs the
  bits of its UV, `1e30` is -1), `SvNV`, its text or its truth.
- **Operators.** `+ - * / % **`, the numeric and string comparisons, `<=>`, `cmp`, `.`, unary `-`, `++`
  (the magic string increment `"az"` → `"ba"`, `"Zz"` → `"AAa"`), `--`, `defined`, `//` and truth are
  helper calls; `List::Util`'s `min` and `max` keep the value itself, compared numerically.
- **Typing.** The semantics table gives each operation's result and trap for the kinds of its operands
  and expands it where they are exact: an IV comparison is an `i64` comparison, the truth of an IV is
  `!= 0`, the text of an IV its decimal digits, `SvIV` of an IV the value. Calls clone a function for the
  exact arguments of a call site; a public function keeps its dynamic signature for its callers outside.
- **Ranges.** An IV `+`, `-` or `*` whose operands' ranges keep the exact result in the IVs is an `i64`
  operation. Ranges come from constants, from a typed integer and its typed arithmetic, and from counted
  loops. A counted loop's test bounds a counter (`$i <= $n`, `$i < $n`, `$n >= $i`), and one unconditional
  statement of each pass steps it up by a constant; the body never uses `next`. That bounds how many passes
  the loop can make. A sum that every assignment in the loop adds a term to, in no nested loop, then lies
  within its start plus that many terms. The shared de-dynamicization counts the passes; it does not widen.
- **Typed code that cannot be proven exact.** An `i64` sum, difference or product whose bounds the
  frontend cannot prove, and a comparison of two kinds without a common type, take the helpers instead of
  being refused.

## Example

### Before

```perl
sub main { my $acc = 0; my $i = 1; while ($i <= 6) { $acc = $acc + $i; $i = $i + 1; } return $acc; }
```

```
acc = variant.I64 0;  i = variant.I64 1
while PlyPlNumCmp(<=, i, variant.I64 6):  acc = PlyPlArith(+, acc, i);  i = PlyPlArith(+, i, variant.I64 1)
```

### After

`$i <= 6` of an exact IV is `i64 <=`. The loop is counted: `$i` starts at 1 and is stepped by 1 while it
is at most 6, so it makes at most 6 passes, `$i` stays within 1..7 and `$acc` within 0..36. Both sums stay
in the IVs, and the function is fully typed:

```
acc: i64 = 0;  i: i64 = 1
while i <= 6:  acc = acc + i;  i = i + 1
```

It must not fire where the passes cannot be counted, and there the sums stay the helpers':
- a limit of the whole IVs (`n: i64`), or one whose terms can sum past them (`n: u32`);
- a `next` that skips the step;
- a counter stepped twice, conditionally or downwards;
- a sum in a nested loop, a sum that adds itself (`$acc + $acc`), or a sum of terms of two kinds.

## When it applies

Every module the Perl frontend imports that holds a variant. A place is typed only where every value that
reaches it is proven; nothing is speculated (guarded specialization is [#778](https://github.com/Hawkynt/Polypiler/issues/778)).

## How it is proven

`semantics-table`: every helper's result, for every kind of its operands, is held to perl 5.42 by
`PerlSemanticsTests` - 86,409 cases of the operators over a sample of every kind, zero disagreements, the
recording in `tests/fixtures/perl/semantics/golden/operators.golden` - and the expansions are checked
against the helpers in the interpreter. The translations of every fixture of `tests/fixtures/perl/frontend`
to C#, JavaScript, Python and Perl, with their type reports, are held byte for byte by
`PerlTypingGoldenTests`.

## When it must not fire

- `9223372036854775807 + 1` is 9223372036854775808 (held as an unsigned integer) and `18446744073709551615 + 1` is 1.84467440737096e+19 (a float); under `use integer` the first is −9223372036854775808.
- `7 / 2` is 3.5; `-7 / 2` under `use integer` is −3.
- `-7 % 3` is 2 and `7 % -3` is −2; under `use integer` `-7 % 3` is −1.
- `"10abc" + 1` is 11, `"3 apples" * 2` is 6, `"abc" == 0` is true; `"1.0" == "1"` is true but `"1.0" eq "1"` is false.
- `my $u; $u + 1` is 1.
- `my $s = "Az"; $s++` gives `"Ba"`; `"zz"` → `"aaa"`; `"a9"` → `"b0"` — not a numeric increment.
- `3 ** 2**63` is the IV 1: perl's integer power wraps its bit count.
- A reference converted to a number or a string is refused (`PlyPl…` raises the table's refusal); a
  tied scalar and a reference held in a scalar are refused by the frontend. A field of a constant-key
  record hash may hold a scalar of any kind; the field is then a variant (#1789).

## Switching it off

Not yet: the de-dynamicization has no switch. Without it the variants stay correct on every backend that
writes them (C#, JavaScript with `BigInt`, Python, Perl); MSIL and the other typed-only targets need it.

## Interactions with other passes

Runs before the optimizer; the helpers that no call reaches any more are removed by dead function
elimination (O0381). [O0064](O0064-perl-context-resolution.md) (context) is resolved by the frontend.
