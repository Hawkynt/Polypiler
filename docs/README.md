# Polypiler documentation

This index links the architecture, implementation guides and development workflow. Each page marks
its status: language guides describe the implemented subset, while planned architecture remains a
design rather than an implemented-feature claim.

The [product requirements index](PRD.md) links ten topical parts carrying the normative specification.
Original chapter numbers and section links are retained. The pages here are a readable, cross-linked engineering guide; if a description conflicts with the PRD, create a design decision and reconcile the two before implementation.

## Read in order

1. [Compilation pipeline](architecture/PIPELINE.md) — input discovery to verified generated output.
2. [Intermediate representation and analysis](architecture/IR.md) — semantic types, effects, value facts and passes.
3. [Frontends, backends and targets](architecture/TARGETS.md) — what each importer/exporter must provide, including LLVM, DOS and binary inputs.
4. [Semantic recovery and bit permutations](architecture/SEMANTIC-RECOVERY.md) — undo bit hacks, loop unrolling, and target-specific optimizations.
5. [Foreign interop and ABI legalization](architecture/INTEROP.md) — preserve DLLs, synthesize layouts and marshal safely.
6. [High-level language lowering](architecture/LANGUAGE-LOWERING.md) — generics, interfaces, exceptions, resource scopes and coroutines.
7. [Worked translation walks](architecture/WALKTHROUGHS.md) — the first required cross-language showcases.
8. [Verification and release gates](quality/VERIFICATION.md) — the definition of "supported", test oracles and failure behavior.

## Reference

