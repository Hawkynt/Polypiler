# Benchmarks

The benchmark harness measures speed, memory and code size (PRD §13.2) and records what it measured.
It never declares a change a win: a number is gated only by a budget an ADR has set
(ADR-PERF-BUDGETS), and only against a baseline from the same machine and toolchains.

## Adding a benchmark

A benchmark is one file, `tests/benchmarks/<id>.bench.yaml`, checked by
[`spec/schemas/bench.schema.json`](../../spec/schemas/bench.schema.json):

```yaml
id: sum-loop                       # names the file and the results
description: Sums 0 to 999 999 in node and prints the sum.
kind: process                      # process | dotnet
toolchain: node                    # a key of tooling/toolchains.lock
sources: [tests/fixtures/bench/sum-loop.js]
build: [...]                       # optional arguments of a build step on the same toolchain
run: [tests/fixtures/bench/sum-loop.js]
stdin: tests/fixtures/bench/input  # optional
expectStdout: "499999500000"       # optional; a run that prints other is not a measurement
variants:                          # optional; without it there is one variant, default
  - { name: opt-none, args: [--opt, none] }
  - { name: opt-speed, args: [--opt, speed], env: { POLYPILER_OPT: speed } }
warmup: 1                          # runs whose samples are discarded (default 1)
runs: 5                            # measured runs (default 5)
sizes:
  source: [tests/fixtures/bench/sum-loop.js]   # summed as sourceBytes
  binary: [out]                                # read from the run's directory after the build
```

Paths are relative to the repository root; `sizes.binary` is relative to the run's directory, and a
directory counts every file below it. In `build` and `run`, `{root}` is the repository root and
`{configuration}` the configuration `polypiler-tooling` was built in; `{configuration}` is replaced in
`sources` too.

**`process`** runs the program `warmup + runs` times through the sandboxed cross-language runner
(`Polypiler.Core.Verification/Running`), each run in a fresh directory, and records each measured run's
wall time, processor time and peak resident memory as one sample. Processor time and peak memory come
from sampling the process tree every 20 ms - on Linux by following the tree's children in `/proc`, so
that a sample costs what the tree holds and not what the machine runs - and, on Linux, from the
kernel's account of the step once it ends. That account covers a program the runner started itself;
inside bubblewrap it covers bubblewrap alone, which does not wait for the program's namespace, so
there both figures are what the samples saw. A program that still runs in the runner's own address space,
because the system has not replaced it yet, is counted with no memory: what it shows there is the
runner's ([#4766](https://github.com/Hawkynt/Polypiler/issues/4766)). Both are therefore lower bounds for a program of a few
milliseconds, and a program that ends before the first sample may record 0: the numbers are recorded,
never judged.

**`dotnet`** starts a BenchmarkDotNet program once - [`Polypiler.Benchmarks`](../../Polypiler.Benchmarks)
with `--filter` - and converts its full JSON export: each measured iteration is a sample of the time of
one operation, and the memory diagnoser's bytes per operation are `allocatedBytes`. The program runs in
process (`InProcessNoEmitToolchain`), because the sandbox has no network to restore the project
BenchmarkDotNet would otherwise generate. A new in-process benchmark is a class with a `[Benchmark]`
method in `Polypiler.Benchmarks` and a definition that copies the project's build output, as
[`cli-startup.bench.yaml`](../../tests/benchmarks/cli-startup.bench.yaml) does: the sandbox hides the
caller's home, where a checkout may lie. Build the solution in the configuration `polypiler-tooling`
runs in first.

A run that the runner ends (time, memory or output limit, `PLY0031`-`PLY0033`; a missing toolchain,
`PLY0021`), that exits non-zero (`PLY0079`) or prints other than `expectStdout` (`PLY0051`, exit code 5)
is not a measurement: the variant gets no result file, and an earlier one is removed.

## Running and reading

```bash
dotnet run --project Polypiler.Tooling -c Release -- bench run --id sum-loop   # or --all
dotnet run --project Polypiler.Tooling -c Release -- bench compare --baseline old/ --current artifacts/bench [--budgets tooling/bench/budgets.yaml] [--out compare.md]
```

