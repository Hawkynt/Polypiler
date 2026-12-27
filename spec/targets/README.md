# Target profiles

One folder per target profile, `spec/targets/<language identifier>/<profile>/`. `target.yaml` is the spec
document of the family `targets` ([spec/README.md](../README.md#family-targets)); `cost.yaml` beside it is the
profile's cost profile, which the spec validator skips and the cost model checks.

## Dimensions

A profile states the dimensions of [TARGETS.md](../../docs/architecture/TARGETS.md#target-profile-is-a-tuple).
The mechanism that composes them from axis files is [#251](https://github.com/Hawkynt/Polypiler/issues/251).
No dimension is taken from the machine Polypiler runs on; an unstated one is `unknown` and blocks what
depends on it.

| Dimension | Stated today by | Planned |
| --- | --- | --- |
| Language/version | the folder names (`<language identifier>/<profile>`) and `spec.language`, `spec.profile` | — |
| Execution model | the language: C# runs on the CLR, JavaScript in an engine | an axis of #251 |
| ISA | N/A for both seeded languages: their output is source | an axis of #251 for native targets |
| CPU extensions | `spec.simd` (the vector widths the runtime offers) | the CPU feature axis, #772 |
| OS/environment | the host capability of each profile (ADR 0010), in the backend | an axis of #251 |
| ABI | `spec.abi` (`name`, `byteOrder`, `pointerBits`), `spec.alignment`, `spec.pointers`, `spec.unions` | — |
| Resource limits | `spec.limits` (integer widths only) | `rom`, `ram`, `stack`, `tableBytes`, `lineLength`, `environmentBytes`: #2202, budgets #770 |
| Semantic contract | `--compat` (ADR 0014), recorded in the manifest | a profile default through #251 |
| Objective | `--opt` and `cost.yaml` | the objectives `speed`, `size`, `memory`, `balanced` as options |

`byteOrder: host` names the byte order of the machine the generated program runs on, a fact of the
target runtime. It never names the machine Polypiler runs on.

## `cost.yaml`

The abstract costs the cost model (`Polypiler.Core.Optimize.Cost`, [TARGETS.md](../../docs/architecture/TARGETS.md#cost-model))
ranks equivalent forms by, PRD §4.8 and §23.5. Every number is a non-negative integer in units the profile
chooses; only their ratios matter. A form the file does not list is unavailable on the target. Schema:
[`schemas/cost-profile.schema.json`](../schemas/cost-profile.schema.json).

| Key | Required | Content |
| --- | --- | --- |
| `profile` | yes | the profile's name |
| `unknownTripCount` | yes | the count used for an element count, trip count or amount of work that is neither a constant nor in a proven range (a range gives its midpoint) |
| `default` | yes | a cost: what an operation the profile does not list costs; a decision priced by it says `default cost` |
| `operations` | no | map `Op.type` → forms; each form one of `native`, `sequence` (a cost each) and `helper` (`call`: the cost of one call, the body's execution included; `body`: the cost of the body, counted once per module), at least one per operation |
| `loop` | yes | `overhead`: the test and step of one loop iteration |
| `swar` | no | `registerBits` (≥ 1), `setup`, `perBlock`: SIMD within an integer register |
| `simd` | no | list of `width` (≥ 1), `setup`, `perBlock`, one per vector width |
| `threads` | no | `count` (≥ 1), `spawn`: worker threads and the cost of starting and joining them |
| `gpu`, `npu` | no | `transfer`, `perElement`: an accelerator and the cost of moving the data there and back |
| `source` | yes | where the numbers come from: `kind: measured` with `report` (the repository path of the harness report), `run` (the URL of the workflow run), `machine` (runner image and CPU model) and `runtime` (`<toolchain key>@<version>`, with the stand-in note where there is one); or `kind: fixture` with `issue`, for a test profile only. A file under `spec/targets` is `measured` |
| `forms` | no | list of the optional forms the target's backend realizes, each a name registered in [`optimize/forms.yaml`](../optimize/forms.yaml) (case-sensitive, at most once); `IsAvailable` answers `true` for exactly these besides the forms of the other keys. A form states benefit and realization, never legality, and changes no cost |

A cost is a mapping of `latency` and `size` (required) and `memory` and `allocations` (optional, 0 when absent).
A missing `swar`, `simd`, `threads`, `gpu` or `npu` means the target has none; a missing `forms` lists no
optional form.

The cost model names the data paths of an element-wise operation after these keys: `scalar` always,
`swar-<registerBits>` for the `swar` key and `simd-<width>` for each entry of `simd`. Which of them is legal for a
loop, and how the legalizer chooses between native SIMD, `Vector<T>`, WebAssembly SIMD, SWAR, retro forms and
scalar code, is the [vectorization guide](../../docs/architecture/VECTORIZATION.md).

`Op.type` names an operation of the IR at a scalar type: `Op` is a member name of `IrBinaryOp`, `IrUnaryOp` or
`IrIntrinsicOp` (`Xor`, `Negate`, `RotateLeft`, `PopCount`), `type` the lower-case name of a scalar `IrTypeKind`
(`bool`, `i8`, `u8`, `i16`, `u16`, `i32`, `u32`, `i64`, `u64`, `f32`, `f64`). The element width of the type sets
the lanes of a SWAR register or a vector (`bool` counts as 8 bits); a register narrower than one element offers
no such path.

```yaml
profile: narrow
unknownTripCount: 16
default: { latency: 2, size: 2 }
operations:
  RotateLeft.u32:
    sequence: { latency: 3, size: 3 }
    helper:
      call: { latency: 12, size: 2 }
      body: { latency: 0, size: 20 }
  Xor.u8:
    native: { latency: 1, size: 1 }
loop: { overhead: 2 }
swar: { registerBits: 64, setup: 4, perBlock: 1 }
source: { kind: fixture, issue: "#155" }
```

The formulas the model prices with (`CostFormulas`):

| Form | Latency | Size |
| --- | --- | --- |
| native, sequence at `s` call sites | `s × latency` | `s × size` |
| helper at `s` call sites | `s × call + body` | `s × call + body` |
| loop of trip `t`, body `b` | `t × (b + overhead)` | `b + overhead` |
| unrolled | `t × b` | `t × b` |
| scalar over `n` elements | `n × op` | `op` |
| SWAR / SIMD over `n` elements, `lanes = bits / element bits` | `setup + (n / lanes) × perBlock + (n mod lanes) × op` | `setup + perBlock + op` |
| threads over `w` units of work | `spawn + (w + count − 1) / count` | 0 |
| gpu, npu | `transfer + w × perElement` | 0 |
| cpu | `w` | 0 |

Diagnostics: `PLY0355` (exit 3) — `target profile '<language>/<profile>' has no cost profile`; the model never
falls back to a default profile. `PLY0356` (exit 4) — `cost profile '<path>': <key>: <problem>`, at the line of the
node: invalid YAML, a missing required key, a negative or non-integer number, an unknown key, or an operation the
IR does not know.

A shipped `cost.yaml` is measured, never typed (#2201). The cost harness of its language
(`tests/benchmarks/cost/`) runs every form of an operation as a dependent chain against an empty loop and
`Add.u32` in the same process; the workflow `cost-bench.yml` runs it on the reference runners and uploads the
report, which is committed under `docs/benchmarks/cost/`. `polypiler-tooling cost derive --report <json>
--profile <language>/<profile> --out <cost.yaml>` then writes the file by one rule: a latency is
`round(10 × (t − t_loop) / (t_add − t_loop))`, at least 1, half away from zero, the median over the launches; a
size is counted from the form (IL bytes in C#, UTF-8 bytes of the printed text in JavaScript); an allocation is
one object or `BigInt` the form creates per operation; memory is 0. Time is record only (ADR 0006): no check
compares a measured number. `csharp/net10.0`, `csharp/net2.0`, `javascript/es5` and `javascript/es2022` ship
one; another target adds its own the same way. The test profiles are `tests/fixtures/optimize/cost/wide.yaml`
and `narrow.yaml`.
