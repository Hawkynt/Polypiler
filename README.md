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

A correct algorithm should not have to be rewritten by hand for every language and processor. Polypiler reads it in one language, turns it into a typed intermediate representation with exact semantics, recognizes what it *computes*, and writes it for another language the way that language wants it: a spelled-out rotation becomes the target's own, a byte-by-byte load its native one.

**Project status: early, without a stable release.** Algorithms - checksums, ciphers, codecs, image and audio formats - translate between many languages, and hundreds of them pass their tests in the target language; the [status table](#status) counts them. Whole applications do not. What a source contains beyond the supported subset is refused by name and position, and nothing is written: Polypiler does not guess.

The goal is wider than today: bytecode and machine code back to source, native code for machines as small as an 8086 or a 6502, and a catalogue from which a tested algorithm is generated for any language. The [PRD](docs/PRD.md) is the plan; this README says what works now and marks the rest.

```mermaid
flowchart LR
  Source["Source<br/>C#, JavaScript, Python, …"] --> Frontend["Frontend<br/>types, exact arithmetic"]
  Frontend --> IR["Typed IR"]
  IR --> Optimize["Recognize and rewrite<br/>rotations, byte order, loops"]
  Optimize --> Backend["Backend<br/>legal for the profile"]
  Backend --> Target["Target<br/>source or bytecode, and a manifest"]
  Frontend -. "not supported" .-> Refused["Refused by name,<br/>nothing is written"]
  Backend -. "not supported" .-> Refused
```

## ✨ Features

### What works today

- **Source to source**, for the subset each language's page states: the languages with a mark in both directions of the [support matrix](#-support-matrix).
- **Whole folders and C# projects** as one module ([`translate`](docs/cli/translate.md)), or only what one class of them needs (`--entry`).
- **A report before you start:** [`check`](docs/cli/check.md) says which functions of a folder or project translate and what keeps the others from it.
- **Old and new targets:** C# from .NET Framework 2.0 to .NET 10, JavaScript from ES5 to ES2022, Python from 3.8, Go from 1.18, each by `--profile`.
- **Exact semantics:** integer widths, overflow, shifts, rounding to `float` and what throws are those of the source language. Where an import cannot keep them, a note says so ([import differences](docs/reference/import-differences.md)).
- **Optimization with a proof or an exact rule:** rotations, population counts, byte swaps, endian loads and more ([list](docs/optimizations/README.md)); `--explain-opt` lists every rewrite and every refusal.
- **Types for dynamic code:** JavaScript without annotations gets integers where the program proves them; `--explain-types` says why.
- **A manifest** beside every output, with the hash of each input and output, and [`verify`](docs/cli/verify.md), which checks them again and runs the code against test vectors.

### What does not work yet

- **Applications.** User interfaces, frameworks, reflection and the library calls no page names are refused. Of a base library only the listed members are known.
- **Full languages.** Every `⚠️` is a subset, and not every target takes as much of it: the status table shows what each one leaves of the same corpus.
- **Machine code.** x86, ARM, 6502 and Z80 are decoded, but at most small routines are lifted to source; native output is limited to tiny programs. LLVM IR and WebAssembly are planned in both directions.
- **Checking other targets with `verify`.** It runs JavaScript output only.
- **Stability.** Options, generated names and the manifest may change with every nightly.
- **Planned commands:** `inspect`, `recover` and `generate`, and `translate --verify` ([PRD §10](docs/prd/04-roadmap-and-delivery.md#s10)).

## 🧩 Support matrix

### Status

Which pairs work, and how far that is proved. **State** is what the [capability report](docs/capabilities.md) proves with the gate records it was made from, and nothing else raises it: `planned` means that it holds no such record for the pair, not that nothing was run. The last column is what the corpus reports counted: real algorithms, translated, built, and run against the original program or its published test values.

<!-- status:start -->
| `--from` | `--to` | State | Algorithms that pass every test |
| --- | --- | --- | --- |
| `csharp` | `cpp` | planned | 124 of 127 [CompressionWorkbench](docs/corpus/compression.md), 4 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 47 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `csharp` | planned | 127 of 127 [CompressionWorkbench](docs/corpus/compression.md), 4 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 47 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `go` | planned | 127 of 127 [CompressionWorkbench](docs/corpus/compression.md), 4 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 47 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `javascript` | planned | 4 of 4 [CompressionWorkbench folders](docs/corpus/compression.md) |
| `csharp` | `jvm` | planned | 127 of 127 [CompressionWorkbench](docs/corpus/compression.md), 4 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 47 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `perl` | planned | 57 of 127 [CompressionWorkbench](docs/corpus/compression.md), 0 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 31 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `python` | planned | 118 of 127 [CompressionWorkbench](docs/corpus/compression.md), 3 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 46 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `csharp` | `rust` | planned | 43 of 127 [CompressionWorkbench](docs/corpus/compression.md), 0 of 4 [CompressionWorkbench folders](docs/corpus/compression.md), 25 of 47 [PNGCrushCS](docs/corpus/images.md) |
| `javascript` | `csharp` | planned | 804 of 933 [Cipher](docs/corpus/cipher.md) |
| `javascript` | `javascript` | planned | — |
| `javascript` | `perl` | planned | 794 of 933 [Cipher](docs/corpus/cipher.md) |
| `javascript` | `python` | planned | 804 of 933 [Cipher](docs/corpus/cipher.md) |
| `javascript` | `rust` | planned | 702 of 933 [Cipher](docs/corpus/cipher.md) |
| `visualbasic` | `csharp` | planned | — |
| `visualbasic` | `javascript` | planned | — |
<!-- status:end -->

The states from `planned` to `verified` are explained in the [capability report](docs/capabilities.md), the same pairs as a grid in the [capability matrix](docs/capabilities/index.html). What the constructs of C# look like in every target shows the generated [translation showcase](docs/translation-showcase.md).

Below, per direction: a frontend reads the language, a backend writes it. The two advance separately, and supporting one is no evidence for the other. Each name links to what is supported in detail.

`✅` full for the declared subset · `⚠️` partial, explained behind the name · `—` not yet (planned).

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

The instruction sets share one machine level: [MachineIR](docs/architecture/MACHINE-IR.md) with machine profiles (`test-m32`, `test-m64`, `mos6502`), sub-registers, flags, traps and memory regions, its verifier and interpreter, observable-state traces with machine vector files, and the binary image model with its manifest.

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

There is no stable release yet. Dated nightly prereleases carry one self-contained program for Windows (`Polypiler-win-x64.zip`) and Linux (`Polypiler-linux-x64.tar.gz`) on the [releases page](https://github.com/Hawkynt/Polypiler/releases): download, unpack, and put the folder on your `PATH`. Neither an SDK nor the target language is needed to translate; only ELF output calls Clang and LLD. Polypiler is not published on NuGet; to build it from source, see [🛠️ Building](#️-building).

## 🚀 Quick start

Save [`Adler32.cs`](tests/fixtures/prototype/Adler32.cs), the Adler-32 checksum in twenty lines of C#, into an empty folder, and translate it there:

```bash
polypiler translate Adler32.cs --from csharp --to go --output generated
```

That writes `generated/adler32.go`, a `go.mod` and the manifest:

<!-- quick-start-output:start -->
```go
// Code generated by polypiler. DO NOT EDIT.
//
// Adler32: change the source, not this file.
// Go profile: go1.27.

package adler32

func Compute(data []uint8) uint32 {
	var a uint32 = 1
	var b uint32
	for _, x := range data {
		a = (a + uint32(x)) % 65521
		b = (b + a) % 65521
	}
	return b<<16 | a
}
```
<!-- quick-start-output:end -->

Another target is another word. `check` asks first and writes nothing, and `capabilities` prints the state of a pair:

```bash
polypiler translate Adler32.cs --from csharp --to javascript --output generated/js
polypiler translate Adler32.cs --from csharp --to csharp --profile net4.8 --output generated/net48
polypiler check Adler32.cs --from csharp --to rust
polypiler capabilities --from csharp --to javascript
```

A folder or a `.csproj` takes the place of the file ([`translate`](docs/cli/translate.md)). `polypiler help translate` lists every option, `polypiler help exit-codes` the [exit codes](docs/cli/exit-codes.md). What each language may contain is on its page: [C#](docs/support/csharp.md), [JavaScript](docs/support/javascript.md), and the others of the [support matrix](#-support-matrix).

## 📚 Documentation

Before starting work, follow the [issue-writing standard](ISSUES.md) and its
[Ready and Blocked examples](docs/examples/ISSUE-READINESS.md).

Start with the [documentation index](docs/README.md), then follow the [end-to-end compilation flow](docs/architecture/PIPELINE.md), [IR and analysis contracts](docs/architecture/IR.md), [semantic recovery](docs/architecture/SEMANTIC-RECOVERY.md), [foreign interoperability](docs/architecture/INTEROP.md), and [verification gates](docs/quality/VERIFICATION.md). The [full PRD](docs/PRD.md) is the normative plan. The architecture pages describe the design and state at their top what of it exists.

Every diagnostic code Polypiler reports, from `PLY0001` on, has a page in the [error catalogue](docs/errors/README.md): its severity, its exit code and what to do about it. The catalogue is generated from [`spec/diagnostics.yaml`](spec/diagnostics.yaml) by `polypiler-tooling report errors`, and CI refuses a copy that is out of date.

## 🔬 What makes it different

These are the aims the design follows; how far each has come is in the linked pages.

- **Semantics before optimization.** Hand-written bit tricks, unrolled loops and library calls are recovered to the operation they compute, then the target's best form is chosen. Recognition and selection are separate, and a rewrite needs its preconditions proven ([semantic recovery](docs/architecture/SEMANTIC-RECOVERY.md)).
- **One middle end.** Every frontend and backend shares the IR, its verifier and its interpreter, which is one of the oracles ([pipeline](docs/architecture/PIPELINE.md)).
- **Dynamic code becomes typed code** where its values allow it; a speculative path needs a guard and a fallback ([static types first](docs/adr/0300-static-types-first.md)).
- **Constrained machines are targets, not exceptions.** Integer widths, pointers, banked memory and missing language features are part of the target profile ([targets](docs/architecture/TARGETS.md)).
- **Foreign libraries stay callable.** External calls keep their binding and layout or are refused, never dropped ([interoperability](docs/architecture/INTEROP.md)).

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

The product contract, the phases and the acceptance tests are in the **[PRD](docs/PRD.md)**, the open work in the [issues](https://github.com/Hawkynt/Polypiler/issues). Next is the [first stable release](https://github.com/Hawkynt/Polypiler/issues/4567): whole projects, and a list of the pairs it stands for.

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

A pair is reported per source profile and target profile, at the lowest state all its fixtures reached: `planned`, `parsed`, `lifted`, `recognized`, `proved`, `legalized`, `emitted`, `compiled`, `executed`, `verified` or `performance-validated`. Each state needs the files that show it, and `verified` needs an oracle that is not Polypiler ([verification](docs/quality/VERIFICATION.md)).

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
