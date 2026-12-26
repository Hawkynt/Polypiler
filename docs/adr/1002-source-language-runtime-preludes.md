# ADR 1002 — Source-language runtime preludes

Area: languages

| | |
| --- | --- |
| Status | proposed |
| Index | [decision records](README.md) |
| Date | 2026-12-26 |
| Issue | [#3512](https://github.com/Hawkynt/Polypiler/issues/3512) (`java.util.zip.Inflater`) |
| Builds on | [ADR 0010](0010-ir-host-layer.md) (the host layer), [ADR 0014](0014-compatibility-contract.md) (the observable behaviour a translation keeps), [ADR 0301](0301-runtime-synthesis.md) (runtime in the middle end) |

## Question

A frontend maps a platform API onto the IR in one of three ways today:
- an IR operation, as with strings and collections;
- a host operation the backends emit onto their own library ([ADR 0010](0010-ir-host-layer.md)), as with files, clocks and digests;
- a helper function of the module that the lowerer builds out of IR nodes, as with `StringBuilder`, charsets and `String.format`.

`java.util.zip.Inflater` fits none of them. Its observable behaviour is zlib's own state machine:
- how much input a call consumes, which `needsInput()` and `getRemaining()` report;
- when `finished()` turns true, and what is left after the adler32 trailer;
- which call throws `DataFormatException`, and with which of zlib's fourteen messages ("invalid distance too far back", "incorrect data check" …).

No host library reproduces that. .NET's `ZLibStream` and `DeflateStream` do not say where the deflate data ended, so they cannot tell a truncated stream from a bad trailer. They do not report the input they consumed, and they throw their own messages. A host operation would therefore lose exactly what MediaDroyd's `TiffCompression.inflate` loop reads: `if (n == 0 && (inflater.needsInput() || inflater.needsDictionary())) break`.

The algorithm is a few hundred lines, and licence-compatible sources of it exist (puff.c, zlib licence). Writing it as IR nodes in C# would make the lowerer unreadable, and it would be reviewed as IR construction, not as an inflater. How should a frontend carry a platform class whose behaviour only its algorithm reproduces?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. A host operation | `Inflate(bytes)` in the host layer, emitted onto `ZLibStream` | Short, but not faithful: the consumed input, `finished()` before the trailer, truncation against corruption, and the messages are all lost. The other backends need their own zlib or refuse. |
| B. IR helpers built in C# | The state machine as `IrFunction`s that the lowerer constructs, like the builders of `StringBuilder` | Faithful, and it runs on every backend. But it is several hundred lines of node construction per class, hard to compare with its source and hard to review. |
| C. A prelude in the source language | The class is written in Kotlin, ported from its licence-compatible source. It is kept in the frontend's resources, parsed and lowered with the program when the program uses it | Faithful; runs on every backend and in the interpreter, as ordinary IR that every pass sees. It reads like the code it was ported from. Its cost is a parse of the prelude per import, and the subset of Kotlin the frontend lowers bounds what a prelude may use. |

## Decision

**C, under the conditions below.**

1. **When a prelude is allowed.** Only for a platform API whose observable behaviour, as ADR 0014 counts it, no host operation can reproduce. The test is one kotlinc-pinned case the host cannot pass. Where a host library gives the same results, the API is a host operation (ADR 0010) or an IR operation, never a prelude. Members a prelude does not model are refused by name, as for any library class: the class simply has no such member.
2. **Where it lives.** In the frontend's own resources, as a tree of the platform's runtime library: `Polypiler.Core.Frontends.Kotlin/Runtime/java/util/zip/Inflater.kt` is `java.util.zip.Inflater`. A prelude is ported code, so the repository's conventions apply to it, and it carries the notice of its source beside it (`THIRD-PARTY-NOTICE.<Name>.txt`). Its package is `polypiler.runtime.<the platform package>`.
3. **Loaded on demand.** The frontend parses a prelude only when a file imports one of its classes (`import java.util.zip.Inflater`, or the package with `*`). Of a library tree, only the classes a program uses are parsed; the others never enter the module. A prelude may name the preludes it needs, as `Inflater` names `DataFormatException`.
4. **Out of the user's namespace.** A prelude adds to the program only the classes its platform declares, by their platform names, and keeps everything else private to them. Its IR names are those of a runtime-support namespace, `JdkRuntime_<package>_<Name>` (`JdkRuntime_java_util_zip_Inflater`). So the emitted code shows what is runtime support, and no name of the program meets them. A program that declares a class of the imported name is refused, as kotlinc refuses the conflict.
5. **Out of the user's trees.** A prelude is parsed apart from the program's files. The syntax trees, golden files and diagnostics of a program stay its own, and a program that imports no prelude class lowers exactly as before.

## Consequences

- `java.util.zip.Inflater` and `DataFormatException` are the first prelude (#3512): puff.c by Mark Adler (zlib licence), converted into a resumable state machine with zlib's header, adler32 trailer, window check and messages. It has a kotlinc-pinned case for every message it models.
- A prelude runs at the speed of translated code rather than of the host library. The pull request that adds one measures its emitted size and its run time on the real data that needed it.
- Other frontends may use the same mechanism for their own platforms. Each prelude is decided under condition 1, in the issue that adds it.
- The owner may veto this record. Until it is accepted, `Inflater` is its only prelude.
