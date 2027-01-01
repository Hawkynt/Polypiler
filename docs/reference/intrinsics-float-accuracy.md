# Floating-point accuracy: reference vectors, the ULP harness and the `accuracy` contract

How the accuracy of a floating-point operation is stated and measured. The policy (which operations
are exact, the comparison distance, the profiles) is [ADR 0005](../adr/0005-floating-point-tolerance.md);
the operations and their contracts are listed in [Floating-point operations](floating-point-operations.md).
This page covers the instrument: the reference vectors, the oracle that checks them, the harness that
measures an implementation against them, and the `accuracy` attribute with its diagnostic `PLY0262`.

## Reference vectors

`tests/vectors/float/<function>.<f32|f64>.txt` holds the vectors of 30 functions in both formats. One
line per input:

```text
<class> <operand>... <result> exact
<class> <operand>... <result> nan
<class> <operand>... <result> inexact <lo> <frac>
```

Operands and results are the bits of the format in hexadecimal; the integer operand of `rootn` is
decimal. `<result>` is the correctly rounded value (ties to even). For an inexact result, `<lo>` is the
value next to the exact result on the side of zero, `hi` is its neighbour away from zero (`lo + 1` as
bits), and `<frac>` in (0, 1) is where the exact result lies between them, to 20 digits. Keeping the
position rather than only the rounded value is what makes errors below one ULP measurable.

| Class | Inputs |
| --- | --- |
| `special` | ±0, ±∞, NaN, the extreme subnormals and normals, 1 and its neighbours, ±2, ±½, ±3; every pair for two operands |
| `core` | 1000 values in the range the function is mostly used in |
| `domain` | 1000 values log-uniform over the whole domain, subnormals included |
| `edge` | the domain edges and the overflow and underflow thresholds with their neighbours |
| `reduction` | multiples of π/2 near 2^20, 2^52, 10^22 and the largest finite value (trigonometric functions) |
| `worst` | up to 400 hard-to-round cases from the CORE-MATH worst-case files |

The issue that introduced the harness names four classes; they map onto these: its `special` is
`special`, `grid` is `core` and `domain`, `edges` is `edge`, `hard` is `worst` and `reduction`.

### Generation

`tests/vectors/float/generate/regenerate.sh <core-math checkout> <work directory>` builds
`vectors.c` against GNU MPFR, writes every file and records their SHA-256 in
`generate/vectors.sha256`; `generate/versions.txt` records the MPFR, GMP and gcc versions and the
CORE-MATH commit. The exact value is computed with 400 bits (4400 for `fma`, `remainder` and `sqrt`)
and rounded to the format in integer arithmetic. The random inputs come from SplitMix64 with a fixed
seed, so a second run writes byte-identical files.

Where the 400 bits land exactly on a value of the format, MPFR's ternary value tells on which side the
exact result lies, and the record is written as inexact with `frac` 0.000…01 or 0.999…99. Below a
power of two the neighbour underneath lies in the lower binade, whose spacing is half as large.

### The independent oracle

`tests/vectors/float/generate/crosscheck.py` re-derives the vectors with mpmath (BSD-3-Clause,
toolchain key `mpmath`), which shares no code with MPFR. It evaluates every record of finite operands
twice, at 400 and at 800 bits, and rounds each value itself. The two runs must agree on the rounded
result and on the position of the exact value to 12 digits; otherwise it reports
`precision check failed for <function>(<input>)` and exits with 1. The agreed value must then
reproduce the committed record: the same result, and a position within 10^-12 of `frac`. Records with
an infinite or NaN operand are not re-derived; their results follow IEEE 754-2019 §9.2, which the
portable implementations' special-value tests check.

```sh
python3 tests/vectors/float/generate/crosscheck.py              # every file
python3 tests/vectors/float/generate/crosscheck.py --sample 300 # specials and edges, and ~300 more per file
python3 tests/vectors/float/generate/crosscheck.py --self-test  # 400 against 60 bits: must fail
```

`--self-test` replaces the 800-bit run with a 60-bit one on the hard cases of `exp.f64.txt`, so a
precision check that cannot fail is caught. CI runs the sample and the self-test in the job
`layer-pyperl` (`FloatReferenceOracleTests`).

## The ULP harness

