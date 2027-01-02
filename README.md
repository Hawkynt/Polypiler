# Polypiler

[![License](https://img.shields.io/github/license/Hawkynt/Polypiler)](https://github.com/Hawkynt/Polypiler/blob/main/LICENSE)
[![Language](https://img.shields.io/github/languages/top/Hawkynt/Polypiler?color=8957D5)](https://github.com/Hawkynt/Polypiler)

[![CI](https://github.com/Hawkynt/Polypiler/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Hawkynt/Polypiler/actions/workflows/ci.yml)
![Last Commit](https://img.shields.io/github/last-commit/Hawkynt/Polypiler?branch=main)
![Activity](https://img.shields.io/github/commit-activity/m/Hawkynt/Polypiler)

[![Stars](https://img.shields.io/github/stars/Hawkynt/Polypiler?color=FFD700)](https://github.com/Hawkynt/Polypiler/stargazers)
[![Forks](https://img.shields.io/github/forks/Hawkynt/Polypiler?color=008080)](https://github.com/Hawkynt/Polypiler/network/members)
[![Issues](https://img.shields.io/github/issues/Hawkynt/Polypiler)](https://github.com/Hawkynt/Polypiler/issues)
![Code Size](https://img.shields.io/github/languages/code-size/Hawkynt/Polypiler?color=4CAF50)
![Repo Size](https://img.shields.io/github/repo-size/Hawkynt/Polypiler?color=FF9800)

[![Release](https://img.shields.io/github/v/release/Hawkynt/Polypiler)](https://github.com/Hawkynt/Polypiler/releases/latest)
[![Nightly](https://img.shields.io/github/v/release/Hawkynt/Polypiler?include_prereleases&sort=date&filter=nightly-*&label=nightly&color=FF9800)](https://github.com/Hawkynt/Polypiler/releases)
[![Downloads](https://img.shields.io/github/downloads/Hawkynt/Polypiler/total)](https://github.com/Hawkynt/Polypiler/releases)

> **Write or recover an algorithm in one language. Compile it into another. Preserve its semantics. Optimize for the target.** Polypiler is a cross-language optimizing compiler and transpiler that lifts algorithms from source code, bytecode or machine code into one verified intermediate representation and emits readable, tested, target-native implementations — from C#, JavaScript and Rust to PowerBASIC, LLVM IR and MOS 6502.

![Polypiler: write or recover an algorithm in one language, compile it into another](docs/hero.svg)

## 🧭 Vision

**Polypiler** is a planned, cross-language optimizing compiler and algorithm ecosystem. Its goal is to accept algorithm implementations written in supported source languages—or recovered from supported intermediate and machine-code formats—and generate readable, executable, verified implementations for other languages, runtimes, processors and operating environments.

It is designed to do more than translate syntax. Polypiler recognizes the *computation* represented by source code, type patterns, library operations, pointer arithmetic, inline assembly and machine instructions. It can reverse source-specific optimizations, reconstruct higher-level operations, then choose a different implementation suited to the destination.

**Project status: specification and initial implementation planning.** This README describes the intended product, not a finished transpiler. The commands and language combinations below are **planned interfaces and acceptance scenarios**, not claims that they already work. The one exception is a first prototype that translates a small subset of C# and of JavaScript, with or without type annotations, to JavaScript or C#; [Quick start](#-quick-start) shows it and says where it ends. The detailed agent implementation contract is in [PRD.md](docs/PRD.md).

A correct algorithm should not need to be manually rewritten for every programming language and processor. Polypiler aims to make algorithm implementations portable through a common, semantically precise intermediate representation (IR) and a verifier-driven compiler pipeline.

The same engine should eventually support:

- **Source → source:** JavaScript Cipher implementation → C#, PowerBASIC → Rust, Kotlin deinterlacer → Perl.
- **Source → executable:** C# numeric algorithm → DOS x86-16 executable, Rust bit manipulation → MOS 6502 machine code.
- **Binary/bytecode → source:** MSIL → PHP, JVM bytecode → Delphi, x86 → C++, ARM → PowerBASIC, MOS 6502 → C#.
- **IR interchange:** LLVM `.ll` / `.bc` → Polypiler → other languages, and Polypiler → LLVM IR for compatible toolchains.
- **Algorithm distribution:** Import a tested algorithm from the catalogue and generate only its relevant implementation, runtime helpers, tests and dependencies.

Every pair is useful only when the supported language subset, source semantics, target runtime, external dependencies and ABI have been independently verified. Polypiler will report unsupported features instead of fabricating superficially plausible code.

## ✨ Features

All of the following is **planned** — nothing is advertised as working before its verification gate passes.

- **Source → source translation** between C#, JavaScript, Rust, C, C++, Kotlin, Perl, Python, PowerBASIC and more — every language planned as both input and output.
- **Binary and bytecode recovery** — MSIL, JVM, WebAssembly, LLVM IR, tokenized BASIC, x86/x64, ARM and 6502 lifted back to readable source.
- **Native executables** for constrained targets such as 8086 DOS and MOS 6502.
- **Semantic recovery and de-optimization** — popcount, min/max, rotations, bit permutations, unrolled and interleaved loops recognized regardless of how they were written.
- **Proof-driven optimization** — every rewrite backed by range/alias facts, exhaustive small-width tests or SMT bitvector proofs.
- **De-dynamicization** — JavaScript, Python and Perl specialized into typed code with guarded fallbacks.
- **Foreign libraries and ABIs preserved** — native bindings, binary-compatible UDTs and marshalling plans.
- **Rich language features lowered** — generics, classes, closures, exceptions, coroutines and async turned into dispatch tables, state machines and cleanup code for targets that lack them.
- **Verification built in** — generated code is compiled, executed and compared against independent oracles before a pair is called supported.

## 🧩 Support matrix

What works **today**, per direction. A frontend reads the language, a backend writes it; the two advance
separately, and supporting one is no evidence for the other. Every cell is backed by tests that run the
generated code. The tables are generated from [`docs/support`](docs/support) and the profiles the
executable registers; each name links to what is supported in detail.

`✅` full for the declared subset · `⚠️` partial, explained behind the name · `—` not yet (planned).

The state of every source-profile and target-profile pair, as far as gate records prove it, is the
generated [capability report](docs/capabilities.md) ([JSON](docs/capabilities.json)); a pair without
evidence reads `planned` there. The [capability matrix](docs/capabilities/index.html) shows the same
report as a grid of source against target languages, each cell at the highest state of its profile
pairs and linked to them with their evidence. Live cross-backend translations of high-level C# constructs —
including structs, records, classes, statics, inheritance, generics, closures, callbacks,
recursion, overloading, collections, iterators, LINQ, exceptions, async tasks, stdio, spans/pointers
and native interop across all supported text and disassembled binary backends — are generated in the
[translation showcase](docs/translation-showcase.md).

### Languages

<!-- support-languages:start -->
| Language | Dialect / version | Frontend | Backend | Profiles (`--profile`) |
| --- | --- | :---: | :---: | --- |
| [C#](docs/support/csharp.md) | Frontend: C# 14, .NET 10. Backend, by `--profile`: `net2.0` (C# 2), `net3.5` (C# 3), `net4.6` (C# 6), `net4.8` and `netstandard2.0` (C# 7.3), `netstandard2.1` and `netcoreapp3.1` (C# 8), `net8.0` (C# 12), `net10.0` (C# 14, the default); the test profile `narrow8`, .NET 10 with integer arithmetic on bytes only, whose integers of 32 and 64 bits are 8-bit limbs of the runtime library ([O0075](docs/optimizations/O0075-wide-integer-legalization.md#narrow-limbs)) | ⚠️ | ⚠️ | `net2.0` … `net10.0` (9) |
| [JavaScript](docs/support/javascript.md) | Frontend: ES2022 scripts and modules. Backend: ES5, ES2015, ES2017, ES2020, ES2022 as ES module, CommonJS module or script; Node | ⚠️ | ⚠️ | `es5` … `es2022` (5) |
| [PowerBASIC](docs/support/powerbasic.md) | DOS 3.5 (`pb35`), `pb36` | ⚠️ | ⚠️ | `powerbasic/pb35`, `powerbasic/pb36` |
| [C](docs/support/c.md) | C11 / C17 / C23 | ⚠️ | — |  |
| [C++](docs/support/cpp.md) | C++17 / C++20 / C++23 (`--profile cpp/cpp17\|cpp/cpp20\|cpp/cpp23`, `--namespace`) | ⚠️ | ⚠️ | `cpp/cpp17`, `cpp/cpp20`, `cpp/cpp23` |
| [Rust](docs/support/rust.md) | Frontend: 2024 edition; the overflow mode of `--overflow-checks panic` (debug) or `wrap` (release), else the `overflow-checks` of the Cargo profile (`--cargo-profile`, default `dev`) in the `Cargo.toml` above the source, else panic. Backend, by `--profile`: `rust2018` (Rust 1.31), `rust2021` (Rust 1.56), `rust2024` (Rust 1.85, the default); `--rust-version` raises the MSRV; `--trap-policy panic` (default) or `result`; `--allow-unsafe` admits the one unsafe lowering | ⚠️ | ⚠️ | `rust2018`, `rust2021`, `rust2024` |
| [Kotlin](docs/support/kotlin.md) | Frontend: Kotlin/JVM, parsed by a parser generated from the specification's grammar (`kotlin.pgram`, [ADR 1000](docs/adr/1000-grammar-described-frontends.md), #1643; oracle: pinned `kotlinc` 2.4.21). Backend, by `--profile`: `kotlin2.0` to `kotlin2.4` (the default), each optionally `-jvm11`, `-jvm17` or `-jvm21` (else JVM 1.8) | ⚠️ | ⚠️ | `kotlin2.0` … `kotlin2.4-jvm21` (20) |
| [Perl](docs/support/perl.md) | Perl 5.6, 5.8 and modern Perl 5 (64-bit integers; `--profile perl/5.6\|perl/5.8\|perl/5`, `--byte-storage array\|string`, `--object-model blessed\|moose\|inside-out`) | ⚠️ | ⚠️ | `perl/5.6`, `perl/5.8`, `perl/5` |
| [Windows Batch](docs/support/batch-windows.md) | `cmd`, native Windows command extensions | ⚠️ | ⚠️ | `cmd` |
| [MS-DOS Batch](docs/support/batch-dos.md) | `dos622`, COMMAND.COM 6.22 | ⚠️ | ⚠️ | `dos622` |
| [Python](docs/support/python.md) | Frontend: Python 3.8 to 3.14 by `--python-version` (default 3.14), tokenized, parsed and compile-checked by the frontend itself as CPython does - no Python installed. Backend, by `--profile`: `py3.8` to `py3.14` (the default) | ⚠️ | ⚠️ | `py3.8` … `py3.14` (7) |
| [TypeScript](docs/support/typescript.md) | current | — | — |  |
| [Java](docs/support/java.md) | JDK 17 / 21 | — | — |  |
| [Go](docs/support/go.md) | Frontend: Go 1 up to 1.27 (a `//go:build` line sets a file's version), parsed and type-checked by the frontend's own scanner, parser (generated from the specification's grammar) and type checker - no Go installed; go/parser and go/types are only the oracle of the Go layer. Backend, by `--profile`: `go1.18` to `go1.27` (`go/1`, the default), `--go-module <path>` | ⚠️ | ⚠️ | `go1.18` … `go1.27` (6) |
| [Delphi / Object Pascal](docs/support/delphi-object-pascal.md) | Free Pascal in Delphi mode | — | — |  |
| [FreeBASIC](docs/support/freebasic.md) | `-lang fb`, `-lang qb` | — | — |  |
| [PHP](docs/support/php.md) | 8.x | — | — |  |
| [Ruby](docs/support/ruby.md) | 3.x | — | — |  |
| [Visual Basic .NET](docs/support/visualbasic-net.md) | Frontend: a `.vb` file, Visual Basic 9 to 16.9 by `--vb-langversion` (default 16.9), integer checks on or removed by `--vb-removeintchecks`, parsed and bound in process by Roslyn (`Microsoft.CodeAnalysis.VisualBasic`). Backend, by `--profile`: `vbnet/vb9` to `vbnet/vb16.9`, each for .NET 10 or for the framework after a slash (`vbnet/vb15.5/net4.8`, the nine frameworks of the C# backend); a `.vb` file of one `Module` and the `.vbproj` that compiles it with `Option Strict On` and `RemoveIntegerChecks`, or with integer checks on by `--vb-integer-checks` | ⚠️ | ⚠️ | `vbnet/vb9` … `vbnet/vb16.9` (10) |
| [Visual Basic (VB6 / VBA)](docs/support/visualbasic-classic.md) | `visualbasic/vb6`, `vba6`, `vba7`, `vba7-64` (64-bit host, `LongLong`); standard modules (`.bas`) | ⚠️ | ⚠️ | `visualbasic/vb6`, `visualbasic/vba6`, `visualbasic/vba7`, `visualbasic/vba7-64` |
| [VBA](docs/support/vba.md) | Office VBA 7 | — | — |  |
| [VBScript](docs/support/vbscript.md) | VBScript 5.8 (Windows Script Host; `--profile vbscript/5.8`, `--vbscript-contract`) | ⚠️ | ⚠️ | `vbscript/5.8` |
| [Commodore BASIC](docs/support/commodore-basic.md) | V2 (C64); VIC-20 and C128 as profiles | — | — |  |
<!-- support-languages:end -->

### Bytecode, intermediate and machine-code formats

For these, the frontend *lifts* (decodes and recovers semantics) and the backend *emits* (encodes).

<!-- support-formats:start -->
| Format / instruction set | Dialect / variant | Lift | Emit | Profiles (`--profile`) |
| --- | --- | :---: | :---: | --- |
| [.NET MSIL](docs/support/msil.md) | ECMA-335 assemblies (`--profile msil/net10\|msil/net8`, `--output-type library\|exe`) | ⚠️ | ⚠️ | `msil/net10`, `msil/net8` |
| [JVM bytecode](docs/support/jvm.md) | JVMS class files (major 50+) and JAR archives (`--profile jvm/21\|jvm/17\|jvm/8`, `--package-format jar\|class`) | ⚠️ | ⚠️ | `jvm/21`, `jvm/17`, `jvm/8` |
| [ELF](docs/support/elf.md) | ELF32 and ELF64 for i386, x86-64, ARM and AArch64; `linux-i386\|linux-x86_64` for emission | ⚠️ | ⚠️ | `linux-i386`, `linux-x86_64` |
| [PE / COFF](docs/support/pe-coff.md) | PE32 and PE32+ for x86, x86-64, ARM and AArch64. COFF objects for x86 and x86-64. | — | — |  |
| [WebAssembly](docs/support/webassembly.md) | core specification, binary modules | — | — |  |
| [LLVM IR](docs/support/llvm-ir.md) | `.ll` text, `.bc` bitcode | — | — |  |
| [GCC GIMPLE / GENERIC](docs/support/gcc-gimple-generic.md) | GCC's own intermediate language, per GCC version | — | — |  |
| [MOS 6502](docs/support/mos-6502.md) | NMOS; 65C02 and 65C816 as variants | ⚠️ | ⚠️ |  |
| [Zilog Z80 / Intel 8080](docs/support/zilog-z80-intel-8080.md) | Z80 (NMOS, documented instruction set); Intel 8080 not yet | ⚠️ | — |  |
| [8086 / x86-16](docs/support/8086-x86-16.md) | real mode, DOS `MZ` and `COM` | ⚠️ | ⚠️ |  |
| [x86 (32-bit) / x64](docs/support/x86-32-bit-x64.md) | 32-bit protected mode (`protected32`); extensions in the table below | ⚠️ | — |  |
| [x86 assembler text](docs/support/x86-assembler-text.md) | NASM syntax with Intel operands: `.asm` sources and `nasm -l` listings | ⚠️ | — |  |
| [ARM32 / Thumb](docs/support/arm32-thumb.md) | ARMv7-A ARM state (A32), little-endian, AAPCS | ⚠️ | — |  |
| [AArch64](docs/support/aarch64.md) | A64 (ARMv8.0-A, little-endian), AAPCS64 | ⚠️ | — |  |
| [Commodore BASIC tokenized](docs/support/commodore-basic-tokenized.md) | C64 PRG; VIC-20, C128 | — | — |  |
| [GW-BASIC tokenized](docs/support/gw-basic-tokenized.md) |  | — | — |  |
| [Microsoft BASIC p-code](docs/support/microsoft-basic-p-code.md) | per dialect, after an inventory | — | — |  |
<!-- support-formats:end -->

No instruction set is lifted or emitted yet. The machine level they build on exists: [MachineIR](docs/architecture/MACHINE-IR.md) with machine profiles (`test-m32`, `test-m64`, `mos6502`), sub-registers, flags, traps and memory regions, its verifier and interpreter, observable-state traces with machine vector files, and the binary image model with its manifest.

### Instruction-set extensions

A CPU family is not one instruction set. Each extension is lifted and emitted separately, and a target
profile names exactly the ones it may use; an instruction of an extension that is not lifted yet is
preserved as an opaque operation, never dropped.

| Family | Extension | Lift | Emit | Notes |
| --- | --- | :---: | :---: | --- |
| x86 / x64 | x87 FPU | — | — | 80-bit extended precision, stack registers |
| x86 / x64 | MMX | — | — | 64-bit integer vectors |
| x86 / x64 | SSE, SSE2 | — | — | 128-bit float and integer vectors; scalar float arithmetic on x64 |
| x86 / x64 | SSE3, SSSE3, SSE4.1, SSE4.2 | — | — | horizontal operations, byte shuffle, blends, string compares, CRC32 |
| x86 / x64 | AES-NI, PCLMULQDQ, SHA | — | — | cipher rounds, carry-less multiply, hash rounds |
| x86 / x64 | AVX, AVX2, FMA3, F16C | — | — | 256-bit vectors, fused multiply-add, half-float conversion |
| x86 / x64 | AVX-512 (F, BW, DQ, VL, VBMI, VNNI) | — | — | 512-bit vectors, mask registers |
| x86 / x64 | BMI1, BMI2, POPCNT, LZCNT, MOVBE, ADX | — | — | bit manipulation, PEXT/PDEP, multi-precision carry chains. `X86Decoder` decodes BMI1, BMI2, POPCNT, LZCNT and MOVBE in protected32 only under the CPU features the profile declares (`X86Features`, `PLY3705`); without `lzcnt`/`bmi1`, `F3 0F BD`/`F3 0F BC` are `BSR`/`BSF`. ADX is preserved (`PLY3703`). Not lifted yet. |
| ARM32 / AArch64 | NEON (Advanced SIMD), VFP | — | — | 128-bit vectors, floating point |
| AArch64 | Cryptography extensions (AES, SHA, PMULL), CRC32 | — | — | `A64Decoder` decodes CRC32 under the `crc` feature and preserves it (`PLY3852`); not lifted yet. |
| AArch64 | SVE, SVE2 | — | — | scalable vectors |

Every language and format above is planned in **both** directions. LLVM integration broadens access to
LLVM-based source frontends such as Clang; it **does not** automatically expose every GCC language
frontend. GCC GENERIC/GIMPLE requires a separate verified adapter.

## 📦 Installation

There is no stable release yet. Dated nightly prereleases carry self-contained `polypiler` binaries for Windows (`Polypiler-win-x64.zip`) and Linux (`Polypiler-linux-x64.tar.gz`) on the [releases page](https://github.com/Hawkynt/Polypiler/releases). Polypiler is not published on NuGet. To build from source (see [🛠️ Building](#️-building)), the only requirement is the .NET 10 SDK.

## 🚀 Quick start

One public command name is planned: `polypiler`. Today it has five working commands: the `translate` prototype below, [`check`](docs/cli/check.md) (which functions of a folder or project translate, and what blocks the others), [`verify`](#verify-a-generated-directory), [`capabilities`](#see-what-is-supported) and `targets` (the target backends and their dialect profiles as JSON); `polypiler help exit-codes` prints [the exit-code table](docs/cli/exit-codes.md). Every other example in this section establishes the product interface and **will not run until the corresponding features have been implemented and verified.**

### Run the prototype: a small C# algorithm to a JavaScript module

```bash
# Works today, from a checkout with the .NET 10 SDK
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/Adler32.cs \
  --from csharp --to javascript --output ./generated

# The generated module runs as it is; this prints 300286872, the published Adler-32 of "Wikipedia"
node --input-type=module -e "import { Compute } from './generated/Adler32.mjs'; console.log(Compute(new TextEncoder().encode('Wikipedia')))"

# The same algorithm for an old engine: ./generated/Adler32.js, an ES5 script that declares the global Checksums
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/Adler32.cs \
  --from csharp --to javascript --profile es5 --module iife --global Checksums --output ./generated

# The same subset written back out as C# (prototype subset): ./generated/Adler32.cs, here in a namespace
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/Adler32.cs \
  --from csharp --to csharp --namespace Demo.Checksums --output ./generated

# The same again for an old framework: C# 7.3 that compiles for .NET Framework 4.8
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/wide/Library.cs \
  --from csharp --to csharp --profile net4.8 --output ./generated

# A folder: every .cs file in it, at any depth, becomes one Go package
dotnet run --project Polypiler.Cli -c Release -- translate path/to/folder \
  --from csharp --to go --implicit-usings --exclude Tests --output ./generated

# One class of a C# project, with what it needs of the project and of those it references
dotnet run --project Polypiler.Cli -c Release -- translate path/to/Project.csproj \
  --from csharp --to go --entry MyCompressor --output ./generated
```

This is a walking skeleton, not the product: one thin path from source to generated code, with the first recognition rules as its only optimization and without `--verify`. The [fact facade](docs/architecture/IR.md#the-fact-facade-what-exists) with its constant, range and pointer-provenance analyses and the per-target cost model exist as libraries that no pass consults yet.

- **Input:** one C# file, or several files and folders, or a `.csproj`, that become one module ([docs/cli/translate.md](docs/cli/translate.md)), holding one `static class` of `static` methods and constants, and the structs and record structs it uses ([value records](docs/reference/records.md)); or types alone, which make a module named after the first of them, `Rc4Module` ([rules](docs/architecture/CSHARP-FRONTEND.md#parsing-binding-and-the-import-boundary)).
  - **Types:** `sbyte`, `byte`, `short`, `ushort`, `char`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `bool`, and one-dimensional arrays of the numeric ones.
  - **Expressions:** arithmetic, bitwise, shift, comparison and logical operators with the promotions of C# (`uint` with `int` is computed as `long`), `?:`, every cast between numeric types, `checked` and `unchecked`, `++`/`--` as statements and as values, compound assignment to variables and array elements, calls within the class, `is` and `switch` expressions with [constant, relational, `not`, `and` and `or` patterns](docs/architecture/CSHARP-FRONTEND.md#patterns) on scalars.
  - **Statements:** `if`/`else`, `while`, `do … while`, `for`, `foreach` over an array, `switch` on an integer or `char` with constant labels and with [patterns](docs/architecture/CSHARP-FRONTEND.md#patterns), `break`, `continue`, `return`, local `const`.
  - **Constants and tables:** `const` fields, and `static readonly` fields whose initializer is a constant or — for an array — a list of constants (`new uint[] { … }`, `{ … }`, `[ … ]`). A table is read-only: it can be indexed, measured, iterated and copied from.
  - **Arrays:** `new T[n]`, `new T[] { … }`, `Length`, `Array.Copy(source, sourceIndex, target, targetIndex, length)`, `Array.Fill(array, value)`, `Array.Clear(array)`, `Array.Resize(ref array, size)`.
  - **Base library, where the result is exact:** `Math`/`MathF` `Abs`, `Min`, `Max`, `Sign`, `Sqrt`, `Floor`, `Ceiling`, `Truncate`, `Round` (to even, or `MidpointRounding.AwayFromZero`); `BitConverter` `DoubleToInt64Bits`, `Int64BitsToDouble`, `SingleToInt32Bits`, `Int32BitsToSingle` and their unsigned forms; the constants of the numeric types such as `uint.MaxValue`.
  - **Integer and bit operations:** the members of [`CSharpIntegerApi`](docs/reference/integer-operations.md#c-frontend) — every member of `BitOperations` the IR has an operation for (not `Crc32C`); `RotateLeft`, `RotateRight`, `PopCount`, `LeadingZeroCount`, `TrailingZeroCount`, `Log2`, `IsPow2`, `Clamp`, `Min`, `Max`, `Abs`, `Sign`, `DivRem`, `CreateSaturating`, `CreateTruncating`, `CreateChecked` of the integer types; `Math.BigMul`, `Math.Clamp` and `Math.DivRem` (the out argument of a 64-bit `BigMul` and of `DivRem` a local, in a statement); `BinaryPrimitives.ReverseEndianness` and `Read…`/`Write…LittleEndian`/`BigEndian` on a `byte[]`, its `AsSpan(index)` or its `AsSpan(index, size)`; `BitConverter.ToInt16` to `ToUInt64` (little-endian, as on every supported host). `Log2` of a negative signed value and crossed `Clamp` bounds trap with another kind than the exception .NET throws.
- **Output:** `<class>.mjs`, an ES module that exports every `public` method and states above each function what crosses its boundary.
  - Integers of up to 32 bits and floating-point numbers are JavaScript numbers; `long` and `ulong` are `BigInt`s. Arrays are the typed array of their element type, from `Int8Array` to `BigUint64Array` and `Float64Array`.
  - Integers wrap around at their width as in C#, shift counts are masked, and `float` arithmetic is rounded to binary32 after every operation. Conversions from floating point to an integer saturate as .NET 10 does them.
  - What throws in C# throws a `RangeError`: a division by zero, an index outside its array, `MinValue / -1`, and every overflow in a `checked` context.
- **Output for another JavaScript:** `--profile <es5|es2015|es2017|es2020|es2022>` names the language level and `--module <esm|cjs|iife>` the packaging; the file is `<class>.mjs`, `<class>.cjs` or `<class>.js` and states its profile in its second line.
  - **Module formats:** `esm` exports every `public` method, `cjs` assigns them to `exports`, `iife` is a script that declares one global object holding them, named by `--global <name>`. Without `--module` the level decides: `esm` from ES2015 on, `cjs` at ES5, which has no modules — `--profile es5 --module esm` is a usage error.
  - **Below ES2020 there is no `BigInt`:** a `long` or `ulong` is an object `{ hi, lo }` of its upper and lower 32 bits, each an unsigned number, also as a parameter and as a result — the comment above the function says so — and arrays of them are plain arrays. Addition, subtraction, multiplication, division, remainder, shifts, comparisons and conversions are computed on the halves by helpers that never leave the integers a number holds exactly.
  - **At ES5 there is no `let`, `Math.imul`, `Math.clz32`, `Math.fround`, `Math.trunc` or `Math.sign`:** variables are `var`s, renamed where two of one name would otherwise become one variable, and the functions are helpers; `float` arithmetic is rounded to binary32 by arithmetic. Arrays are plain arrays whose stores wrap around as a typed array would; `--typed-arrays` says the engine has typed arrays and `DataView`, and they are used.
  - **One known difference:** without a `DataView` a NaN has no bits a program can read, so `BitConverter.SingleToInt32Bits` and `DoubleToInt64Bits` give every NaN the bits of the quiet NaN `0x7FC00000` and `0x7FF8000000000000`, whatever payload it had.
  - **Native calls** ([foreign calls](docs/reference/foreign-calls.md), [ADR 0007](docs/adr/0007-javascript-native-calls.md)): a `[DllImport]` or `[LibraryImport]` function of the source calls the function of its symbol in the binding that `--bind <library>=<module or global>` names - imported by `esm`, required by `cjs`, read from a global by `iife` - with the value contract of the reference page; the manifest records each as an unverified external. Without a binding the translation is refused with `PLY1152`.
- **Output with `--to csharp`:** `<class>.cs`, one `public static class` with a method per function — `public` where the source was — in the namespace `--namespace` names, or in none. It holds everything the input list names.
  - `--profile` names what the file is written for; the header of the file repeats it. A profile is a target framework and the C# version of that framework's time: `net2.0` (C# 2), `net3.5` (C# 3), `net4.6` (C# 6), `net4.8` and `netstandard2.0` (C# 7.3), `netstandard2.1` and `netcoreapp3.1` (C# 8), `net8.0` (C# 12) and `net10.0` (C# 14), which is the default. `--langversion` raises the language version (`--profile net4.8 --langversion 10`); it cannot lower it.
  - The file uses what its profile has and nothing else. An API the framework lacks is replaced — `MathF.Sqrt(x)` by `(float)Math.Sqrt(x)`, which has the same bits, a rotate or a population count by a private helper that the class gets only when it calls it — and the language is written in the forms of its version: a file-scoped namespace from C# 10 on and a block before, `=>` bodies from C# 6, `var` from C# 3, `>>>` from C# 11, the discard from C# 7. The generated code depends on no package in any profile, and a public method has the same name in every profile.
  - Variables keep their names. A local named like a parameter or like a local of an enclosing or enclosed block, which JavaScript and the IR allow and C# does not (CS0136), becomes `<name>_<k>` with the smallest free `k`; of two such locals the later one is renamed.
  - Every call returns the same in every profile. That includes what an older framework's own library would do differently: `Math.Min` and `Math.Max` did not order `-0.0` and `+0.0` before .NET Core 3.0, and a cast from floating point to an integer saturates only from .NET 9 on, so a file for an older profile calls a helper for both.
  - Arithmetic that wraps around stands in an `unchecked` block and what was `checked` in a `checked(…)` expression, so the file computes the same with and without `CheckForOverflowUnderflow`. Every `float` result is cast to `float`, so that it is binary32 wherever the file is compiled.
  - A division by zero, an overflow in a checked context, the one quotient that does not fit and an index outside its array throw `DivideByZeroException`, `OverflowException` and `IndexOutOfRangeException`; `Array.Copy` reports a range outside an array as an `ArgumentException`.
  - Constants come back as `private const` fields, tables as `private static readonly` arrays that no method writes to, a `char` as `char`, and the library operations as the calls of `System.Math`, `MathF`, `BitOperations`, `BitConverter` and `Array` they were, named in full.
  - A `for` with a `continue` comes back as a `for` when its step is one statement and otherwise as a `while` that runs the step before each `continue`; any other `for` and every `foreach` come back as a `while`, and `x += y` as `x = x + y`.
- **Everything else is refused, not approximated:** `decimal`, `Half`, `Int128`, `nint`, multi-dimensional arrays, generic math of floating-point types and `typeof(T)`, events, `goto` backwards, pattern matching beyond type tests, `is null` and patterns on scalars, and `ref`/`out` are reported as `PLY1002` with their position, and nothing is written. So is every library member outside the mapping tables, by its name, and every write to a `static readonly` array. LINQ is not referenced at all, so its use is a compiler error.
- **Optimization:** between the frontend and the backend the pass pipeline runs 26 recognition rules over the IR until nothing changes: rotates (O0100), population counts from loops and from the SWAR sequence (O0101, O0102), zero counts from bit-scanning loops (O0103), bit reversal (O0105), byte swaps (O0106), single-bit test, set, clear and toggle (O0108), sign extension (O0109), parity (O0110), minimum and maximum (O0120), the absolute value that wraps (O0121), sign (O0122), clamp (O0123), multiplication by a constant (O0125), the remainder from the quotient (O0127, where the target's table prefers it) endian loads and stores (O0140, O0141), for JavaScript and C++ a truth value added in a loop in the place of a branch (O0632), for JavaScript and C++ a signed division that leaves no remainder from a product (O0628), for JavaScript and C++ a ring index advanced by a comparison (O0625), for JavaScript, C++ and Python a floating-point image of an integer compared as the integer (O0613), for C#, MSIL, C++ and Rust an exact math function called in single precision (O0615), and for JavaScript divisibility by a constant (O0627) and range tests (O0633) with one comparison. A spelled-out rotate becomes `BitOperations.RotateLeft`, four byte loads `BinaryPrimitives.ReadUInt32LittleEndian`. A rule applies only where its result is exact, traps included; each [page](docs/optimizations/README.md#recognition-and-recovery) says what it matches and what it leaves alone. `--opt none|default` (default `default`) switches the pipeline off or on, `--disable-opt O####[,O####…]` (repeatable) switches single rules off, and `--explain-opt` lists, grouped by rule, every rule application with its number, function, statement and proof and every refusal with its reason code and detail on standard error, and `--remarks <path|->` writes the same as JSON. `--compat semantic|hardware` chooses the [compatibility contract](docs/adr/0014-compatibility-contract.md): `semantic` (the default) keeps what the source language defines, `hardware` also the width of every memory access, so byte loads and stores are not merged and `--explain-opt` names the contract. Every source language defaults to `semantic`, and the manifest records the contract with its floating-point profile. An unknown or malformed number or level is `PLY0003`.
- **`--float strict|accurate`** (default `accurate`, [ADR 0005](docs/adr/0005-floating-point-tolerance.md)): `strict` writes the portable, correctly rounded implementation of every floating-point function with a tolerance, so every target and profile returns the same bits; `accurate` calls the target's own function where its measured error is admitted and names each one with its comparison bound in the header of the file.
- **Manifest ([PRD §10.2](docs/prd/04-roadmap-and-delivery.md#s10-2)):** beside the files, `translate` writes `polypiler.manifest.json`, which [`spec/schemas/manifest.schema.json`](spec/schemas/manifest.schema.json) describes: the compiler and IR version, the command line with its paths relative to the output directory, the SHA-256 of every input and of every file written, the source language, the target profile and runtime, the exported functions with their IR signatures, the intrinsics, the floating-point mode with every native function and bound the header of the file names, every helper the backend emitted with its origin, licence, call sites, size and dependencies, the licence of the output — the input's `SPDX-License-Identifier` header together with the helpers' MIT ([LICENSE-OUTPUT.md](LICENSE-OUTPUT.md)), `NOASSERTION` without a header — the optimizations applied, the caveats of a JavaScript import and the warnings. Its state is `generated`: a manifest reaches `built`, `executed` or `verified` only with the build, run and oracle results recorded in it, and `ManifestValidator` refuses one that claims more (`PLY0054`) or breaks the schema (`PLY0053`). The text is canonical — the same output gives the same bytes, with no timestamp, host name or absolute path.
- **Gate states ([PRD §23.6](docs/prd/06-recovery-acceptance-and-gates.md#s23-6)):** the acceptance tests that run the generated code record how far each fixture got in `artifacts/gates/<from>--<to>--<source-profile>--<target-profile>.json` ([`spec/schemas/gate-record.schema.json`](spec/schemas/gate-record.schema.json)), with the files that show it: C# to JavaScript per JavaScript profile (`node-es2022-esm` …), JavaScript to C# per C# profile. `parsed` needs a translation without an error, `lifted` and `legalized` the frontend's IR as the verifier and the target's check accept it, `emitted` the manifest of the translation, `compiled`, `executed` and `verified` a manifest that records the build, the run and the comparison with the compiled original or `node` on the original; recognition and proof are not recorded, since the rewrites are reported unproven. A pair is the lowest state of its fixtures. `GateStore` re-hashes every file and rejects a record that claims more than its evidence (`PLY0058`); a C# profile whose code an earlier profile runs reaches `compiled` only.
- **Equivalence proofs ([docs/quality/VERIFICATION.md](docs/quality/VERIFICATION.md#equivalence-proofs)):** a rewrite is handed over as a `ProofObligation` - before and after IR in the notation of ADR 0002, inputs, preconditions. `ExhaustiveProver` evaluates every input of up to 24 bits with the IR interpreter (proof class `exhaustive-8bit` for a width-generic obligation); `SmtBitvectorProver` asks Z3 (NuGet `Microsoft.Z3` 4.11.2) at 16, 32 and 64 bits and re-evaluates every model with the interpreter (`smt-bitvector`). A counterexample is `PLY0056`, a too large domain `PLY0057`, a timeout or vacuous preconditions `PLY0055` (the rewrite stays off), floating point, memory and calls `PLY0062`. No rule engine asks them yet.
- **Command line ([ADR 0004](docs/adr/0004-cli-design.md)):** `polypiler [--diagnostics text|json] [--quiet] <command> [arguments] [options]`; `polypiler help <command>` and `<command> --help` print a command's operands and options. Diagnostics go to standard error, as text or, with `--diagnostics json`, one JSON object per line; `--quiet` leaves infos and warnings off. A command line the grammar refuses is one diagnostic and nothing else: `PLY0002` for an unknown command, `PLY0003` for an unknown option, a missing value or operand, a repeated option or an empty list item, `PLY0011` for two options that exclude each other.
- **Exit codes:** 0 success, 1 a file that cannot be read or written (`PLY0004` for the source, `PLY0005` for the output directory), 2 usage error (`PLY0002`, `PLY0003`, `PLY0011`), 3 unsupported construct (`PLY1002` in the source, `PLY1052` for IR the C# backend cannot write, `PLY1053` for IR that has no form in the chosen C# profile, `PLY1152` for IR that has no form in the chosen JavaScript profile — nothing today), 4 invalid C# (`PLY1000`, or `PLY1003` for a constant expression that overflows, each with the compiler's own message), 70 internal error (`PLY0101` when the float implementations the executable carries precomputed are missing or damaged, `PLY0001` for any exception nothing anticipated, which a stack trace follows on standard error only with `POLYPILER_DEBUG=1`), 130 a run cancelled by the user. The exit code is the one of the first error reported, 70 once `PLY0001` was; in text format a command that ran and reported something ends standard error with `polypiler: <e> error(s), <w> warning(s)`. `polypiler help exit-codes` prints the whole table of [PRD §10.1](docs/cli/exit-codes.md), with the codes no command raises yet.

The pair C# → JavaScript is `executed` on the fixtures in `tests/fixtures/prototype`, `tests/fixtures/prototype/wide`, `tests/fixtures/prototype/bits` and `tests/fixtures/prototype/records`: every call of every fixture has the same outcome in `node`, in the IR interpreter and in the fixture as the C# compiler built it — in every profile and module format, where each generated file is also parsed at the language level it claims. The pair C# → C# is `executed` on the same fixtures, in each of the nine profiles: the generated file compiles in the profile's language version against the reference assemblies of the profile's framework with warnings as errors, and every call has the same outcome in the generated C#, compiled for the running runtime with and without overflow checking, in the interpreter and in the fixture itself. The files are run on .NET 10 only — what the runtime of an older framework does with them is not measured. Neither pair is `verified`.

### Run the prototype: JavaScript to C# or JavaScript

```bash
# Works today: two functions of Cipher's OpCodes.js, pinned in this repository, become ./generated/OpCodes.cs
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/js/OpCodes.js \
  --from javascript --to csharp --export RotL32,RotR32 --namespace Cipher --output ./generated

# JavaScript without a single annotation goes through the same IR and comes out as a module again; this prints 300286872
dotnet run --project Polypiler.Cli -c Release -- translate tests/fixtures/prototype/js/untyped/adler32.mjs \
  --from javascript --to javascript --output ./generated --explain-types
node --input-type=module -e "import { compute } from './generated/adler32.mjs'; console.log(compute(new TextEncoder().encode('Wikipedia')))"
```

`--explain-types` prints why every parameter, local and result has its type — the first expression that decided it, with line and column. For `compute`:

```text
tests/fixtures/prototype/js/untyped/adler32.mjs: type compute: parameter data: u8[] from 'new Uint8Array([87, 105, 107, 105, 112, 101, 100, 105, 97])' at (17,18)
tests/fixtures/prototype/js/untyped/adler32.mjs: type compute: local a: u32 from '((a + data[i]) % 65521) >>> 0' at (9,9)
tests/fixtures/prototype/js/untyped/adler32.mjs: type compute: local b: u32 from '((b + a) % 65521) >>> 0' at (10,9)
tests/fixtures/prototype/js/untyped/adler32.mjs: type compute: local i: f64 from 'i++' at (8,36)
tests/fixtures/prototype/js/untyped/adler32.mjs: type compute: result: u32 from '((b << 16) | a) >>> 0' at (12,10)
```

JavaScript has no static types. This importer models what JavaScript itself does — a number is a double — and makes an integer of a value only where the program proves it is one. It never guesses from a name, from a literal alone or from typical usage.

- **Which functions:** `function` declarations, `export function`, the declarations directly inside the one immediately invoked function that wraps the file (helpers nothing outside can call), and the function-valued properties of an object literal that stands in either place, also of a literal inside it (`O.Bits.low(x)`). `--export <name>[,<name>...]` imports the named functions and what they call; without it every function of the file must import. Only the functions are read — what a file does while it loads is not — and the constants around them: a `const` of a number, or of a list of numbers or a typed array of listed numbers that the file only ever reads an element or the length of.
- **A number is a double:** `+ - * / %` are double arithmetic with NaN, both zeros and the infinities; `| & ^ ~ << >>` work on `ToInt32` of their operands and `>>>` on `ToUint32`, exact also beyond 2^53; a number as a condition is false for a zero and a NaN; `Math.imul`, `clz32`, `fround`, `trunc`, `floor`, `ceil`, `round` (half up), `abs`, `sign`, `min`, `max` and `sqrt` mean what they mean in JavaScript. `==` and `!=` are accepted between two values of one kind, where they are `===` and `!==`.
- **Integers where the program proves them:** a local, a parameter of a function nothing outside can call, or a result is an `int32` or `uint32` when every value that reaches it comes from a bitwise operator, `>>> 0`, `Math.imul`, `Math.clz32`, an element of a typed array, a `length`, an integer literal in range, a variable already so typed, or `+`/`-` of such values directly under a coercion — `(a + b) | 0` is the wrapping addition, because the exact sum of 32-bit integers is a double. `(a * b) | 0` stays a double multiplication followed by the conversion: its exact value can exceed 2^53. A mask (`& 0xFF`, `& 0xFFFF`) or a small typed array proves an 8- or 16-bit integer. A place that integers and other numbers reach is a double; `i++` is `i + 1` in doubles, so a loop counter is one.
- **Parameters:** JSDoc states a contract — `@param {type} name` with `int8`, `uint8`, `int16`, `uint16`, `int32`, `uint32`, `int64`, `uint64`, `number`/`float64`, `float32`, `boolean`, `type[]` or the name of a typed array — and a call inside the file that passes something else is refused. Without JSDoc a parameter of an exported function is a double, unless the function reads it under `ToInt32`/`ToUint32` only or re-assigns it coerced before anything else (`x = x | 0`): then it is that integer. A parameter used as an array - indexed, its `length` read, a callback method or `push`, `pop`, `shift`, `unshift` or `splice` called on it (#2934) - needs JSDoc, or a call in the same file that shows which array it is. `@returns` is taken where it holds every value the function returns.
- **64-bit integers:** a `BigInt` the program bounds is a 64-bit integer — a literal, `BigInt.asUintN(64, …)` and `BigInt.asIntN(64, …)` with `+ - * & | ^ ~`, `<<`, `>>`, `/` and `%` directly inside, `BigInt(x)` of a proven integer, `BigUint64Array`/`BigInt64Array`, JSDoc `uint64`/`int64`.
- **BigInts of any magnitude:** one nothing bounds - JSDoc `{BigInt}`, an operator outside the wrappers, a literal past 64 bits - is the IR's arbitrary-precision `bigint` (#2383), with every operator but `**` and `>>>`, `++`/`--`, comparisons, `BigInt(x)` of a double (a fraction is the `RangeError` node throws), `Number(b)`, arrays of them (`bigint[]`) and `slice()` of one; a BigInt where JSDoc states `int64`/`uint64` traps outside the type (`js-stated-integer`); a BigInt mixed with a Number is `PLY1102`.
- **Statements and arrays:** `if`, `while`, `do … while`, `for`, `switch` on an integer whose sections end in `break`, `return` or `continue`, `break`, `continue`, compound assignment and `++`/`--` on variables and array elements, `let x;` when an assignment precedes every read. Every typed array, array literals of numbers and `new Array(n)` of a proven integer `n` filled by indexed stores, typed by what is stored in them.
- **Everything else is refused, not approximated,** each with its position, one diagnostic per refused function, and nothing is written: strings, objects, classes, `this`, closures, generators, exceptions, growable arrays (`push`, `pop`), a `switch` section that falls through, a `var` used outside its block and a JSDoc contract a call does not keep are `PLY1102`; a JSDoc type the importer does not know and an array parameter nothing gives a type are `PLY1101`; a `BigInt` that nothing bounds is `PLY1103`; a place that numbers, truth values, strings, `null` and `undefined` reach together is a variant whose operators, `ToNumber`, `ToString` and truthiness are those of ECMA-262, computed by JavaScript's semantics table and narrowed by the shared de-dynamicization (#1593), and so is an operator on values of kinds no typed operator takes, such as `true + 1`; a variable that holds values of two kinds no variant holds (a number and an array, say) is `PLY1105`; a variable that may be read before it is assigned is `PLY1106`.
- **Known differences are announced:** where the imported code cannot behave like the original, the command says so in a note. `js-oob-read`: at an index that is not the integer of an element JavaScript reads `undefined` and lets an `Array` grow; where that value is returned or computed with before a coercion the imported code traps, and takes an index that is a double without its fraction. A read directly under `ToInt32`, `ToUint32` or `ToNumber` is 0 or a NaN outside the array and a store into a typed array is made only inside it, as in JavaScript, and an index the program proves inside needs no note. `js-div-zero`: a remainder of non-negative integers that is no operand of a coercion, a `BigInt` division and a quotient whose dividend has an effect trap on a zero divisor; `(a / b) | 0` and `(a % b) >>> 0` of two integers are 0 there, as in JavaScript ([import differences](docs/reference/import-differences.md)). `js-param-integer-inferred` and `js-param-array-inferred` name the parameters that got an integer or an array type without JSDoc: JavaScript coerces or takes whatever is passed, the imported function takes that type.
- **Exit codes:** as above, with 3 for `PLY1101` to `PLY1106` (`PLY1104`: `--export` names a function the file does not have) and 4 for a syntax error (`PLY1100`, with the parser's own message).

Of the 155 functions that stand directly in the `OpCodes` object, 103 import today — all 37 that imported while every type had to be stated in JSDoc among them; `tests/fixtures/prototype/js/OpCodes.import.txt` lists every one with the reason it is refused. The pairs JavaScript → JavaScript and JavaScript → C# are `executed` on the fixtures in `tests/fixtures/prototype/js` — `node` running the original is the oracle, a double compared by its bits — not `verified`.

### Verify a generated directory

```bash
# Works today: checks the JavaScript of a generated directory with node, calls its adler32 on every vector and
# compares; prints "tests/fixtures/cli/verify/adler32-js: verified (4 of 4 vectors)" and exits with 0
dotnet run --project Polypiler.Cli -c Release -- verify tests/fixtures/cli/verify/adler32-js \
  --against tests/fixtures/cli/verify/adler32.vectors.json --no-update --evidence ./artifacts/evidence
```

`verify` re-establishes from a directory and its `polypiler.manifest.json` alone whether the output still builds, runs and matches independent vectors ([docs/cli/verify.md](docs/cli/verify.md)): it recomputes the hash of every listed output (an edited file is `PLY0054` and nothing runs), reads a vector file of the oracle framework (`--against`, or the one the manifest recorded), checks every JavaScript source with `node --check`, calls the function the vector file exports once per vector in the sandbox and compares the outputs under the file's exactness policy. Each vector is a `pass` or `FAIL expected <e> actual <a>` line. The manifest's build, execution and verification are then rewritten to what this run found — a `verified` manifest that now fails goes back to `executed` — unless `--no-update` is given; `--evidence <directory>` writes an evidence bundle. `PLY0016` for a directory without a manifest, `PLY0017` for a vector file that is not one, `PLY0063` when no independent oracle is left. Only JavaScript output is run so far.

### See what is supported

```bash
# Works today: the pairs the embedded capability report states with evidence, and a planned row for a pair
# without any; --all lists every pair, --format json the same as JSON
dotnet run --project Polypiler.Cli -c Release -- capabilities --from csharp --to javascript
```

`capabilities` reads the capability report the executable embeds (`docs/capabilities.json`), or `--report <file>`, and prints the state of each source and target pair with its evidence ([docs/cli/capabilities.md](docs/cli/capabilities.md)); it never computes or upgrades a state. A report that claims a state without evidence is `PLY0061` and prints nothing.

### Translate an existing algorithm

```bash
# A JavaScript checksum from Cipher to a compiled C# library
polypiler translate path/to/Cipher/algorithms/checksum/example.js \
  --from javascript --to csharp --runtime net9.0 \
  --verify --output ./generated/checksum-csharp

# A PowerBASIC numeric kernel to Rust
polypiler translate path/to/example.bas \
  --from powerbasic --dialect pb35 --to rust \
  --verify --output ./generated/example-rust

# A Kotlin CPU deinterlacer to Perl
polypiler translate path/to/Deinterlacer.kt \
  --from kotlin --to perl --profile perl5 \
  --verify --output ./generated/deinterlace-perl
```

### Translate a lower-level representation

```bash
# LLVM bitcode, preserving supported ABI/effect contracts
polypiler translate kernel.bc --from llvm --to csharp \
  --verify --output ./generated/kernel-csharp

# A supported C# algorithm as an 8086 DOS executable
polypiler translate Checksum.cs --from csharp --to x86-16 \
  --os dos --cpu 8086 --verify --output ./generated/checksum-dos

# A 6502 binary routine to C# (machine profile/entry point required)
polypiler recover checksum.bin --from mos6502 --to csharp \
  --cpu mos6502 --entry 0x8000 --verify --output ./generated/checksum-csharp
```

### Inspect and verify optimizations

```bash
polypiler inspect path/to/algorithm.cs --from csharp \
  --show types,ranges,effects,patterns,ir,proofs

polypiler capabilities --from kotlin --to perl --profile perl5

polypiler verify ./generated/checksum-csharp \
  --against ./tests/fixtures/checksum-vectors.json
```

### Generate an existing catalogue algorithm

```bash
polypiler search "Floyd-Steinberg"
polypiler generate color.dithering.floyd-steinberg \
  --to rust --verify --output ./generated/floyd-steinberg
```

`polypiler search` works on the catalogue today ([docs/cli/search.md](docs/cli/search.md)); `generate` and the publishing workflows are later deliverables. A generated package is not automatically published to NuGet, crates.io, npm, CPAN, PyPI or any other registry.

## 📚 Documentation

Before starting work, follow the [issue-writing standard](ISSUES.md) and its
[Ready and Blocked examples](docs/examples/ISSUE-READINESS.md).

Start with the [documentation index](docs/README.md), then follow the [end-to-end compilation flow](docs/architecture/PIPELINE.md), [IR and analysis contracts](docs/architecture/IR.md), [semantic recovery](docs/architecture/SEMANTIC-RECOVERY.md), [foreign interoperability](docs/architecture/INTEROP.md), and [verification gates](docs/quality/VERIFICATION.md). The [full PRD](docs/PRD.md) remains the normative implementation plan; these pages describe the proposed design, not shipped features.

Every diagnostic code Polypiler reports, from `PLY0001` on, has a page in the [error catalogue](docs/errors/README.md): its severity, its exit code and what to do about it. The catalogue is generated from [`spec/diagnostics.yaml`](spec/diagnostics.yaml) by `polypiler-tooling report errors`, and CI refuses a copy that is out of date.

## 🔬 What makes it different

### Recover semantics before optimizing

An algorithm may already contain hand-written bit tricks, custom unrolling, interleaved computations, compiler-generated state machines, or inline assembly. Polypiler aims to recognize operations such as `PopCount`, `Min`, `Max`, multiplication, bit permutation, memory copy, matrix multiplication, loop maps/reductions and deterministic disposal regardless of the particular implementation pattern.

Recognition and instruction selection are separate. For example, the same recovered bit permutation might become PEXT/PDEP on a compatible CPU, masks and shifts on another, or an 8-bit assembly routine on a 6502. A recognized sequence is rewritten only when its equivalence preconditions and effects are proven.

### One optimization middle-end, many frontends and backends

The intended architecture is:

```mermaid
flowchart TB
  Inputs["Source, bytecode or machine code"] --> IR["Frontend and semantic lifting<br/>Typed IR with explicit effects"]
  IR --> Transform["Analyze and recover operations<br/>Prove legal rewrites"]
  Transform --> Target["Legalize target and ABI<br/>Emit source, IR or binary"]
  Target --> Verify["Compile, execute and compare"]
  Oracle["Independent source oracle"] --> Verify
  Verify --> Evidence["Manifest and support evidence"]
```

The IR must preserve source-language arithmetic, conversions, ownership, error handling, runtime identity and observable effects. Native operations and external code are neither discarded nor treated as permanently opaque if their semantics can be recovered.

### Specialize dynamic code into typed code

When an algorithm's actual values and call contracts permit it, Polypiler should recover concrete types from JavaScript, Python and Perl and replace dynamic objects, conversions and boxed collections with typed values, arrays, records, spans or buffers. Speculative fast paths require guards and valid fallbacks; only proven cases can be lowered without runtime checks.

### Support old and new machines

The target profile may describe .NET 9, .NET Framework 2.0-compatible helper code, modern x86/x64, ARM, GPU/NPU runtimes or 8086/6502-class systems. Bounds checks, integer widths, pointers, banked memory, CPU flags, stack behavior and memory-mapped I/O are part of the compilation problem—not implementation details the translator can ignore.

### Preserve foreign libraries and ABIs

Polypiler should generate native target-language bindings for recognized external calls: for example, C declarations using a DLL can become PowerBASIC `DECLARE ... LIB ... ALIAS` declarations for the same compatible Windows DLL.

It must also synthesize binary-compatible target UDTs, byte-backed records, `pack`/`unpack` marshaling, unaligned accessors and ABI bridge code when native target representations have different padding, alignment or calling conventions. A byte-compatible structure is not necessarily callable **by value** under another ABI. Unknown external calls or memory effects are preserved or explicitly diagnosed, never erased.

### Lower rich language features to constrained targets

Generics, classes, abstract classes, interfaces, multiple/diamond inheritance, anonymous types, structural records, enums, closures, overloads, operator overloads, variadic functions, type-switch and pattern-matching expressions, exceptions, `On Error Resume Next`, `using`, RAII, generators, coroutines, async/await and iterators should be represented semantically.

When the target lacks a feature, Polypiler can specialize it away or generate explicit UDTs, dispatch tables, state machines, cleanup control flow and minimal runtime helpers. Observable behavior must be preserved. A real-time DOS or 6502 target may reject capabilities its environment cannot implement within its resource constraints.

## 💡 Prior art and reference corpora

Polypiler is designed to build on, and later gradually replace duplicated compiler functionality in, existing projects. Those projects remain independently usable until verified migration gates pass.

| Project | Candidate contribution |
|---|---|
| [PB-Compiler](https://github.com/Hawkynt/PB-Compiler) | Typed SSA, range/known-bits passes, PowerBASIC semantics, LLVM emission, x86-16 backend and emulation oracles |
| [Cipher](https://github.com/Hawkynt/Hawkynt.github.io/tree/main/Cipher) | JavaScript type-aware frontend, AST/IL pipeline, language emitters, cryptographic algorithms and test vectors |
| [BitPerm](https://github.com/Hawkynt/Hawkynt.github.io/tree/main/BitPerm) | Bit-routing model, heuristic/Dijkstra synthesis, CPU cost profiles and building-block tests |
| [BitBench](https://github.com/Hawkynt/Hawkynt.github.io/tree/main/BitBench) | Bit-width, encoding, numeric and format catalogue |
| [C--FrameworkExtensions](https://github.com/Hawkynt/C--FrameworkExtensions) | Legacy and unusual numeric types, fixed point, Float80/MBF, BCD, Posit, image/color algorithms |
| [Randomizer](https://github.com/Hawkynt/Randomizer) | Deterministic RNG algorithms and independent test vectors |
| [CompressionWorkbench](https://github.com/Hawkynt/CompressionWorkbench) | Bitstream algorithms, compression codecs, tests and corpora |
| [PNGCrushCS](https://github.com/Hawkynt/PNGCrushCS) | Image format implementations and binary processing tests |
| [MediaDroyd](https://github.com/Hawkynt/MediaDroyd) | Kotlin CPU deinterlacing/motion algorithms, shaders and optional native NN integration |

The first Kotlin→Perl showcase targets the actual [MediaDroyd `Deinterlacer.kt`](https://github.com/Hawkynt/MediaDroyd/blob/main/core/player/src/main/kotlin/com/hawkynt/mediadroyd/player/Deinterlacer.kt), not a synthetic substitute. Derivative implementations must respect the file's documented FFmpeg/GStreamer licensing and attribution. NCNN-backed interpolation is initially a provider-backed **Rust adapter**; a pure Rust neural implementation additionally requires model/operator/weight conversion and appropriate licenses.

## 🗺️ Roadmap

The complete product contract, implementation phases, architecture and acceptance tests are in **[PRD.md](docs/PRD.md)**. That document is authoritative for agent work; this README is an overview and planned user experience.

The initial milestone is deliberately narrow: set up a reproducible repository and build an actual CLI that translates a pinned **Cipher JavaScript algorithm → C#** and a **PowerBASIC algorithm → C#**, compiling and executing generated code against independent known-answer vectors. Only expand the advertised language matrix when those gates pass.

At project bootstrap, the agent should:

1. Read `docs/PRD.md` and upstream `AGENTS.md` files, pin sources/toolchains, and inventory licenses and existing tests.
2. Create `Polypiler.slnx`, `.editorconfig`, `AGENTS.md`, versioned specifications, NUnit tests and CI on a feature branch.
3. Implement typed/effect-aware IR, verification, real JavaScript and PowerBASIC imports and C# emission; add runnable acceptance tests and negative diagnostics.
4. Merge only via reviewed, green PRs with linear history. Never push directly to `main`, `master` or `trunk`.

For regular compiler projects, target .NET 10 and current stable C# features; keep framework compatibility backports separate, with .NET Framework 2.0 as their compatibility baseline where applicable. The repository's C# style and testing conventions are specified in the PRD and `AGENTS.md`.

## 📈 Optimizations

Recognizing what code computes and choosing a better form for the target is the middle of the product.
Every optimization, recognition rule and lowering rewrite has an identifier (`O####`), a page with an
example before and after, the conditions under which it applies, the cases in which it must **not**
fire, and a switch to turn it off.

**[The optimization checklist](docs/optimizations/README.md)** lists all of them with their state:
51 of 307 are implemented today, all in the pipeline of `translate` except equality saturation (O0602), which needs a target's cost model that `translate` does not pass yet (#2323); reciprocal division (O0126), divisibility by an inverse (O0627) and exact division (O0628) are accepted on an exact certificate; SWAR population count (O0102), zero-count loops (O0103), de Bruijn bit scans (O0104), bit reversal (O0105), byte swap (O0106), single-bit operations (O0108), parity (O0110), minimum and maximum (O0120), wrapping magnitude (O0121), signum (O0122), shift-add multiplication (O0125), truth values added as numbers (O0632) and range tests (O0633) require SMT equivalence proofs before rewriting. The families from "Loop transformations" on are borrowed from
[PB-Compiler](https://github.com/Hawkynt/PB-Compiler); the
[catalog](docs/optimizations/pb-compiler-catalog.md) maps each of its 424 optimization documents to the
page here that covers it.

| Family | Planned |
| --- | ---: |
| [General passes](docs/optimizations/README.md#general-passes) — folding, propagation, dead code, loops, vectors | 30 |
| [De-dynamicization](docs/optimizations/README.md#de-dynamicization) — typing JavaScript, Python and Perl | 7 |
| [Legalization](docs/optimizations/README.md#legalization) — expressing what a target lacks | 10 |
| [Recognition and recovery](docs/optimizations/README.md#recognition-and-recovery) — rotates, popcounts, CRCs, de-unrolling | 57 |
| [Bit permutations](docs/optimizations/README.md#bit-permutations) | 10 |
| [Language-construct lowering and recovery](docs/optimizations/README.md#language-construct-lowering-and-recovery) — generics, classes, exceptions, coroutines | 30 |
| [Interop and layouts](docs/optimizations/README.md#interop-and-layouts) | 2 |
| [Loop transformations](docs/optimizations/README.md#loop-transformations) — induction variables, fusion, interchange, versioning | 29 |
| [Memory and data layout](docs/optimizations/README.md#memory-and-data-layout) — store and load motion, structure layout, lookup tables | 23 |
| [Redundancy](docs/optimizations/README.md#redundancy) — reassociation, reciprocal reuse | 5 |
| [Value propagation and arithmetic rewrites](docs/optimizations/README.md#value-propagation-and-arithmetic-rewrites) — path facts, speculation with side exits | 17 |
| [Interprocedural](docs/optimizations/README.md#interprocedural) — constants across calls, cloning, lambda specialisation, call merging, dead functions and globals | 19 |
| [Vectorization refinements](docs/optimizations/README.md#vectorization-refinements) — alignment, tails, alias versioning | 11 |
| [Control-flow shaping and block layout](docs/optimizations/README.md#control-flow-shaping-and-block-layout) — dispatch tables, jump threading, block placement | 20 |
| [Profile-guided](docs/optimizations/README.md#profile-guided) | 9 |
| [Strings](docs/optimizations/README.md#strings) | 13 |
| [Target emission](docs/optimizations/README.md#target-emission) — passes over the backends' syntax trees: helper inlining, unused declarations | 2 |

## 🏗️ Architecture

The planned monorepo contains these **internal components**, all under the Polypiler product name:

| Component | Responsibility |
|---|---|
| `Polypiler.Core` | IR, frontends/backends, type/range analysis, semantic recovery, optimization, legalization |
| `Polypiler.Base` | Portable semantic types, numbers, vectors, buffers, ownership, sequences and tensor operations |
| `Polypiler.Permutation` | BitPerm-derived bit mapping recovery, composition, synthesis and cost selection |
| `Polypiler.Interop` | Native bindings, foreign ABIs, layouts, UDT synthesis and marshalling plans |
| `Polypiler.Catalog` | Algorithm identities, reference vectors, verified target packages, provenance |
| `Polypiler.Adapters` | Optional NCNN and other native compute/runtime integrations |
| `Polypiler.Cli` | Translation, inspection, verification, capability reporting and catalogue commands |

The implementation is initially C# on **.NET 10**, with NUnit-based testing and a language-neutral, versioned IR specification. Older .NET and non-.NET output targets receive generated compatible code rather than depending on the compiler's own runtime.

### Semantic correctness is a release gate

Support states are reported at the granularity of source language/version, source construct, target language/version, target ABI/architecture/runtime and optimization configuration:

| State | Meaning |
|---|---|
| `planned` | Specified, not implemented |
| `experimental` | Prototype exists; full execution/equivalence gate not met |
| `compiled` | Destination compiler accepts the generated output; behavior not yet verified |
| `executed` | Output runs with test inputs; complete conformance not yet established |
| `verified` | Independent source/target oracles and required semantic/effect tests pass |
| `unsupported` / `blocked` | Not implemented or cannot be verified in the configured environment |

For optimizations, a successful pattern match is not a correctness proof. Polypiler will use proof preconditions, range and alias analysis, exhaustive small-width tests, differential testing and SMT bitvector reasoning where applicable. An unknown or timed-out proof must not silently authorize a rewrite.

## ⚠️ Limitations

- Translating an algorithm is not equivalent to translating an entire language runtime, OS, object model or native library.
- Foreign calls, inline assembly, volatile/memory-mapped I/O, arbitrary memory writes, exception semantics, reflection and runtime effects must be preserved or explicitly rejected.
- An ABI-compatible layout needs more than matching field names; padding, alignment, byte order, by-value classification, calling convention and lifetime are part of the contract.
- Some sources, especially neural implementations and model weights, have additional license restrictions. Their presence in an upstream repository does not authorize copying or redistributing them.
- Legacy hardware has concrete resource limits and potentially timing-sensitive behavior. Performance improvements are measured, never assumed.
- The frontends' parsers are generated from their grammars when the project compiles ([ADR 1000](docs/adr/1000-grammar-described-frontends.md)). Their target is the CPU time of the hand-written parsers they replaced; Python is close to it, the shipped executable starts Go's parser as fast as its hand-written one did (1.02–1.03× on ordinary files), while Go's code on long sources (1.26× the instructions) and Perl (1.15×) are not yet there. The measurements and what is left are in the [benchmarks](docs/benchmarks/README.md#the-generators-own-speed-1692).
- Untrusted source code and generated native artifacts must be tested in isolated environments with pinned toolchains and resource limits.
- Imported code, generated derivative works, model weights and native dependencies keep their own licences and require per-source provenance checks; the licences of PB-Compiler, Cipher, BitPerm, MediaDroyd and third-party libraries are not assumed to be interchangeable.
- The helper and runtime code Polypiler emits into generated outputs is MIT ([LICENSE-OUTPUT.md](LICENSE-OUTPUT.md)), while the compiler stays LGPL-3.0-or-later: a translated program keeps the licence of its source. Helpers converted from third-party code keep their own permissive licence; the header of a generated file names the licence of its helpers, and the manifest lists each one with its origin.

## 🛠️ Building

```bash
dotnet build Polypiler.slnx -c Release
dotnet test Polypiler.slnx -c Release   # everything
dotnet test Polypiler.slnx -c Release --filter "TestCategory!=Slow&TestCategory!=EndToEnd&TestCategory!=OsIntegration&TestCategory!=ExternalInterop&TestCategory!=PolyglotInterop&TestCategory!=Performance"   # the fast tier
```

Requires the .NET 10 SDK. [CONTRIBUTING.md](CONTRIBUTING.md) covers the test tiers, CI and releases.

## 🤝 Contributing

Contributions should start with an IR/semantic contract and a positive and negative test case, not just an emitter that produces plausible source. A supported translation requires a real target compiler/runtime, a separately executed reference oracle and documented limitations. The agent-specific workflow, branch rules, coverage targets and PR checklist are in [PRD.md](docs/PRD.md).

## ❤️ Support

If this project saves you time or money, consider supporting its development:

[![GitHub Sponsors](https://img.shields.io/badge/GitHub-Sponsor-EA4AAA?logo=githubsponsors)](https://github.com/sponsors/Hawkynt)
[![PayPal](https://img.shields.io/badge/PayPal-Donate-00457C?logo=paypal)](https://www.paypal.me/hawkynt)

## 📜 License

Licensed under LGPL-3.0-or-later — see [LICENSE](LICENSE).
