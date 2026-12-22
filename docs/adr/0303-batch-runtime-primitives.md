# ADR 0303 — The DOS Batch runtime: nibble table lookups are its primitives, its integer arithmetic comes from a limb library generic in the limb width

Area: legalization

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2232](https://github.com/Hawkynt/Polypiler/issues/2232), part of [#2230](https://github.com/Hawkynt/Polypiler/issues/2230) |
| Builds on | [ADR 0301](0301-runtime-synthesis.md) (runtime synthesis in the middle end; the backend declares primitives, representations, costs and conventions) |
| Decides | the primitive set of the `dos622` profile for [#2234](https://github.com/Hawkynt/Polypiler/issues/2234), and the limb width of the library of [#2233](https://github.com/Hawkynt/Polypiler/issues/2233) |
| Evidence | [docs/adr/evidence/0303](evidence/0303/), prototypes on the branch `2232-batch-prototypes` (not merged) |

## Question

The DOS Batch backend writes its whole runtime as Batch text of its own (`DosBatchEmitter.Tables.cs`,
2 410 lines). A value of up to 32 bits is eight environment variables, one hexadecimal digit each, and
every operation on digits is a computed `GOTO` into a table — MS-DOS 6.22 has no arithmetic, no
substring and no `SETLOCAL`. Which runtime families can be written once as IR-library helpers over a
small set of Batch primitives, and which must stay Batch representation code? And at which width does
the library meet the primitives:

1. a **nibble** (one digit; the primitive is one table lookup, as `EmitAdderTable` and
   `EmitBinaryCrumbTable` are today),
2. a **byte** (two digits; the primitive is a byte operation built from two lookups, so that the
   library is the one of the 6502 and the Z80), or
3. **neither**: keep the Batch runtime and share only the algorithms as documentation?

## What was measured

The prototype (`prototypes/batch` on `2232-batch-prototypes`) writes `EmitAddSub32Helper` and
`EmitUDiv32` — add, subtract and the restoring division — once, as the limb algorithm of
[`Limbs.cs`](../../Polypiler.Core.IR/Helpers/Operations/Limbs.cs) with the limb width as a parameter,
and instantiates it over the primitives of each option: the carry chain over the limbs from the least
significant, subtraction as addition of the complement with the carry set, division by 32 steps of
shift, compare and subtract with a counter of the library's own. Option 1 calls the nibble tables
directly; option 2 calls byte subroutines (`BADD`, `BNOT`, `BSHL`, `BCMP`) of two lookups each. The
tables are those of the backend, unchanged. The output is the text legalization and the module passes
would give after inlining the library helpers into the backend's primitives; it measures the cost of
the representation, not yet the compiler that will produce it (#2234).

Two sets of measurements:

- **Helpers alone** ([measurements](evidence/0303/measurements.md)): the baseline helpers cut from a
  real `dos622` translation, and each option's, driven by the same 132 vectors (edge values and seeded
  random pairs) through each helper.
- **Every dos622 backend fixture** ([fixtures](evidence/0303/fixtures.md)): the kernels of
  [be-batch-dos622.feature](../../tests/features/lang/batch/be-batch-dos622.feature), the addition of
  its first scenario, and a checked addition that does not overflow, each translated with
  `--profile dos622 --opt none` and given the option's helpers in place of the backend's.

Every script was run by a simulator of the COMMAND.COM subset the backend writes, which counts the
commands executed (deterministic, machine-independent), and three times under `cmd` (Windows) and
`dosbox-x` (Linux) on GitHub runners, against the expected output; the real MS-DOS 6.22 oracle needs a
licensed boot image the runners do not have. Script size, longest line and the bytes of environment
the script sets were counted from the text.

## Results

1. **Option 1 costs what the hand-written runtime costs.** Per operation, in commands executed: add
   269 / 269 / 305 (baseline / option 1 / option 2), subtract 301 / 309 / 365, divide 7 089 / 7 156 /
   10 740. Over all 132 vectors 379 236 / 383 764 / 556 160: option 1 is 1.2 % slower than the
   baseline, option 2 47 % slower. Wrong results: none in any option.
2. **Option 1 is as large as the hand-written runtime; option 2 is larger where it is used.** Helpers
   alone: 12 129 / 11 954 / 11 417 bytes (option 2 needs fewer helper lines but its byte subroutines
   and tables only pay off in a script that uses many operations). On the fixtures, where only the
   helpers a script needs are written: `array and compare` 26 468 / 26 465 / 28 870 bytes and 6 061 /
   6 062 / 6 602 commands; the checked addition 4 697 / 4 694 / 7 641 bytes and 338 / 339 / 375
   commands. The seven other fixtures use no helper and are identical in all three.
3. **Both stay within the limits of DOS.** The longest helper line is 68 characters in both options
   (69 in the baseline), the longest fixture line 87 in all three; the environment a fixture sets grows
   by 0 bytes in option 1 and by up to 96 bytes in option 2 (the byte operands `YA`, `YB`, `YR`).
4. **Wall-clock times agree with the counts.** All 132 vectors through the helpers: under `cmd`
   364 / 355 / 489 s (baseline / option 1 / option 2), under `dosbox-x` 170 / 173 / 236 s — option 1
   within 3 % of the baseline either way, option 2 34–39 % slower. On `array and compare`, the one
   fixture of measurable length, `cmd` takes 2.92 / 2.90 / 3.44 s. Every output under `cmd` equals the
   expected one. Under `dosbox-x` every output does too except `array and compare`, which prints
   nothing in all three variants alike: its memory reads write a batch file and `CALL` it, which the
   DOSBox-X shell does not run as COMMAND.COM 6.22 does; the defect is the emulator's shell, not an
   option's, and the pinned COMMAND.COM of `be-batch-dos622.feature` is the oracle that decides it.
5. **What moves.** Of `DosBatchEmitter.Tables.cs`, the 32-bit arithmetic family (`EmitAddSub32Helper`,
   `EmitUDiv32`, `EmitSDiv32`, `EmitMul32`, `EmitMulWide32`, the shifts, comparisons, negation,
   complement, bitwise, PEXT/PDEP, population count, leading and trailing zeros and `EmitPdec`) is 633
   lines, the 64-bit family (`EmitAddSub64` … `EmitSDiv64`, `EmitPdec64`) 562: 1 195 lines leave the
   backend under option 1 or 2, none under option 3. The tables are 132 lines and stay. Allocator,
   string pool, lists and maps are 539 lines, dispatch, struct and record equality, enum helpers and
   trap state 385.

## Decision

**Option 1, with the library written once and generic in the limb width.**

1. **Primitives of `dos622`** (declared per ADR 0301 §2): the nibble tables — adder with carry (`A`
   over the crumb codec `UH`/`PK`/`CA`), complement (`N`), compare (`DC`), shift by one with carry
   (`KL`, `KR`), increment and decrement with carry (`IN`, `DN`) and the bitwise crumb tables (`PBIT`).
   They are representation code and stay in the backend; each costs one lookup and has the cost the
   profile states.
2. **The integer arithmetic of 8 to 64 bits is synthesized** from one limb library in
   `Polypiler.Core.IR/Helpers/Runtime`, written once with the limb width as a parameter: 32 bits for
   O0075's two-limb 64-bit integers as today, 8 bits for the 6502 and the Z80 (#2233), 4 bits for
   Batch. A 4-bit limb is held in the IR's narrowest integer (`u8`) with the range fact `[0, 15]`; the
   Batch representation maps such a value to one digit variable. One algorithm, so a fix reaches every
   target; the width that matches the target's primitive, so no target pays for another's (result 1:
   option 2's byte layer costs 47 % on Batch).
3. **The arithmetic families move first** (#2234): the 1 195 lines of result 5, with the line limit,
   the environment space and the traps of today kept, and the outputs of every Batch fixture equal to
   the old backend's.
4. **The rest stays Batch representation code for now, each family a follow-up of its own.** The
   allocator, string pool, lists and maps name environment variables after addresses and keys
   (`M%ZA%%ZB%0`), which is the representation; dispatch, struct and record helpers, enum helpers and
   trap state follow the outcomes of ADR 0301's worked example. Each is migrated, or kept with its
   reason, by its own issue after #2234.
5. **`dos622` joins legalization.** `TranslateCommand` stops skipping `BatchEmitter.Legalize` for the
   profile; with #2234 the profile's missing operations are legalized like every other profile's.

## Consequences

- #2233 writes the limb library generic in the limb width, instantiated at 8 and 4 bits (its issue
  named 16-bit limbs as the case for genericity "when the record asks for it"; this record asks for
  it, for 4 bits).
- #2234 declares the primitive set above, removes the arithmetic emitters and measures the fixtures
  against this record's baseline.
- The cost profile of `dos622` gives one table lookup the unit cost, so that extraction ([ADR 0304](0304-equality-saturation.md))
  can weigh a library form against another.

## As implemented (#2234)

The integer arithmetic of `dos622` is the limb library's at the limb width 4; the backend computes only
what the profile keeps: byte operations on two digits, conversions, `Limb`/`WithLimb` (`PLMB`, `PWLB`)
and the equality of two words in one `IF`. Departures from the decision, each with its reason:

- **Not every one of the 1 195 lines left.** Removed: the 32-bit shifts, wide multiply, PEXT/PDEP,
  population count, leading and trailing zeros, complement, and the whole 64-bit family except
  negation and decrement. Kept, because representation code calls them, not the program's arithmetic:
  `padd`, `psub`, `pmul`, `pudiv`, `psdiv` and `pcmpu` for addresses, pointers, bounds checks, lists
  and enum steps; `pdec`, `pd64u`, `pneg` and `pneg64` for decimal formatting; `pcmps`/`pcmpu` for the
  order of enum values and `Math.Min`/`Max` of 32 bits; `pand` and `pbit64` for `Enum.HasFlag`. Moving
  them follows decision 4.
- **The library helpers live in overlay frames.** A helper never calls back into the program, so the
  helpers that never call one another share the same variables, each frame above those of its callers,
  and block-scoped locals share words. Without the frames, programs that use many helpers set more than
  the 32 768 bytes of environment.
- **Specialized to the width.** Legalization drops the `width` parameter of every limb helper and
  folds `LimbMask`; with O0023 unrolling counted loops over a constant, the limb positions are
  constants and each limb access is one digit.
- **The tables come first.** `GOTO` reads the script from its top to the label, in DOS as in
  DOSBox-X, and the library's scripts are longer, so the tables and helpers - the targets of most
  jumps - follow the dispatcher, before the program's code. For `uint` multiply that cuts the bytes
  read in search of labels from 393 MB to 171 MB (3.9 MB before the library).
- **The cost is not the measured option 1.** Result 1 measured the limb algorithm written by hand; the
  IR library through the general emitter copies whole words where a hand-written helper moves one
  digit. Commands executed (simulator): `int.MaxValue + 1` 4 391 (baseline 269), `uint` multiply
  65 350, signed division 146 651 (baseline 7 089); scripts are 2.5 to 6 times longer. The outputs are
  equal to the old backend's on every fixture and showcase. The gap is the follow-up of this record
  ([#2321](https://github.com/Hawkynt/Polypiler/issues/2321)):
  value-range facts of a nibble so that a digit is not moved as a word, and the extraction of
  [ADR 0304](0304-equality-saturation.md) choosing between library forms by the cost of `dos622`.

## Rejected alternatives

- **Option 2, bytes over the nibble tables.** Sharing the 6502/Z80 instance is attractive, but on Batch
  a byte is two digits and every byte operation two lookups plus the moves between byte and digit
  variables: 47 % more commands over all vectors, 51 % more on division, up to 63 % more script on a
  fixture. Generic width gives the sharing without the cost.
- **Option 3, keep the Batch runtime.** Costs nothing at run time but keeps 1 195 lines of a second
  arithmetic library that the optimizer cannot see and that no other backend benefits from (ADR 0301).
- **A byte primitive implemented by a 256-entry table per operation.** Would make option 2 as fast as
  option 1 per lookup, but a table of 256 labels per operation and operand pair (65 536 for a binary
  operation) does not fit a script.

## Runs under cmd and dosbox-x

The runs are the workflow of the prototype branch on GitHub's `windows-latest` (`cmd.exe` of Windows
10.0.26100) and `ubuntu-latest` (DOSBox-X from the distribution, `cycles=max`, the script run by
`COMMAND /E:32768 /C` as the oracle runs it), three runs per fixture and one per helper set; every run
with its time and verdict is in [cmd-runs](evidence/0303/cmd-runs.md) and
[dosbox-x-runs](evidence/0303/dosbox-x-runs.md). Wall-clock time on shared runners varies by some
per cent between runs; the command counts of the simulator are the stable measure.