`Polypiler.Tests/Intrinsics/Float/` holds the harness. The acceptance tests link it as well.

- `VectorFile.Load(path)` and `VectorFile.Of(function, format)` read a file after checking it against
  `generate/vectors.sha256`. A file edited by hand fails with `vectors.sha256 mismatch for <file>`, and
  a file without records fails with `no vectors in <file>`. A record is `Inexact`, or a special value
  compared by its bits: `Exact`, `NaN`, `SignedZero` or `Infinity`.
- `UlpHarness.Measure(function, format, implementation)` returns an `UlpReport` with `MaxErrorUlp`,
  `WorstInput`, `MisroundedCount`, `SpecialFailures` and the record count of each class. An overload
  takes one file per result for a function of several results, such as a sine–cosine pair.
- `UlpHarness.AssertWithin(report, boundUlp)` fails when a special value differs or the maximum error
  exceeds the bound. `UlpHarness.AssertBitIdentical(file, evaluator, helper)` fails when two
  implementations differ on any input, any NaN matching a NaN.

The error of a computed value `c` on an inexact record is the reference error of ADR 0005:

```text
|(c - lo) / (hi - lo) - frac|
```

It is measured in ULP of the exact result. `hi - lo` is the spacing at the exact result: the smallest
subnormal below the smallest normal, the spacing of the lower binade just below a power of two, and
the spacing of the top binade at the largest finite value. A NaN or an infinity where a finite value is
exact has an infinite error. A result other than the correctly rounded one counts as misrounded.

Every other record is compared by its bits and never under a tolerance: an exact finite value such as
`exp(0) = 1`, a zero of its sign (`sin(-0) = -0`), an infinity, and a NaN, where any NaN matches.

A correctly rounded implementation measures at most 0.5 ULP with no misrounded record. The runtime's
`Math.Sqrt` and `Math.FusedMultiplyAdd` are checked this way in both formats. The portable
implementations of `Polypiler.Core.IR/Float` are correctly rounded, except `LogBase`, which is within
2 ULP.

## The `accuracy` contract

An operation whose contract is a ULP bound may carry an `accuracy` attribute, spelt as
`spec/schemas/intrinsics.schema.json` and ADR 0005 spell it:

| Contract | Meaning |
| --- | --- |
| `ulp(n)` | the result is within `n` ULP of the exact value, `n` ≥ 1; the default, with `n` the operation's reference bound |
| `cr` | correctly rounded, ties to even |
| `library(<name>)` | identical to the named external library on the source platform |

`AccuracyContract.Check(op, format, contract, strict)` accepts a contract the registered
implementation keeps. In every other case it reports `PLY0262`,
`<op>.<format>: accuracy contract '<contract>' is not available (<reason>)`:

- the text is no contract (`exactish`, `ulp(0)`);
- the operation is not a floating-point operation, or has no form in the format;
- the operation is exact (`Sqrt`, `Fma`, the rounding family), so it takes no contract;
- `cr` where the portable implementation is not correctly rounded (`LogBase`);
- `ulp(n)` below the implementation's distance, or under the profile `strict`;
- `library(<name>)`: no library-identical implementation is registered yet.

Every transcendental implementation is correctly rounded (converted from CORE-MATH), so
`Sin.f64[accuracy=cr]` is accepted.

`pow(2, y)`, ECMA-262's `2 ** y` and `exp2(y)` therefore give the same bits for every `y`, the special
values included. Where a target lacks the power, the legalization writes a power of the constant 2 as
`Exp2`, natively where the target has it and as its portable implementation otherwise, which needs no
logarithm of the base (#3180). Where the exponent is an integer made a float that an int32 holds (i8, i16,
u8, u16 or i32), the power is `ScaleB(1, n)` instead, which is exact and needs no polynomial at all; a u32
or a 64-bit exponent stays `Exp2` (#3245). The JavaScript frontend gives a power of 2 such an exponent where the inference
proves it a whole double that is never NaN within the int32's range, `Math.pow(2, bitPos % 8)` of packing code: the remainder
is computed on the double as before, rounded past 2^53 as in JavaScript, and only its result is converted (#3401) It has to be built
of integers, finite constants and constants of the function so that no infinity can arise: the remainder of an infinity, and an
element read past the end of an array, are a NaN, and their power stays the double's.
