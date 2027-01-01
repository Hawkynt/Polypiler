# Frontends, backends and target profiles

**Status:** planned integrations; consult [PRD §3](../prd/01-product-and-targets.md#s3) for phased support obligations. Both source and target support are independent capabilities.

## Three importer families

**Source frontends** parse source syntax with native language semantics. First targets are C# (Roslyn), JavaScript (existing Cipher pipeline) and PowerBASIC (existing PB-Compiler binder). Follow-on languages include C, C++, Rust, Kotlin, Perl, Python, TypeScript, Java, Go, Delphi, FreeBASIC, PHP and Ruby.

**Intermediate/bytecode frontends** lift LLVM `.ll`/`.bc`, MSIL, JVM bytecode, WebAssembly, tokenized BASIC and format-specific BASIC p-code. The importer must retain ABI, runtime linkage, versions, metadata and exceptional behavior. LLVM is an additional interchange representation, not a replacement for Polypiler's semantic IR; GCC GENERIC/GIMPLE is separate from LLVM and needs its own adapter.

**Machine-code frontends** lift x86/x64, ARM/AArch64, MOS 6502 and later other processors through decoded instruction semantics, register/flag SSA, stack and call-convention recovery, memory provenance, and explicit unresolved platform effects. Function entry, CPU model, code/data mapping and environment must be supplied or discovered reliably.

## Export families

- **Source emitters:** valid native syntax, types, imports, modules and [minimal required helpers](LANGUAGE-LOWERING.md#runtime-closure).
- **IR emitters:** LLVM-compatible IR/bitcode where legal; other bytecode emitters only after runtime/verification coverage.
- **Native emitters:** x86-16/DOS via existing PB-Compiler architecture; MOS 6502 and other CPUs through target-specific machine IR, register/zero-page allocation and executable formats.
- **Packaging:** builds or modules with provenance, test fixtures, dependency manifests and licenses. The helpers and portable implementations a backend copies into an output are MIT ([LICENSE-OUTPUT.md](../../LICENSE-OUTPUT.md)), each source file of them states its licence in an `SPDX-License-Identifier` header, and a backend reports every helper it emitted with its origin and licence, which the header of the generated file and its manifest record.

A backend cannot silently map an untranslatable instruction or library call to a placeholder. It must lower, bridge, retain a compatible dependency, or diagnose it.

```mermaid
flowchart TB
  Source["Source frontend"] --> IR["Shared semantic IR"]
  Portable["Bytecode / LLVM importer"] --> IR
  Machine["Machine-code lifter"] --> IR
  IR --> Legalize["Legalize against the exact<br/>target profile and capabilities"]
  Profile["Language, runtime, OS, CPU,<br/>ABI and optimization policy"] --> Legalize
  Legalize --> Supported{"Surviving operations<br/>are representable?"}
  Supported -->|yes| SourceOut["Source backend"]
  Supported -->|yes| LLVM["LLVM backend"]
  Supported -->|yes| Native["Native backend<br/>including x86-16 / DOS"]
  Supported -->|no| Diagnose["Explicit capability diagnostic"]
  LLVM --> LLVMTools["Compatible LLVM toolchain"]
  Native --> NativeTools["Target-specific assembler,<br/>runtime or emulator"]
```

LLVM and native/DOS emission are separate routes; support for either does not establish the other.

## Target profile is a tuple

A target profile is a tuple of dimensions. The resolver of
[#251](https://github.com/Hawkynt/Polypiler/issues/251) composes it from axis files. This section names
the dimensions and what each means; #251 decides how they are spelled and combined. No dimension is
ever taken from the machine Polypiler runs on. A dimension nobody stated is `unknown`, and whatever
depends on it is blocked with a diagnostic instead of guessed.

| Dimension | What it fixes | Examples | Manifest field (PRD §10.2) |
|---|---|---|---|
| Language/version | the language and the version of it the output is written in, or the input was written in | C# 2.0 for `net2.0`; ECMAScript 5; PowerBASIC pb35; Perl 5; C64 BASIC V2 | `target.language`, `target.profile`; `frontend.language`, `frontend.profile` |
| Execution model | how the output runs: native code, JIT, a VM's bytecode or an interpreter | JIT on the CLR for C#; a JavaScript engine; `cmd.exe` or `COMMAND.COM` interpreting Batch; native code for a 6502 | `target.runtime` |
| ISA | the instruction set the output, or the input binary, is written in; N/A for a source language that runs on a VM or an interpreter | x86-64, ARM64, x86-16, MOS 6502; MSIL and JVM bytecode as the ISA of their VM | `target.platform` until #251 gives it a member of the `profile` section |
| CPU extensions | the optional instructions of the ISA the output may use or the input does use | SSE4.2, AVX2, BMI2, NEON ([#772](https://github.com/Hawkynt/Polypiler/issues/772)); 65C02 over 6502 | `profile` section (#251) |
| OS/environment | the host services the output may call: process, files, console, environment ([ADR 0010](../adr/0010-ir-host-layer.md)) | Windows, Linux, DOS, C64 KERNAL, a browser, freestanding | `target.platform` |
| ABI | the call convention, data layout, byte order and pointer width at the boundary of the output | ECMA-335 for C#; Win32 cdecl/stdcall; System V; segmented DOS conventions | `profile` section (#251); `target.yaml` `abi` today |
| Resource limits | the hard limits the output must fit, never traded against cost ([ADR 0302](../adr/0302-capability-levels.md), *Feasible*) | RAM, ROM, stack, time, table size, line length (127 characters in DOS Batch), environment space | `profile` section limits; the measured use in `budget` and `resources` |
| Semantic contract | which observable behaviour a translation keeps ([ADR 0014](../adr/0014-compatibility-contract.md)) | `semantic` (functional equivalence, the default), `hardware` (exact access widths); `timing` reserved; an explicitly relaxed floating-point tolerance ([ADR 0005](../adr/0005-floating-point-tolerance.md)) | `compatibility.level`, `compatibility.floatingPoint`, `compatibility.kept` |
| Objective | what the cost model minimises among equivalent forms ([cost model](#cost-model)) | `speed`, `size`, `memory`, `balanced` (PRD §4.8); `--opt default` ranks by `balanced` | `optimization.level` |

What runs today: the C# backend has nine profiles (`--target-profile net2.0` … `net10.0`) and the
JavaScript backend five (`es5` … `es2022`). Each profile fixes the language version and the runtime.
`target.yaml` states the ABI facts (`abi`) and the integer limits (`limits`). `--compat` sets the
semantic contract, and `--opt` sets the optimization level (`none` or `default`); the objectives of
PRD §4.8 are not options yet. In `target.yaml`, `byteOrder: host` means the byte order of the machine
the generated program runs on, which is a fact of the target runtime (.NET's `BitConverter` follows
it). It never means the machine Polypiler runs on.

### The source is a profile too

The input has a profile with the same dimensions, wherever they apply. A 6502 binary's byte order,
decimal mode and 8-bit registers are facts of its source profile. A C# file's 32-bit `int` and
wrapping arithmetic are facts of its language version. None of them comes from the host.

| Dimension | Source profile | Target profile |
|---|---|---|
| Language/version | the frontend's language and `--source-profile` | the backend's language and `--target-profile` |
| Execution model | how the input ran, for the timing and trap behaviour the contract may keep | how the output runs |
| ISA | the ISA of a binary input; N/A for a source-language input | the ISA of native output; N/A for source output |
| CPU extensions | the extensions a binary input uses: an instruction outside them is an error, not a guess | the extensions the output may use |
| OS/environment | the host services the input calls, resolved by the frontend to ADR 0010 intrinsics | the host services the output may call |
| ABI | the layout, byte order and call convention of the input: struct layout, endianness of a binary | the same, for the output's boundary |
| Resource limits | N/A, with one exception: an input proves only that it fit its own machine, so its limits never become the target's | the limits the output must fit |
| Semantic contract | the behaviour the source language defines: the default contract per source language (#1999) | the contract the translation keeps, at most what the source defines |
| Objective | N/A: an input has no objective; the user's objective applies to the output | the objective of `--opt` |

Width, layout, byte order and arithmetic are stated for the source and for the target separately.
A translation from a big-endian source to a little-endian target therefore converts explicitly
wherever the order is observable.

### Computational and environmental portability

- A translation is **computationally portable** to a profile when every operation it computes is
  *Representable* there ([ADR 0302](../adr/0302-capability-levels.md)): natively, through a helper or
  through a sequence.
- It is **environmentally portable** when every host service it uses (ADR 0010) exists in the target
  profile's OS/environment.
- The two are independent. A checksum routine is computationally portable to Batch and needs no host
  service. A file copier is computationally trivial and still not portable to a freestanding 6502.
- The capability report states both, for every source/target pair.

### Capability levels

"Does the target have it?" has six meanings, decided in [ADR 0302](../adr/0302-capability-levels.md).
Each is answered by one component.
- Representable, Native, Legalizable and Observable are legality.
- Profitable is preference.
- Feasible is a constraint.
- A level never implies another: a native form may still be infeasible or lose a trap the contract
  keeps.

#### Representable

The target can express the semantics at all, in some form. `u64` on ES5 is representable through
`{ hi, lo }` limbs; a volatile store in Batch is not. Not representable means `PLY0102` with the
refusal code `target-capability`.

#### Native

A form of the target's language or ISA computes the operation directly. The capability query of
[#2200](https://github.com/Hawkynt/Polypiler/issues/2200) probes the backend's legalization and check,
and the capability table (`CSharpCapabilities`, the JavaScript library) is what it reads. A rotate is
native on .NET Core 3.0 and later.

#### Legalizable

A helper of the IR library or a sequence of native operations computes it: `RotateLeft32` for a rotate
on ES5, the limb sequence of O0075 for 64-bit arithmetic on ES5. The answer names the helper or the
sequence.

#### Profitable

The profile's cost model ranks the form best for the objective (see the [cost model](#cost-model)
below). It is a preference only; the cost model never decides legality.

#### Feasible

The chosen forms fit the profile's resource limits. It is checked as a constraint before ranking
([#2202](https://github.com/Hawkynt/Polypiler/issues/2202), `PLY0518`), never priced. A 4 KB table on a
2 KB-ROM profile is infeasible however fast it is.

#### Observable

The form keeps every effect the compatibility contract observes, such as trap order and volatile
accesses (ADR 0014, ADR 0012). A form that loses one is never offered.

Today the C# backend's capability table answers Native for its profiles. A profile (`--target-profile net2.0` … `net10.0`) fixes the framework and the C# version of its time, and one capability table (`CSharpCapabilities`) says for every API and every language feature the emitter writes which profile has it first and what replaces it elsewhere: an older call with the same bits, or a private helper emitted only where it is called. A defect of a runtime that changes what correct code computes is a row too, naming the first profile whose runtime has it; the emitter writes the affected expressions in a form the runtime computes correctly there ([known runtime defects](../reference/known-runtime-defects.md)). Adding an operation is one row of that table. The generated file of each profile is compiled against that framework's reference assemblies in the tests, never only against the runtime the tests run on.

### Cost model

The objective dimension has its numbers in a cost profile: `spec/targets/<language>/<profile>/cost.yaml`
beside the target document, format in [`spec/targets/README.md`](../../spec/targets/README.md#costyaml). A pass that
has proven several forms equivalent asks `ICostModel` (`Polypiler.Core.Optimize.Cost`) which is cheapest and
carries no threshold of its own. It answers the level *Profitable* of [ADR 0302](../adr/0302-capability-levels.md) and nothing else. `CostModel` prices the six decision families from the profile: operation form
(`OperationForms`: native, sequence, helper at a number of call sites), loop form (`LoopForms`: loop or fully
unrolled), data path (`DataPaths`: scalar, `swar-<bits>`, `simd-<width>`), placement (`Placements`: `cpu`,
`threads-<count>`, `gpu`, `npu`); storage (unpacked, packed) and evaluation (eager, lazy) are alternatives whose
cost the pass supplies. `CostFormulas` holds the shared formulas, a count that is not a constant is the midpoint
of its proven range (`CountFact`) or the profile's `unknownTripCount`.

`Choose` scores each alternative by the weights of the objective (latency, size, memory, allocations): `Speed`
(1, 0, 0, 0), `Size` (0, 1, 0, 0), `Memory` (0, 0, 1, 1), `Balanced` (4, 1, 1, 1). The lowest score wins, a tie
goes to the lower `Balanced` score, then to the alternative listed first. All arithmetic is exact 64-bit integer
arithmetic and a score beyond `long` is `long.MaxValue`, so every host ranks alike. The decision carries the
detail an opt-report entry records, `cost: <chosen> <score> vs <rejected> <score>, …` (`CostModel.FormatDetail`
formats it for any list). The model never changes IR and never decides legality; a form the profile does not
list is never offered (`IsAvailable`). A target without `cost.yaml` is `PLY0355`, never a default profile; a
malformed one is `PLY0356` naming the key path.

Some rewrites are legal on every target and worthwhile on few: overlapping literals, a stack array,
parallel field arrays, a balanced sum. Such a rewrite's form is optional, and a profile that realizes it lists
it under `forms` (#1205). `IsAvailable` then answers `true` for it in addition to the forms derived from the
other keys, so a pass holds no list of targets. Every listed name must be registered in
[`spec/optimize/forms.yaml`](../../spec/optimize/forms.yaml) with its meaning and the issues that consume it;
an unregistered, duplicate or non-text entry is `PLY0356`. A form never changes a cost and never makes a
rewrite legal. `csharp/net10.0`, `csharp/net2.0`, `javascript/es5` and `javascript/es2022` ship a
`cost.yaml` measured by the cost harness and derived by `polypiler-tooling cost derive`; its key `source` cites
the report under `docs/benchmarks/cost/` and the workflow run (#2201, [format](../../spec/targets/README.md#costyaml)).
Every other backend adds its own the same way. The two test profiles are
`tests/fixtures/optimize/cost/wide.yaml` and `narrow.yaml`.

Do not infer target portability solely from the language name. PowerBASIC for Windows DLL imports and PowerBASIC DOS OMF linking are different targets; a Win64 library is not callable directly from a 32-bit DOS executable.

## Bidirectional support is tested direction by direction

A C# backend and a C# frontend are distinct deliverables. Support is reported for the exact **input representation + constructs + output target profile + runtime requirements**.

| Demonstration | Initial route | Main risk |
|---|---|---|
| Cipher JavaScript → C# | JS source frontend → canonical IR → C# | JS coercions, typed arrays |
| PowerBASIC → C# | PB source frontend → IR → C# | dialect rounding, arrays, error behavior |
| Kotlin CPU deinterlacer → Perl | Kotlin frontend → iteration/memory IR → Perl | indexing, integer behavior, inherited license |
| C# → x86-16/DOS | Roslyn → object/runtime lowering → x86-16 | unavailable .NET runtime features, segments |
| 6502 → C# | machine lifter → explicit effects → C# | flags, self-modification, MMIO |
| C external DLL binding → PowerBASIC Windows | C declarations → ForeignCall/ABI → PB declarations | packing, pointer layout, symbol decoration |
| LLVM → source | LLVM importer → semantic recovery → source backend | lost high-level information, intrinsics |

A Rust adapter around NCNN is **not** proof that neural inference has been translated into independent Rust. Models, weights, operator semantics and third-party licensing must be treated separately.

## Capability diagnostics

A capability decision should say what is missing and where, for example:

    POLY-CAP-UNSUPPORTED:
      source: PowerBASIC DOS (pb35)
      destination: Rust / Linux
      operation: far-pointer runtime call to unresolved DOS service
      reason: target lacks an equivalent runtime binding
      suggestions: provide a compatible adapter or use a DOS target

This is an illustrative format; the versioned diagnostic schema is defined by the PRD.

Related: [PRD and architecture index](../PRD.md#architecture-guides) · [pipeline](PIPELINE.md) · [interop](INTEROP.md) · [verification](../quality/VERIFICATION.md).