`bench run` writes `artifacts/bench/<id>/<variant>.json` (schema
[`spec/schemas/bench-result.schema.json`](../../spec/schemas/bench-result.schema.json)) and
`artifacts/bench/summary.md`, one row per benchmark and variant, each with the note `record only`.
A result holds:

| Field | Meaning (PRD §13.2) |
| --- | --- |
| `samples[].wallNs`, `cpuNs` | execution time per measured run, warm-up excluded |
| `samples[].peakRssBytes` | peak memory |
| `stats.<metric>` | `median`, `mad`, `min`, `max` of each sample metric |
| `buildNs` | build time, the median over the measured runs |
| `sourceBytes`, `binaryBytes` | generated source size and binary size |
| `allocatedBytes` | compilation cost in process: bytes allocated per operation (`dotnet`) |
| `allocations` | allocation count, where a measurement provides it; BenchmarkDotNet reports bytes only, so it is `null` today |
| `extra` | further named metrics a caller supplies, for example instruction counts |
| `environment` | operating system, its version, architecture, CPU model, logical cores, toolchain versions and their SHA-256 `fingerprint` |

The statistics are integer nanoseconds and bytes. The median of an even count is the mean of the two
middle samples, rounded half to even; `mad` is the median absolute deviation from the median (Hampel,
JASA 69, 1974). No sample is removed as an outlier: the slow run stays in `max` and widens `mad`.

## Comparing and budgets

`bench compare` pairs results by ID and variant and prints a table of every metric with the baseline,
the current value and the relative change:

- a pair from different environments is not compared: `PLY0072` names the first field that differs;
- with `maxRelativeMad` in the budget file, a pair whose wall time has `mad / median` above it is
  unstable and not compared (`PLY0072`);
- a metric with a budget regresses when `current > baseline * (1 + maxRegressionPercent / 100)`; the
  limit itself passes; a regression is `PLY0073`, exit code 1;
- a metric without a budget is `record only`, however large the change;
- a baseline of 0 is never divided by: 0 to 0 is `0 %`, 0 to more is `new value`;
- a benchmark on one side only is `new` or `removed`, never a regression.

The product budgets are [`tooling/bench/budgets.yaml`](../../tooling/bench/budgets.yaml), set by
[ADR 0006](../adr/0006-performance-budgets.md) from the baseline series under
[`baseline-p0/`](baseline-p0): only metrics that repeat exactly are gated, at no increase; wall time,
processor time and peak memory are record only.
[`tests/fixtures/bench/budgets-test.yaml`](../../tests/fixtures/bench/budgets-test.yaml) exists only to
test the comparison. A budget file has this form:

```yaml
schemaVersion: 1
maxRelativeMad: 0.1            # optional
budgets:
  - { id: sum-loop, variant: default, metric: wallNs, maxRegressionPercent: 10 }
```

Related: [verification and release gates](../quality/VERIFICATION.md) · [documentation index](../README.md).

## Parser benchmarks

