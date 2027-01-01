# The C# backend

**Status:** implemented for the prototype's typed IR and the nine target profiles below.
Related: [C# frontend](CSHARP-FRONTEND.md) · [JavaScript backend](JAVASCRIPT-BACKEND.md) ·
[backends: tree, passes, printer](BACKENDS.md) · [pipeline](PIPELINE.md).

`Polypiler.Core.Backends.CSharp` emits one `<module>.cs` file: a static host class containing the
module's functions, constants, state and required helpers, together with its supported types.
For a JavaScript source named `example.js`:

```sh
polypiler translate example.js --from javascript --to csharp --profile net10.0 --output generated
```

The file is `generated/example.cs`. `--namespace Example.Generated` places the output in a
namespace. The CLI writes a separate `polypiler.manifest.json`; the emitter API returns generated
files and helper metadata, not a built assembly or a project file.

## Pipeline and project

```mermaid
flowchart LR
  IR["Optimized structured IR"] --> Legalize["Legalize:<br/>capability rewrites and IR helpers"]
  Legalize --> Check["Check:<br/>known constructs, verifier, profile"]
  Check --> Build["Writer builds CsCompilationUnit"]
  Build --> Passes["O0500 helper inlining<br/>O0501 unused declarations"]
  Passes --> Print["CSharpPrinter"]
  Print --> File["module.cs"]
```

| Source | Responsibility |
| --- | --- |
| [CSharpEmitter.cs](../../Polypiler.Core.Backends.CSharp/CSharpEmitter.cs) | `Check`, `Legalize`, `Build`, `Emit`, names and core lowering |
| [Profiles/](../../Polypiler.Core.Backends.CSharp/Profiles/) | `CSharpProfile`, capability rows and family-specific API forms |
| [Syntax/](../../Polypiler.Core.Backends.CSharp/Syntax/), [Printing/](../../Polypiler.Core.Backends.CSharp/Printing/) | Typed target syntax, reader/rewriter and final formatting |
| [Passes/](../../Polypiler.Core.Backends.CSharp/Passes/) | Target passes after IR lowering |
| [IR helpers](../../Polypiler.Core.IR/Helpers/) | Shared implementations bound into ordinary IR functions during legalization |

The overload of `Emit` taking `TargetPassOptions` runs the target passes as `translate` does.
Simpler overloads print without those passes. `Build` exposes the target tree after the requested
passes. Library callers must supply appropriately legalized IR; `Check` reports why a module
cannot be written for the chosen profile.

## Profiles

The target framework decides API availability. The language version decides syntax. Raising
`--langversion` does not make a newer framework API available.

| `--profile` | Default C# version |
| --- | --- |
| `net2.0` | 2 |
| `net3.5` | 3 |
| `net4.6` | 6 |
| `net4.8` | 7.3 |
| `netstandard2.0` | 7.3 |
| `netstandard2.1` | 8 |
| `netcoreapp3.1` | 8 |
| `net8.0` | 12 |
| `net10.0` (default) | 14 |

`CSharpProfile.TryParse` allows a supported language version at or above the profile's minimum;
a lower or unknown version is refused. `CSharpCapabilities.Default` is the decision table for
language features, APIs, operation forms, replacements and known runtime defects. Older profiles
use supported syntax or helpers; they do not receive calls to APIs their frameworks lack.

## Values and lowering

| IR family | C# representation |
| --- | --- |
| `i8` through `u64`, `bool`, `f32`, `f64` | `sbyte` through `ulong`, `bool`, `float`, `double` |
| Numeric arrays, constants and tables | Typed arrays, constants and read-only tables |
| A NaN of `f32`/`f64` with other bits than .NET's `double.NaN` (Java's `0x7ff8000000000000`, a payload, #2724) | `BitConverter.Int64BitsToDouble(…L)`, cast to `float` for an `f32`, and a `static readonly` field where a constant would be `const`: C# folds every NaN constant expression to .NET's own bits |
| `str` and enums | `string` with UTF-16 units; enum declarations and underlying integer operations |
| Structs and classes | Value types versus reference types, constructors, fields, properties, inheritance and supported dispatch |
| Optional values | Nullable value types or null references, with explicit null tests |
| Function values | Delegates and closures in the form the language version supports |
| Collections and sequences | BCL containers or helpers preserving the IR contract; iterators or lowered sequence operations |
| Views and pointers | Profile-specific native forms or bounded emulation |
| Arbitrary-precision integers | `System.Numerics.BigInteger` where the profile admits it |
| The record of a structural shape ([records](../reference/records.md), #1588) | a `public sealed class` with a public field per key, made by `new`; every profile |
| A closed tagged union `union<…>` ([unions](../reference/unions.md), #1596) | a struct beside the class named after its members (`Int32OrString`): a `byte` field `Tag`, a field `Value<i>` per member, a private constructor, a factory `Of<i>(v)` and an accessor `As<i>()` per member that throws `InvalidCastException` on another member; the tag `(int)u.Tag`, a tested payload `u.Value<i>`; `operator ==`, `!=`, `Equals(object)` and `GetHashCode()` (the tag) where the module compares the union, an object member by identity; `readonly struct` from C# 7.2, a plain struct before; every profile. `==` of a union with a struct member is refused (`PLY1052`) |
| The dynamic type `variant` ([variants](../reference/variants.md)) | `object`: `null` for `Empty`, `System.DBNull.Value` for `Null`, a currency the `decimal` of its amount, a date the nested `VariantDate` of its days, an object reference itself, a decimal, a sequence, a map, a function, a big integer, `undefined` and an object that is none the nested `VariantBox` of tag and payload (#1583, read by `VariantTagWide`, `VariantObject` and `VariantBoxed`), the payload boxed as its own type; arrays `object[]`; the tag by `VariantTag`, the type of the box; a payload by the unboxing cast, through `VariantPayload` where the frontend has not tested the tag; every profile |
| The XML of the IR, `xml.document` and `xml.node` ([XML](../reference/xml.md)) | the nested `XmlTree` and its `Node`, a parse by `System.Xml` copied into a tree that never changes, the bytes of a text written and read back by the code pages of the six charsets; from .NET Framework 4.6 on, the older profiles refusing the operations (#2746) |

The detailed per-family forms are in [records](../reference/records.md),
[classes](../reference/classes.md), [optional values](../reference/optional-values.md),
[functions and closures](../reference/functions-and-closures.md),
[collections](../reference/collections.md), [sequences](../reference/sequences.md),
[views](../reference/views.md) and [pointers](../reference/pointers.md).

Generic origin metadata lets matching method instantiations share one generic definition when
the profile supports its constraints and the called instantiations also generalize. Other methods
remain concrete; generic classes remain one class per instantiation. Copies without origin
metadata can become overloads. See [generics](../reference/generics.md).

Integer operators preserve width and signedness. Wrapping arithmetic is explicitly `unchecked`,
checked operations use trapping forms, and casts preserve the IR conversion contract. Logical
right shift of a signed value is written through its unsigned representation where the language
has no direct syntax. The consumer's checked compilation setting must not change the result.
[Integer operations](../reference/integer-operations.md) lists the native and helper forms.

Every binary32 result is rounded to `float`. Floating-point legalization selects capability rows
or the shared portable implementation under `--float accurate` (default) or `--float strict`.
Strict mode is the bitwise contract; accurate mode uses only the native error bounds admitted by
the floating-point policy. Availability alone does not establish a valid numerical contract.
See [floating-point operations](../reference/floating-point-operations.md) and
[known runtime defects](../reference/known-runtime-defects.md).

Structured branches, loops and switches remain structured C# rather than a generic dispatch loop.
The writer preserves evaluation order when operands act or trap. Exceptions use the classes of
the [exception reference](../reference/exceptions.md); resource scopes preserve disposal, and
the [async reference](../reference/async.md) specifies the supported task forms.

Foreign functions preserve the imported library identity and marshalling contract. The profile
chooses the declaration form; emitting a declaration does not verify that the user's native
library is installed or ABI-compatible. See [foreign calls](../reference/foreign-calls.md).

## Syntax, names and helpers

The writer builds `CsCompilationUnit`; `CSharpPrinter` is where it becomes text. The syntax reader
uses Roslyn to read printed output back. Names escape C# keywords, and BCL references use qualified
names so a declaration of the translated module cannot hide the intended API.
A field named like a property, a method or a static field of its class takes a `_` suffix
(`pin_`), and the member keeps the source's name (#1897). A private field of a class that nothing
reads is not declared, and a store to it keeps only the effects of its value, so C# does not warn
CS0414 under warnings as errors.

The shared [helper library](BACKENDS.md#helpers-one-library-in-the-ir) supplies operations missing
from a profile. Required functions and dependencies enter the IR before target writing. Target
passes can inline eligible helpers and remove unused declarations; their switches are ordinary
optimization IDs. Emitted helper origins and licences travel in the header and manifest. Output
licensing is described in [licence of emitted code](../../LICENSE-OUTPUT.md).

## Refusals

| Code | Meaning |
| --- | --- |
| `PLY1052` | An IR construct, type or operation this backend does not know how to write |
| `PLY1053` | A known construct has no permitted native or replacement form in the chosen profile |

The host operations of ADR 0010 are the row `host process`, which every profile has:
`Environment.GetCommandLineArgs()` after the program, the writes of standard output and error through
the nested class `HostStreams` - a `StreamWriter` in UTF-8 without a mark over each raw stream, flushed
at every write, where `Console.Out` would take the console's code page on Windows - `Environment.Exit`, `Environment.GetEnvironmentVariable` and the platform by
`RuntimeInformation.IsOSPlatform` from .NET Standard 2.0 on, by `Environment.OSVersion.Platform` below.
The files (#1760) are the row `host files`, which every profile has too: the class nests `HostFile`
and `IoError` (`CSharpHostFiles`), written in C# 2 against .NET Framework 2.0. `HostFile.Open` takes the
mode, the encoding and the newline handling as numbers and opens a `FileStream`; a text file is decoded
whole at its first read with a strict `UTF8Encoding` or `UnicodeEncoding`, Latin-1 and ASCII by hand,
and `\n` is written as `Environment.NewLine` for universal newlines. Every failure is an `IoError` of
its kind and path: a directory and a file in the place of a directory are found before the file is
opened, and `FileNotFoundException`, `DirectoryNotFoundException` and `UnauthorizedAccessException`
are mapped by their type, never by their message. A read or write of a closed file throws
`InvalidOperationException`, one the mode does not allow `NotSupportedException`. The status of a path
(#2720) is in `HostFile` too: `IsDirectory` is `Directory.Exists`, `Modified` the time of the last write
in nanoseconds since 1970 (`NotFound` where nothing is there), `Rename` `File.Move` or `Directory.Move`
after the checks POSIX's `rename` makes, removing a file or an empty directory it replaces, and
`WorkingDirectory()` `Directory.GetCurrentDirectory()`. `StreamOpen(path)` and `StreamCreate(path)` (#2745) open
the same `FileStream` as `Open` for reading or writing and hand it back as a `System.IO.Stream`, the type
of every IR byte stream ([streams](../reference/streams.md)).
A digest (#2993) is `System.Security.Cryptography.IncrementalHash`: `HostDigestNew` is
`IncrementalHash.CreateHash` of the `HashAlgorithmName`, `HostDigestFinish` `GetHashAndReset()`, and
`HostDigestUpdate` the nested `HostDigest.Update`, which throws `IndexOutOfRangeException` for a range
outside the array before it calls `AppendData`. The row `IncrementalHash` starts at .NET Framework 4.8
(the class came with 4.6.2), so net2.0, net3.5 and net4.6 refuse each operation.
The clock (#2067, #2068) is the row `host clock`, which every profile has. The class nests
`HostClock` (`CSharpHostFiles`), written in C# 2 against .NET Framework 2.0:
- The wall clock is `DateTime.UtcNow` in nanoseconds since 1970.
- The offset of the zone at an instant is `ToLocalTime()` of that instant, held to the range of
  `DateTime`.
- The monotonic clock is `Stopwatch.GetTimestamp()` scaled to nanoseconds without overflow.
- A sleep is `Thread.Sleep` of at least the length, rounded up to whole ticks and given in pieces
  that it takes.
A table without a row refuses each of its operations with `PLY1053`.

Both are unsupported-construct errors (exit 3). Invalid IR also receives verifier diagnostics.
Invalid profile names and invalid `--langversion` combinations are CLI usage errors (`PLY0003`),
not a request to emit modern syntax and hope an older compiler accepts it. See the
[error catalogue](../errors/README.md).

## Verification

[Backend unit tests](../../Polypiler.Tests/Backends/CSharp/) cover capability rows, profiles,
conversions, helper syntax, scope and emitted text. Target-tree tests exercise parsing and target
passes. [CSharpProfilesTests](../../Polypiler.Tests.Acceptance/Prototype/CSharpProfilesTests.cs)
and the other [prototype acceptance tests](../../Polypiler.Tests.Acceptance/Prototype/) compile
and run translations against the original C# or JavaScript and the IR interpreter.

The runner (`Polypiler.Core.Verification/Runners`, [#220](https://github.com/Hawkynt/Polypiler/issues/220)):
`CSharpRunner` is the language runner `csharp` on the toolchain `dotnet-sdk`. It is built on
`LanguageRunnerBase`, so `ExecuteFunction`, `RunVectors` and `Record` follow the shared driver
protocol. `Compile` finds the export's declaration with Roslyn (`CSharpSignatures.Find`; `Type.Method`,
`Namespace.Type.Method`, or a bare method name one type declares) and binds the vector file's
signature to it. A supplied signature must name the derived image types and modes; only an array
may be widened from `in` to `inout`. It then writes `Driver.csproj` and `Driver.cs`
(`CSharpDriverGenerator`) beside the sources and runs `dotnet build -c Release` in the sandbox. The
restore has no package source, so it never reaches the network. The driver decodes each input image
with straight-line `BinaryPrimitives` reads and calls the method directly with its `ref`, `out` and
`in` modifiers inside `try`/`catch`. It prints the output image (the result, then the `inout` and
`out` parameters) or `!<class> <exception type>` from `CSharpTraps` (`OverflowException` overflow,
`DivideByZeroException` divide-by-zero, `IndexOutOfRangeException` bounds, `NullReferenceException`
null, the `Argument*Exception`s invalid-argument, `UnreachableException` unreachable, every other
exception `other:<type>`).

`CSharpSignatures.Derive` covers the integers, `bool`, `char`, `float`, `double`, `string`,
`T[]`, `ReadOnlySpan<T>` (`in`), `Span<T>` (`inout`), `byte` sequences as `bytes`, nullable
annotations as `opt`, enums, value tuples and structs of fields. `decimal`, `nint`, classes and
generic structs have no derived image. Profiles are `csharp/net10` (unchecked) and
`csharp/net10-checked`; other frameworks extend `CSharpProfile.Known` (#251). `RunTests` runs
`dotnet test` on an NUnit project and reads the TRX file. The packages the project references, with
their dependencies, are copied from the local packages folder into a feed inside the run, because
the sandbox does not show the home directory. Diagnostics: `PLY1091` the compiler rejected the
input, `PLY1092` the driver or test host crashed, `PLY1094` (from `CSharpRunner.Explain`, after
`PLY0051`) the values of a call that differs from its vector, `PLY1095` a protocol error. The
acceptance tests (`CSharpRunnerTests`, `CSharpRunnerConformanceTests`, `infra-run-cs.feature`) run in the
layer `core` against the fixtures of `tests/fixtures/runner-csharp`.

An older syntax profile compiled by a modern Roslyn/runtime is evidence for its syntax and tested
contracts, not evidence that that older runtime itself executed the program. Gate records and the
[capability report](../capabilities.md) distinguish emitted, compiled, executed and verified states.