- [Integer and bit operations](reference/integer-operations.md) — every operation of the IR on every width, its edge cases and its form in each target profile.
- [Floating-point operations](reference/floating-point-operations.md) — every floating-point operation of the IR with its contract, special values and portable implementation.
- [Floating-point accuracy](reference/intrinsics-float-accuracy.md) — the reference vectors and their independent oracle, the ULP harness that measures an implementation against them, and the `accuracy` contract with PLY0262.
- [Intrinsic contracts and the registry](reference/intrinsics.md) — the contract of every intrinsic under `spec/intrinsics/`, bound to its evaluator and fallback: how to add one, the optional properties, several results and the diagnostics PLY0250 to PLY0256.
- [Known runtime defects](reference/known-runtime-defects.md) — defects of a target runtime that change what correct generated code computes, their minimal reproductions and the forms the backends write around them.
- [Import differences](reference/import-differences.md) — where an import could compute something other than the original, and whether it behaves like it, is refused or is announced.
- [polypiler check](cli/check.md) — which functions of files, folders or a project translate, and the reasons that block the others, without writing anything.
- [polypiler search](cli/search.md) — finding a catalogued algorithm by name, alias or tag, the ranking rule and the languages it is verified in.
- [Exit codes](cli/exit-codes.md) — the exit code of every failure category of `polypiler`, generated from the code; `polypiler help exit-codes` prints the same table.
- [Registered options](cli/registered-options.md) — the options and identifiers other areas contribute to the commands of `polypiler`, their planned owners and what is registered today, generated from the code.
- [Value records](reference/records.md) — structs, record structs and fixed-shape object literals: their value semantics, what each frontend imports and how each profile writes them.
- [Classes](reference/classes.md) — sealed classes, record classes, JavaScript classes and constructor functions: the object model of the IR, what each frontend imports and how each profile writes them.
- [Optional values](reference/optional-values.md) — `T?`, `null` and `undefined`: the optional type of the IR, C#'s lifted operators and JavaScript's coercion written out, and how each profile writes `??`, `?.` and `??=`.
- [Variants](reference/variants.md) — the dynamic type `variant`: a value with its COM `VARENUM` tag, made, tested and unboxed by three nodes; Visual Basic's `Variant` rules are the frontend's code over them, and how each backend writes one.
- [Closed tagged unions](reference/unions.md) — `union<i32, str>`: two to four member types in a canonical order, made, tested and unwrapped by three nodes, compared member by member with `==`; every backend refuses it until it has a lowering.
- [Collections](reference/collections.md) — lists, maps and sets: the two orders of enumeration, the equality of keys and the key kept, what a change does to a loop, and how each profile writes them.
- [Sequences](reference/sequences.md) — C# iterators and JavaScript generators: laziness, restartable and single-pass sequences, closing on early exit, the state machine below ECMAScript 2015, and cursors that stay where the last step left them.
- [Sequence operations](reference/sequence-operations.md) — LINQ to Objects and JavaScript's array callbacks: deferred against eager, the order of the lambda calls, one loop per chain, the stable sort.
- [Async functions](reference/async.md) — `async`/`await` between `Task` and `Promise`: why the two runtimes order their effects differently, the order-insensitive subset both agree on, what each frontend imports or refuses and how each profile writes it.
- [Exceptions](reference/exceptions.md) — the exception classes of the IR, the class every trap throws in C# and JavaScript, and the generated error classes of each profile.
- [Generics](reference/generics.md) — generic methods and classes monomorphized in the IR: the instantiations, their equality and order, the JavaScript copies, and how each profile writes them back.
- [Functions and closures](reference/functions-and-closures.md) — delegates, lambdas, local functions and nested functions as function values of the IR: closures over shared variables, the variables of every pass of a loop, and how each profile writes them.
- [Module state](reference/module-state.md) — static fields and module variables shared by every call: their initialisation rule, what each frontend imports or refuses and how each profile and module format writes them.
- [Module graphs](reference/module-graphs.md) — a JavaScript file imported with the files it requires: the UMD factory, the wrapper and CommonJS shapes, what is folded away, how names cross files and what the entry reaches.
- [Catalogue model](catalog/model.md) — algorithm IDs, the catalogue index, what an entry's licence lets its source be used for and the licence of what is derived from it, the model rules and `polypiler-tooling catalog check`.
- [Catalogue store](catalog/store.md) — how `polypiler-tooling catalog build` makes `catalog/index.json` from `spec/catalog/`, its canonical form and the `--check` that refuses a stale index.
- [Catalogue names and selectors](catalog/naming.md) — how a selector (`id`, `id.*`, `id.**`, `*`) picks a namespace or one algorithm, the one rule that maps a catalogue ID to each target language's namespace, the collision rules `catalog build` enforces and `polypiler-tooling catalog list`.
- [Catalogue import](catalog/import.md) — how `polypiler-tooling catalog import` turns a reviewed family descriptor into `spec/catalog/` documents: the licence-bounded `take`, the `cipher-node`, `reference-run` and `published` extractors, agreement, merge and `--check`.
- [Cipher corpus](corpus/cipher.md) — every Cipher algorithm file translated to C# and Rust and checked on its own known-answer tests: the table of what translates, builds and passes, and the refusal reasons by how many files each blocks.
- [Views](reference/views.md) — `Span<T>`, `ReadOnlySpan<T>`, `stackalloc` and `subarray`: the view of the IR, its traps, what each frontend imports and how each profile writes it.
- [Pointers](reference/pointers.md) — unsafe C# pointers, `fixed`, `stackalloc` and `sizeof` as bounded pointers of the IR: a region and an offset, their traps, what the C# frontend imports or refuses and how each profile writes them.
- [Overlays and bit casts](reference/overlays.md) — `BitCast`, C-style overlay unions and checked pointer reinterpretation: the bits each keeps, the byte order of a union read, the traps, what `aliasing(strict-c)` refuses and what every backend does.
- [Packed bit fields](reference/packed-bit-fields.md) — records of bit fields in storage units of one unsigned type: the two bit orders, sign extension, the fit rules of a store, the C layout rule held against gcc, and what every backend does.
- [Streams](reference/streams.md) — `stream<T, caps>`: a sequential source or sink whose type states whether it reads, writes, seeks and knows its length, short reads that are not the end of the data, the capability rules PLY0170 and PLY0171, and the memory and chunked models of the interpreter.
- [References to storage](reference/storage-references.md) — `ref`, `out`, `in` and reference locals as second-class references of the IR: the binding and its checks, what the verifier refuses, the place form and the accessor box, and what each backend does with them.
- [Foreign calls](reference/foreign-calls.md) — P/Invoke `[DllImport]` and `[LibraryImport]` as foreign functions of the IR: the marshalling of every parameter, the form each C# profile writes, and JavaScript's call through a `--bind` binding module with its value contract.
- [String operations](reference/string-operations.md) — strings of UTF-16 code units: every operation with its ordinal meaning, the two white-space sets, what each frontend imports or refuses and how each profile writes it.
- [Encoded strings](reference/encoded-strings.md) — `string<enc>`: strings of ASCII, Latin-1, UTF-8 and UTF-16 code units whose every index and length names its unit, validation and U+FFFD replacement by maximal subparts, and the Rust, Python and C# twins they are held against.
- [Numbers to text and back](reference/number-text.md) — the conversions between numbers, truth values and text by the rules of .NET and of ECMA-262, each an operation of its own: what each frontend imports or refuses and how each profile writes it.
- [XML](reference/xml.md) — a text parsed into a tree of DOM nodes that never changes and the reads of it: the parse rules pinned against the JDK's parser, the known differences, what the Kotlin frontend imports or refuses and how the C# backend writes it.
- [Enums](reference/enums.md) — C# enums and JavaScript frozen objects of named numbers as named integer types, with .NET's rules for the text, the parse and the order of the names: what each frontend imports or refuses and how each profile writes it.
- [Grammars and generated parsers](architecture/GRAMMARS.md) — the pegen format with hooks, guards and overlays, the runtime `Polypiler.Core.Syntax`, and the build step that generates the parsers.
- [C# frontend](architecture/CSHARP-FRONTEND.md) — Roslyn binding, the host-class import boundary, typed lowering, semantic caveats and refusals.
- [C# backend](architecture/CSHARP-BACKEND.md) — nine framework profiles, capability rows, target syntax, runtime contracts and verification.
- [JavaScript frontend](architecture/JAVASCRIPT-FRONTEND.md) — Acornima parsing, value-flow typing, module selection and the import caveats.
- [JavaScript backend](architecture/JAVASCRIPT-BACKEND.md) — ECMAScript levels and packaging, exact-width numbers, older-profile fallbacks and verification.
- [PowerBASIC frontend](architecture/POWERBASIC-FRONTEND.md) — PowerBASIC 3.5 DOS programs parsed by a parser generated from `powerbasic.pgram`: types and wrapping, records as fields, scopes, the state machine of jumps, arrays, DATA and PRINT as PB-Compiler's runtime prints
- [Python frontend](architecture/PYTHON-FRONTEND.md) — Python 3 parsed by CPython's `ast` module: the subset imported, how a value gets its static type, `int` exact within 64 bits, and the diagnostics.
- [Python backend](architecture/PYTHON-BACKEND.md) — profile-specific syntax, fixed-width numeric contracts, helpers and verification under CPython.
- [Rust frontend](architecture/RUST-FRONTEND.md) — parsing, typing, borrowing, overflow modes and the supported crate subset.
- [Rust backend](architecture/RUST-BACKEND.md) — Cargo output, editions/MSRV, value representation, traps and verification.
- [Classic Visual Basic frontend](architecture/VISUALBASIC-FRONTEND.md) — VB6 / VBA standard modules parsed by a parser generated from the grammar of [MS-VBAL]: 16-bit `Integer`, traps by error number, lower bounds of arrays and the `On Error` forms.
- [VBScript frontend](architecture/VBSCRIPT-FRONTEND.md) — VBScript 5.8 parsed by a parser generated from an overlay of the classic Visual Basic grammar, every error of a script reported.
- [VBScript backend](architecture/VBSCRIPT-BACKEND.md) — where VBScript's semantics differ from the IR's: an array two holders share, copied only where no run can tell, refused otherwise.
- [Classic Visual Basic backend](architecture/VISUALBASIC-BACKEND.md) — the four dialect profiles, exact 32-bit helpers, `On Error GoTo` for try/catch and verification on LibreOffice Basic.
- [Kotlin frontend](architecture/KOTLIN-FRONTEND.md) — Kotlin/JVM parsed by Polypiler's own parser, Kotlin's numeric semantics in the IR, the imported subset and its refusals.
- [Kotlin backend](architecture/KOTLIN-BACKEND.md) — language versions and JVM targets, the lowering table, the helpers, refusals and verification under `kotlinc`.
- [Benchmarks](benchmarks/README.md) — how to add a benchmark, run it, read its result and compare two result sets against the budgets.
- [Audit of the PB-Compiler LLVM emitter](llvm/pb-emitter-audit.md) — what PB-Compiler's `--emit-llvm` writes at the pinned commit, what LLVM 23.1.3 accepts of it, and the gaps against PRD §26.3.
- [Licence of emitted code](../LICENSE-OUTPUT.md) — the helpers and portable implementations a translation copies into its output are MIT, so a translated program keeps the licence of its source; the compiler stays LGPL-3.0-or-later.
- [Supported languages and formats](support) — one file each: dialects, what is read and written, and the supported subset; the README tables are generated from them by `polypiler-tooling report support-matrix`, its status from the [capability report](capabilities.md) and the [corpus reports](corpus).
- [Error catalogue](errors/README.md) — every diagnostic code with its severity, exit code, cause and what to do, generated from `spec/diagnostics.yaml` by `polypiler-tooling report errors`.
- [Capability report](capabilities.md) — every source profile against every target profile at the state its gate records prove, `planned` without evidence, generated from `spec/` and `artifacts/gates` by `polypiler-tooling report capabilities` ([JSON](capabilities.json)). A corpus run counts as well: `corpus csharp` and `cipher kat` with `--gates <dir>` write a record per pair for the commit they ran at (`--commit`, or `GITHUB_SHA`), the pair is at the highest state an entry reached, and how many entries pass and how many were refused stands beside it; a run of another commit is `PLY0058`.
- [Capability matrix](capabilities/index.html) — the capability report as a grid of source against target languages with the profile pairs and evidence behind each cell, generated by `polypiler-tooling report capability-matrix` and checked in CI.
- Compatibility dashboard — per language pair and CI leg of the corpus layer, the gate state the leg's records of one commit prove, with the toolchain versions it ran; built by `polypiler-tooling report dashboard` from the legs' `run.json` and gate records, the corpus runs of a leg in a column `<leg>-corpus` with their counts, ([schema](../spec/schemas/dashboard.schema.json)) and uploaded by the nightly as the artefact `compatibility-dashboard`.
- [Cross-backend translation showcase](translation-showcase.md) — live C# high-level construct translations across every supported backend (with assembler-like disassembly for binary MSIL and JVM targets), generated from `docs/showcase/` by `polypiler-tooling report showcase`.
- [x86 executable examples](showcase/native-executables.md) — DOS loader traces, C# to C++ with native ELF and PE linking, and executable inspection.
- [Vectorization strategies](architecture/VECTORIZATION.md) — how a target profile states its vector forms and costs (`spec.simd`, the `simd` and `swar` keys of `cost.yaml`, the data paths `scalar`, `swar-<bits>` and `simd-<width>`), the six strategies native SIMD, `Vector<T>`, WebAssembly SIMD, SWAR, retro unrolling and tables, and scalar, the five legality conditions of each, and the hand-off between O0020, O0400–O0410, O0074, O0019 and O0021.
- [Parallel and heterogeneous execution](architecture/PARALLELIZATION.md) — the six conditions a parallelizing or placing pass must meet: independence proven or guarded with a sequential fallback, the sequentially first exception, ordered effects kept in order, reductions only where associative at the exact type, the target's memory model, and a CPU fallback for every placed region.
- [Target execution](architecture/TARGET-EXECUTION.md) — the six decisions that place a program on a target, in the order they are taken: integer representation, storage, invocation, exceptions, parallelism and memory access; what each reads of the capability levels, the cost profile and the limits; and MS-DOS 6.22 `COMMAND.COM` described as a virtual architecture with its primitives, storage and limits.
- [Recovery levels](architecture/RECOVERY-LEVELS.md) — the six levels of lifting machine code, what each delivers, may assume and falls back to, and the undefined values `undef`, `poison` and `freeze`.
- [Backends: tree, passes, printer](architecture/BACKENDS.md) — the syntax tree each backend builds of its language, the target passes over it and the printer that writes it; how to add a capability row or a pass.

## Work-item readiness

Use the [canonical issue-writing standard](../ISSUES.md), its
[kind-specific templates](../.github/ISSUE_TEMPLATE/), and the
[hypothetical Ready and Blocked examples](examples/ISSUE-READINESS.md). Ready defines the work;
Done requires the implementation evidence and reviewed merge.

## What to implement first

The PRD's P0/P1/P2 sequence is the executable plan. Begin with a typed/effect-aware IR and actual **JavaScript Cipher → C#** and **PowerBASIC → C#** algorithm translations, not a universal parser or an all-language compatibility runtime. Use pinned upstream fixtures and compile and run generated C# against independent source oracles before claiming a translation works.

## How to change the architecture

- Update the relevant architecture page **and** the normative PRD (or record an explicit design decision) when changing a semantic invariant. Decisions are kept as [architecture decision records](adr/README.md).
- A frontend owns its source-language rules; the shared middle-end owns cross-language optimizations; a backend owns target representation and runtime contracts.
- Optimizations must declare legality conditions and negative tests; target emitters must reject unsupported operations rather than silently approximate them.
- Prefer vertical slices that import, optimize, emit, compile and independently verify one real algorithm.
- Do not edit upstream projects as part of documentation or integration planning. Migration requires separately reviewed, verified changes.

Related: [repository README](../README.md) · [PRD](PRD.md).