A generated parser is to take at most the CPU time of the hand-written parser it replaced, cold and
warm ([ADR 1000](../adr/1000-grammar-described-frontends.md), decision 5, revised by
[#1692](https://github.com/Hawkynt/Polypiler/issues/1692); the migrations themselves merged under the
first version's 2×).
`polypiler-tooling bench parsers` measures that the same way for every migration:

```bash
dotnet run --project Polypiler.Tooling -c Release -- bench parsers --language go --corpus "$(go env GOROOT)/src" --out artifacts/bench/parsers-go.json
dotnet run --project Polypiler.Tooling -c Release -- bench parsers --language python --corpus <CPython>/Lib --rounds 3
```

It runs every parser the language has in this build - `hand` and `generated` while both exist - over
every file of the corpus in one process, a cold round and then `--rounds` warm ones (3 by default),
and prints per parser the wall-clock time, the CPU time of the process over the round (every thread,
the collector's included: on a loaded machine the wall clock measures the other processes), the
throughput and the bytes allocated (counted for the whole process: run it alone), the ratio of the
generated parser to the hand-written one in both times, and the files on which their verdicts differ.
`--out` writes the same as JSON
([`spec/schemas/parser-bench.schema.json`](../../spec/schemas/parser-bench.schema.json)). A missing
corpus exits 66.

The hand-written parsers exist only in the history: a ratio against one is measured with the
`polypiler-tooling` of the commit before its migration, run alternately with the current one on the
same corpus, and the least CPU time of each kept. CI's `parser bench` job does the same for every
language with the build of the pull request and of its merge base with main - Go on the `src/net` of
the pinned go, the others on `tests/fixtures` - and writes the ratios into the run's summary. It fails
on nothing: two runs of one build differ by up to 2× in CPU time on a shared machine, more than the
changes it would judge.

Measured so far, Release, .NET 10, warm rounds after a cold one:

| Language | Corpus | Hand-written | Generated | Ratio | Allocated (hand, generated) | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| Python | CPython 3.14.8 `Lib/`, 1870 files, 35.1 MiB | 13.8–14.1 s | 15.0–15.3 s | 0.98× cold, 1.07–1.09× warm | 12.6 GiB, 9.3 GiB | 0 |
| Go | go1.27.4 `src/`, 8088 files, 88.4 MiB | 4.7 s | 7.9–8.0 s | 1.54× cold, 1.69–1.72× warm | 4.5 GiB, 5.9 GiB | 0 |
| Visual Basic (VB6 / VBA) | 24386 modules both parsers accept - the `.bas` fixtures, the tests' modules, the backend's output for the C# fixtures, generated modules - 6.6 MiB (no public VBA corpus has a licence that allows it) | 236–278 ms | 360–424 ms | 0.87× cold, 1.37–1.59× warm (ten rounds) | 377 MiB, 501 MiB | 0 |
| VBScript | 4497 scripts - the tests' scripts, the backend's output for the C# fixtures, generated scripts - 3.0 MiB, each lexed by the same lexer first | 91–107 ms | 143–200 ms | 1.51–1.60× cold, 1.43–1.87× warm (ten rounds) | 141 MiB, 200 MiB | 0 |
| Rust | 21433 sources both parsers accept - the `.rs` fixtures, the tests' Rust strings, the Rust backend's output for the C# fixtures, The Rust Reference's examples, generated sources - 6.6 MiB | 430–477 ms | 597–684 ms | 0.74× cold, 1.26–1.51× warm (ten rounds) | 504 MiB, 643 MiB | 0 |
| Perl | 6395 files, 65.4 MiB - the perl distribution's own `t/` and `lib/`, the tests' Perl fixtures and vendored modules | 7.3 s cold, 4.5–4.6 s warm (CPU) | 9.3 s cold, 5.8–5.9 s warm (CPU) | 1.26× cold, 1.25–1.31× warm (CPU time, the machine under load) | 2.3 GiB, 2.7 GiB | 0, and 0 tree or message differences ([#1616](https://github.com/Hawkynt/Polypiler/issues/1616)) |
| Kotlin | 137 files, 0.5 MiB - the 17 hand-written ones of `tests/fixtures`, plus 120 modules translated from the C# and JavaScript fixtures through the Kotlin backend itself | 214 ms cold, 25 ms warm steady | 240 ms cold, 33–35 ms warm steady | 1.12× cold, 1.38–1.40× warm (20 rounds) | 32 MiB, 34 MiB | 0 ([#1643](https://github.com/Hawkynt/Polypiler/issues/1643)) |
| C++ | 191 files, 1.3 MiB - the 10 hand-written ones of `tests/fixtures/cpp`, plus 181 modules translated from the C# and JavaScript fixtures through the C++ backend itself | 157 ms cold, 21–25 ms warm settled | 226 ms cold, 26–30 ms warm settled | 1.44× cold, 1.15–1.33× warm steady (20 rounds; the early rounds ran under load, up to 2.99×) | 39–40 MiB, 44–46 MiB | 0 ([#1645](https://github.com/Hawkynt/Polypiler/issues/1645)) |
| C | 551 files, 36 KiB - the 143 fixtures of `tests/fixtures/c/syntax` and 408 of the snippets of `snippets.txt` as files (no public C corpus parses without its own preprocessor) | — (none: clang is the oracle) | 95 ms cold, 49–67 ms warm (20 rounds; each parse starts its own thread for the stack) | — | —, 11 MiB | 0 against clang 23 ([#1681](https://github.com/Hawkynt/Polypiler/issues/1681)) |
| Java | Guava 33.4.0 (`5c71d2a`), 3292 files, 27.5 MiB, at release 21 | — (none: javac's parse-only phase is the oracle) | 2.31 s cold, 1.71–1.75 s warm (16 MiB/s) | — | —, 3.6 GiB | 0 against javac 21 at `--release 17` and `21` ([#1683](https://github.com/Hawkynt/Polypiler/issues/1683)) |

### The generator's own speed (#1692)

Measured with the change against the build before it, alternately on the same machine under load,
the least CPU time of each over every round kept, Release, .NET 10:

| Grammar | Corpus | Cold CPU, before → after | Warm CPU (least), before → after | Allocated, before → after | Against the hand-written parser now |
| --- | --- | --- | --- | --- | --- |
| Go | go1.27 `src/cmd/compile`, 24 MiB | 3.59–3.93 s → 3.34–3.51 s | 2.43–2.52 s → 2.06–2.16 s | 1495 → 1433 MiB | 1.6× cold, 1.5× warm (hand: 2.12–2.16 s, 1.41–1.59 s, 1121 MiB) |
| Go | go1.27 `src/net`, 5.4 MiB | 1.28–1.47 s (unchanged) | 0.28 s → 0.27 s | 306 MiB | 2.0× cold, 1.37× warm (hand: 0.66–0.68 s, 0.19–0.20 s, 239 MiB) |
| Python | nine packages of CPython 3.13's `Lib/`, 4.9 MiB | 2.53–2.73 s → 2.50–2.58 s | 0.77–0.81 s → 0.74–0.75 s | 465 → 463 MiB | the recorded ratio times 0.93–0.97 (not measured again against the hand parser) |
| Perl | 640 files of the perl corpus, 7.0 MiB | 2.25–2.33 s → 2.28–2.35 s | 0.38–0.40 s → 0.36–0.37 s | 213 MiB | about 1.2× (1.25–1.31× recorded, times 0.92–0.97) |
| Kotlin, C++, Rust, VBScript, Visual Basic, Batch | the fixtures and the backends' output for the C# fixtures, 0.04–0.18 MiB each | unchanged within the noise | unchanged within the noise (6–27 ms) | unchanged | as recorded above |

The chunked token buffer and the lighter rule entry pay where sources are long - Go's 24 MiB, a 15 %
cut of the warm CPU time - and are lost in the noise on corpora of a few hundred kilobytes, where the
JIT dominates. What keeps Go above its hand-written parser, measured: with the collector all but
switched off (`DOTNET_GCgen0size` at 512 MiB) the generated parser still takes 1.48× the hand
parser's CPU time, so about half the gap is the code - a rule call per level where the hand parser
switched on the token, twice the calls for an expression - and half the collector, which promotes
40 % more bytes: the 5.9 million token objects the parse keeps for backtracking, which the hand parser
never made. Cold, the generated parser is three times the hand parser's code (7800 lines against
2500) and the JIT compiles it all. The levers left, none of which changes ordered choice: tokens as
structs in the buffer (the runtime and every hand-written half), first-token dispatch where a rule's
alternatives start with tokens the grammar names, and fewer, larger rule methods.

**Tokens as values.** A grammar that declares `@token_struct` derives from `ValueParserBase`, whose
expectations give a `Nullable` of the token, and its buffer keeps the tokens in its chunk arrays with
no object each. Go's token became a 32-byte struct (it was a 48-byte object and an 8-byte reference):
over `src/cmd/compile` the parse allocates 1382 MiB instead of 1433, the collector promotes 4152 MiB
instead of 4843 (15 % less; the hand-written parser's 3431) and runs 27 full collections instead of 35.
In three alternating pairs on the loaded machine the least warm CPU time was 3.53, 3.13 and
2.50 s against 3.80, 3.82 and 3.49 s before: 7 to 28 % less, every pair in the same direction. A value
token boxes where a rule of type `object` returns it, which Go's `semi` did on every statement; a
rule whose value no caller reads (only whether it matched) now gives the dummy instead, which takes
the allocation to 1359 MiB and the warm CPU time a further 7 to 10 % down (2.59 and 2.26 s against
2.78 and 2.50 s). The other grammars keep object tokens: their
lexers made the same objects for the hand-written parsers, so there is no gap of this kind to close.

**Chunks kept for the next parse.** A parse holds every token it read until it ends, since a rule may
return to any of them, so over a long source the buffer's chunks outlive the young generation and the
collector copies them before they die: 243 MiB of Go token arrays over `src/cmd/compile`, which the
hand-written parser, reading one token at a time, never made. The end of `Run` now leaves the chunks
wholly before its position, cleared, to the next parse on the thread (256 at most, 8 MiB of Go
tokens), for every grammar; the position on stays, for a caller that reads on (Kotlin's templates,
Python's check of the rest of a refused source).
Over `src/cmd/compile` the parse allocates 1225 MiB instead of 1359 (the hand-written parser's 1121;
the rest is the grammar's own lists and part objects), the collector promotes 1991 MiB instead of
2172 in a cold round, and its pauses take 932 ms instead of 1522. The CPU time, measured with the
machine at a load of 27 to 30, moved within the noise: 2.16 and 2.87 s warm against 2.17 and 2.95 s,
the hand-written parser 2.22 and 2.31 s in the same pairs.

**First-token dispatch** ([GRAMMARS.md](../architecture/GRAMMARS.md#first-token-dispatch)). An
alternative the next token cannot start is no longer tried, its failure recorded as the attempt would
have; Python, Kotlin, Rust and C++ declare `@literals_by_text`, so that their keywords and operators
count. The generated code tests 58 alternatives of Python, 83 of Rust, 45 of Go, 39 of C++ and of
VBScript and 31 of Kotlin. Three alternating pairs each, least warm CPU time against the build before:
VBScript 9–10 ms against 12 ms, Python 0.48–0.50 s against 0.50–0.53 s, Rust, C++ and Kotlin within
a millisecond, Go unchanged (0.255–0.27 s on `src/net`, 2.20–2.28 s on `src/cmd/compile`). Go gains
nothing because its grammar already tests the next token in predicates where go/parser switches on
it, and its hot rules start with those predicates or with tokens a method reads. Left-factoring - parsing the
common prefix of `A B | A C` once - is not done: the second parse of `A` is redundant only where its
actions have no effect beyond their value, which the generator cannot see in C# actions (Go's
`BeginPrimary` keeps state), and a prefix of tokens alone costs one buffer read to repeat.

**Left recursion with the value in hand.** Python's grammar is the one with left recursion (Go, Rust,
Kotlin, C++ and the others write their operators as loops), and its seed growing dominated the calls:
of 8.3 million rule calls over the Python corpus, the leaders and their bodies took 4.7 million, most
of them the call of the rule itself at the start of each recursive alternative, which reads the
memo. Nine of its ten left-recursive rules recurse directly, and now take the value grown so far as a
parameter (`attr` recurses through `name_or_attr` and grows as before). Counted in user-space
instructions, which the load of the machine does not move (`DOTNET_TieredCompilation=0`, the
collector non-concurrent): 3.96–4.01 billion per warm round over the Python corpus instead of
4.37–4.40, 9 % less, and 5.68 instead of 6.05 billion for a run with the cold round alone. Two other
ways to fewer rule methods measured nothing: the JIT inlining every method called from one place
(`AggressiveInlining`) left Go's warm instructions within 1 % and raised the cold run by 1 to 17 %
(more code compiled), and testing a token whose value nobody reads by its kind alone, without
returning the token, changed nothing - the JIT already elides the copy. Go's generated parser takes
1.26× the instructions of the hand-written one per warm round (2.41 against 1.92 billion on `src/net`)
with no single construct to blame: 5.6 million rule calls, four to five per token, where the hand
parser decides on one token in a switch.

**First characters for Perl's tokens.** Every token of Perl's grammar is read by a method in a mode
(term or operator), so first-token dispatch knew no start, and the operator ladder `T8` to `T19` cost
twelve rule calls after every operand, each failing on its method's token. The grammar now declares
the characters each operator, variable, cast and number token starts with (`@start_char RawNext`), and
the generated code tests the next character before it calls into the ladder or a rule that starts so.
Over 640 files of `core_perl` (10.6 MiB) the rule and hook calls fall from 23.5 to 18.4 million a
round, and the user-space instructions per warm round from 7.69 to 7.17 billion (7 % less; the
hand-written parser 5.87, so 1.22x). The trees and the errors are byte for byte those of before over
2253 files (38.8 MiB: `core_perl`, the system's perl libraries and the fixtures, 121 of them refused),
with every read checked against its declaration.

**Empty loops of Perl.** Most of Perl's `x*` loops match nothing, and each still made a `List<T>`.
Under `@readonly_loops` such a loop is an `IReadOnlyList<T>` made on its first match and the shared
empty array otherwise; the actions and the hand-written methods that take one read it only, which the
type now enforces. The allocation per warm round falls from 420 to 387 MiB (the hand-written parser
364 MiB); the instructions stay at 7.1 billion. The statement words and the variable and cast tokens
of the hand-written half are tested in place, without a delegate per test; a comma item is a struct,
and a statement or list head equal to the last one made is that one (383 MiB, 7.12 billion). Trees
and errors are again those of before over the 2253 files.

**Missed literals of Perl.** Literal-first alternatives - `Unary`'s seven `term('!')`, `term('-')`
and the like, the `**`, `?`, `..` and assignment tails - were each attempted at every operand, a hook
call and a failed match apiece. Under `@missed_literal Missed` they are dispatched on their first
character, and a skip records the literal its attempt would have missed, so Perl's messages are
unchanged. User-space instructions per warm round fall from 7.12 to 7.06 billion (1.20x); trees and
errors, messages included, are those of before over the 2253 files with every read checked.
The lexer now also keeps the token at its position in both modes, as the generated parser asks for
a term and an operator at one place: 6.93 billion (1.18x).
Optional items and loops of none or more are then tested where they stand, before their call: the
operator tails after every operand (`**`, `?`, `..`, assignment, `++`) and the postfix and comma
loops are no longer called where they cannot match: 6.85 billion (1.17x).
Perl counts no nesting (`@no_nesting_limit`), so its rules enter and leave no level: 6.79 billion
(1.16x), the cold run 9.12 to 9.02 billion.
Forced calls of rules that cannot fail are inlined (`@inline_total`): `Assignment` reads `Ternary`,
`Range` and `B8` in place, `Unary` reads `Power`, `Postfixed` reads `ChainSeed`: 6.73 billion (1.15x).
Go (`src/net`, 2.49-2.52 billion) and Python (3.87-3.91 billion) are unchanged by these steps within
the noise. A precedence-climbing loop generated from a declared operator table would replace the walk
down Perl's ladder; trying the ladder in place, without its calls, saved 0.1 %, so that is its bound
and it was not built. This is the floor of #1692, recorded in ADR 1000 decision 5.

**Cold start.** The bench's cold round runs `polypiler-tooling`, an ordinary build, so the JIT compiles
every parser method it reaches, and a generated parser has three times the code of the hand-written
one. The `polypiler` that ships is not built that way. `_build.yml` publishes it self-contained,
single-file and `PublishReadyToRun` (`Polypiler.Cli.csproj`); for a single file the SDK makes that
composite, so the parsers come precompiled and a cold run compiles none of their methods. Measured
on that executable, a fresh process per run, `translate --from go --to csharp`, least CPU time of
six to eight alternating runs, the executable built from the hand-written parser against the one
built after #1692's levers: `tests/fixtures/go/frontend/checksums.go` 476 against 485 ms (1.02×),
`net/http/server.go` (137 KiB) 336 against 347 ms (1.03×), and `cmd/compile/internal/ssa/rewriteAMD64.go`
(2.5 MiB) 826 against 959 ms (1.16×; about 300 ms of each is the process start shared by both). The
cold start itself is no longer a gap. What remains on a long source is the warm gap of the code,
which the cold round of the bench shows on top of the JIT.

## Cost harnesses

The cost profiles of the targets (`spec/targets/<language>/<profile>/cost.yaml`) are measured by harnesses of
their own, not by `bench run`: `tests/benchmarks/cost/` holds one per language level, the workflow
`cost-bench.yml` runs them on the reference runners, and `polypiler-tooling cost derive` turns a report into a
profile (#2201). The reports the profiles cite are in [`cost/`](cost/README.md).
