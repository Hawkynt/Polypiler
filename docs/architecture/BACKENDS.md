# Backends: tree, passes, printer

**Status:** implemented for the C# and the JavaScript backend of the prototype ([#1336](https://github.com/Hawkynt/Polypiler/issues/1336)), for the Python backend ([Python backend](PYTHON-BACKEND.md)), for the Rust backend ([Rust backend](RUST-BACKEND.md)), for the Go backend ([Go backend](GO-BACKEND.md)), for the Kotlin backend ([Kotlin backend](KOTLIN-BACKEND.md)) and for the classic Visual Basic backend and its Visual Basic .NET profiles ([Visual Basic backend](VISUALBASIC-BACKEND.md)); stage 8 of the [pipeline](PIPELINE.md). The helpers are one IR library since [#1353](https://github.com/Hawkynt/Polypiler/issues/1353).

A backend does not write text. It builds a syntax tree of its target language from the IR, runs the
target passes over that tree and hands the result to its printer, the only place where generated code
becomes text:

```mermaid
flowchart LR
  IR["Legalized IR"] --> Build["Emitter: build the tree<br/>(capability table → tree fragments)"]
  Build --> Passes["Target passes<br/>O0500, O0501, …"]
  Passes --> Print["Printer"]
  Print --> File["Generated file"]
```

| | C# | JavaScript | Python | Rust | Go | Kotlin |
| --- | --- | --- | --- | --- | --- | --- |
| Tree | `Polypiler.Core.Backends.CSharp/Syntax/CSharpSyntax.cs`: compilation unit, namespaces, types, members, statements, expressions | `Polypiler.Core.Backends.JavaScript/Syntax/JavaScriptSyntax.cs`: ESTree-shaped program, statements, expressions | `Polypiler.Core.Backends.Python/Syntax/PythonSyntax.cs`: module, statements, expressions after CPython's `ast` | `Polypiler.Core.Backends.Rust/Syntax/RustSyntax.cs`: files, items, statements, expressions; a crate is `RustCrate` | `Polypiler.Core.Backends.Go/Syntax/GoSyntax.cs`: file, declarations, statements, expressions after `go/ast` | `Polypiler.Core.Backends.Kotlin/Syntax/KotlinSyntax.cs`: file, declarations, statements, expressions after the grammar of the Kotlin specification |
| Printer | `CSharpPrinter.Print(CsCompilationUnit, CSharpProfile)` | `JavaScriptPrinter.Print(JsProgram, JavaScriptProfile)` | `PythonPrinter.Print(PyModule)` | `RustPrinter.Print(RsFile)`, rustfmt's default layout | `GoPrinter.Print(GoFile)`, gofmt's layout | `KotlinPrinter.Print(KtFile)`, the Kotlin coding conventions |
| Reader | `CSharpSyntaxReader` (Roslyn) | `JavaScriptSyntaxReader` (Acornima) | `PythonSyntaxReader` (its own, for the subset it prints) | `RustSyntaxReader` (recursive descent over the printed subset) | `GoSyntaxReader` (recursive descent over the printed subset) | `KotlinSyntaxReader` (recursive descent over the printed subset) |
| Passes | `CSharpTargetPasses.Pipeline` | `JavaScriptTargetPasses.Pipeline` | `PythonTargetPasses.Pipeline` | `RustTargetPasses.Pipeline` | `GoTargetPasses.Pipeline` | `KotlinTargetPasses.Pipeline` |
| Tree after the passes | `CSharpEmitter.Build(…)` | `JavaScriptEmitter.Build(…)` | `PythonEmitter.Build(…)` | `RustEmitter.Build(…)` | `GoEmitter.Build(…)` | `KotlinEmitter.Build(…)` |

The language-specific guides describe the profiles and lowering contracts of the
[C#](CSHARP-BACKEND.md), [JavaScript](JAVASCRIPT-BACKEND.md), [Python](PYTHON-BACKEND.md),
[Rust](RUST-BACKEND.md), [Go](GO-BACKEND.md) and [Kotlin](KOTLIN-BACKEND.md) backends.

## The tree

The nodes are immutable records, one per construct the emitter writes. Every expression carries the
IR type it was written for (`Type`; unknown only in the source of a helper that stays with a backend),
so a pass can reason about types.
Parentheses are nodes of their own: the emitter puts them where it always has, which keeps the output
of the old string-building emitters byte for byte. A few properties only say how a node is laid out -
a blank line or comment in front of a statement, a block on one line, a line break before an operator,
a tabulated table, the spelling of a literal in a helper's source. They change no meaning, a rewrite
keeps them only on the nodes it does not replace, and a comparison of two trees ignores them.

`CSharpSyntaxRewriter` and `JavaScriptSyntaxRewriter` walk a tree (`DescendantsAndSelf`) and rewrite it
bottom-up (`Rewrite`); a rewrite that changes nothing returns the same tree.

## Helpers: one library in the IR

What replaces an operation a profile has no native form of - a rotate before .NET Core 3.1 or in any
ECMAScript, a saturating conversion before .NET 9, the IEEE minimum before .NET Core 3.0, the rounding
to even of JavaScript - is a helper of **one library**, `Polypiler.Core.IR/Helpers/Operations`: ordinary
C# in the subset the C# frontend imports, one file per family (`Rotate.cs`, `Counts.cs`, `Division.cs`,
`Saturating.cs`, `Rounding.cs`, ...), compiled into the IR assembly so that every helper runs as .NET
too. The build imports it beside the portable floating-point implementations
(`polypiler-tooling float-implementations`, `ImplementationSources.Merge`) and the executable carries
both as one precomputed module.

Legalization binds what a module needs: `LibraryLegalization` walks every expression - the global
initializers included - and asks the backend's rewrite whether the profile writes it; where it does
not, the node becomes the call of its helper, and the helper, what it calls and the tables it reads are
copied into the module under names nothing else has (`IrModule.Implementations`). `IntegerLibrary`
says once, for every backend, which helper computes an integer or bit operation for its width and
signedness: a helper of 32 bits serves the narrow types with the width as an argument, one of 64 bits
works on `ulong`. The backends only decide where they need it - the C# rows carry `WithLibrary`, the
JavaScript rows (`Library/*.cs`) say which levels lack what. The helpers are then functions of the
module, written through the path every function takes: typed target trees, the profile's syntax, the
passes of the IR before and the target passes after. A helper calls no operation it implements
itself; the few operations C# has no method for are named by stubs (`IntrinsicRoundHalfUp`) the frontend
imports as the operation.

Two families take the place of what the JavaScript backend once wrote as text. Below ECMAScript 2020,
which has no `BigInt`, a 64-bit integer is two 32-bit limbs ([O0075](../optimizations/O0075-wide-integer-legalization.md),
`WideIntegerLibrary`): the IR's `HighWord` and `JoinWords` take a value apart and put it together, and
every operation on 64 bits - arithmetic, shifts, orders, division, the checked forms, the conversions
from and to floating point, steps - is a helper of `Limbs.cs` written with them. The traps of the
arithmetic on numbers, which do not trap in JavaScript, are helpers of `Traps.cs` (`TrapLibrary`): the
division and remainder, the checked sum, difference, product and negation, the checked conversions and
those from floating point - a check that throws the IR's exception class, then the operation on exact
numbers through `ToInt32` or `ToUint32`. Once inlined where an operand is a constant, folding removes
the check it proves: `x / 3` is `(x / 3) | 0`.

The string operations a framework has no member for are helpers of `Strings.cs` (`StringLibrary`,
#1358): the strings of code units and back, the repetition of a string, the last index of a needle or
a code unit at or before a position, the first and last code unit, the replacement of the first
occurrence, ECMA-262's `split`, `padStart`, `padEnd` and `codePointAt`, and the trims of the two
white-space sets. The C# rows take them where a profile lacks the member - `String.Trim()` before .NET
Framework 4, `String.StartsWith(Char)` before .NET Standard 2.1 - and everywhere for what no framework has.

JavaScript never traps where the IR does: `charCodeAt` gives a NaN outside the string, `substring`
clamps, `indexOf` takes any position. The library's `StringUnitAt`, `StringSubstring`,
`StringSubstringFrom` and `StringIndexOfFrom` are the check of the IR followed by an unchecked
operation (`UnitAtUnchecked`, `SubstringUnchecked`, `IndexOfUnchecked`, #1358) that JavaScript writes
as its own method. Only the library holds these operations: the C# frontend imports the methods that
stand for them for the library alone, and the verifier accepts them only in a module that carries
helpers of the library, where inlining may copy them (`UncheckedStringOperations`). The JavaScript rows
(`JavaScriptLibrary.StringRows`, `StringLibrary.Checked`) take these, the comparison of operands not read
once, the searches and replacements a level lacks and every algorithm ECMAScript has no method for
from the library; what a level has, the writer writes.

The passes over the legalized module ([pipeline](PIPELINE.md)) make a helper cheap where its arguments
say more than its signature: `ushort.RotateLeft(x, 3)` becomes the call of `RotateLeftNarrow(x, 3, 16)`,
which inlining (O0006), propagation (O0003), folding (O0001) and dead-code removal (O0005) turn into
`(x << 3) | (x >> 13)` with no branch and no call; unrolling (O0023) takes the loop of a 64-bit load
apart into its eight bytes.

The licences stay attached: a helper's file states its licence in its `SPDX-License-Identifier`
header, the output's header names it, and the notices a file obliges an output to keep (the FreeBSD
BSD-2-Clause of the `float` fused multiply-add) stay in the output also where the function was inlined
and is gone (`IrModule.Inlined`).

A row of `CSharpCapabilities` says its native form in C# source - a method, a cast, further arguments
or a template with `{0}`, `{1}` - and `CSharpForm.Build` makes it a tree fragment. The JavaScript table
names what each level has; the emitter makes the fragment for it.

## Helpers that stay with a backend

Some helpers are no operation of the IR but the way a target represents one, or the operation itself
written with what a level has; they stay text of their backend, read into the tree once. Each file
and why:

| File | Why it stays |
| --- | --- |
| `Polypiler.Core.Backends.CSharp/Helpers/CSharpHelper.cs` | The type of a C# helper written as source lines, which the exceptions of the C# backend are made of. |
| `Polypiler.Core.Backends.CSharp/Helpers/CSharpHelpers.cs` | `Ignore<T>` stands in for the discard C# 7 brought, `Fill<T>` and `Clear` for `Array.Fill` and `Array.Clear` on any element type: a generic of the target's language, where the library has a helper per type. |
| `Polypiler.Core.Backends.CSharp/Helpers/Limbs.cs` | The limb access `Limb` and `WithLimb` of the narrow test profile `narrow8` (ADR 0303): a byte target addresses one limb of a value, which C# writes on the `uint` or `ulong` that holds the limbs; it moves bits without computing on them. |
| `Polypiler.Core.Backends.CSharp/Helpers/Views.cs` | Below .NET Standard 2.1 a view is an `ArraySegment<T>`; its helpers work on that representation, which the IR does not see. |
| `Polypiler.Core.Backends.CSharp/Helpers/Streams.cs` | The reads and writes of the IR's byte streams (#378, #2745) on a `System.IO.Stream`, below .NET Standard 2.1 through a view's `ArraySegment<byte>`: the stream and its view are the target's own representations, which no IR function can express. |
| `Polypiler.Core.Backends.CSharp/Helpers/Collections/CSharpCollectionClasses.cs` | The nested classes the keyed collections are where .NET's do not order or compare as the IR says: a representation of the target. |
| `Polypiler.Core.Backends.CSharp/Helpers/Xml/CSharpXml.cs` | The nested class `XmlTree` and its `Node` (#2746): a document parsed by `System.Xml` and copied into a tree that never changes, with the bytes of a text read as the JDK's parser reads them - a representation of the target, over a library the IR does not see. |
| `Polypiler.Core.Backends.CSharp/Helpers/Host/CSharpHostFiles.cs` | The nested classes `HostFile` and `IoError`, `HostStreams`, and `HostClock` (the clock of #2067 on `DateTime`, `Stopwatch` and `Thread.Sleep`): the host files of ADR 0010 (#1760) on `FileStream`, the encodings and newline handlings as the IR states them, and the host-neutral error - the target's own runtime, which no IR function can express. |
| `Polypiler.Core.Backends.CSharp/Helpers/String/CSharpNumberTextHelpers.cs` | The numbers to text and back of ECMA-262 in C# (Ryu, V8): operations of the IR, not yet carried into the library (a follow-up of #1353). |
| `Polypiler.Core.Backends.CSharp/Helpers/String/CSharpRegexHelpers.cs` | `RegexExec` of a pattern made at run time (#1895): the canonical pattern rewritten for .NET as `RegexRuntime.ToDotNet` rewrites it for the interpreter, then `Regex.Match`. The rewrite is the IR's own, not yet carried into the library. |
| `Polypiler.Core.Backends.CSharp/Helpers/BigIntegers.cs` | `BigToDouble`: the IR's conversion of an arbitrary-precision integer to `f64` rounds to nearest, where .NET's own `(double)` of a `BigInteger` cuts the bits it does not keep - the conversion itself on the target's representation, which the library cannot write without a `BigInteger` of its own subset. |
| `Polypiler.Core.Backends.CSharp/Helpers/Variants.cs` | `VariantTag` and `VariantPayload`: the tag of a value of the dynamic type, which C# writes as an `object`, read from the type of its box, and the unboxing that turns `Empty` and `Null` into the invalid cast - the representation itself, which the library, written without `object`, cannot express. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VisualBasicHelpers.cs` | The IR's operations written with what classic Visual Basic has, where every integer operation traps: the 32-bit sum, difference, product and negation modulo 2^32 computed exactly in `Double`, the unsigned value of a `Long`'s bits and its division, remainder, checked arithmetic and shifts, the signed division that LibreOffice cannot do at `&H80000000 \ -1`, the narrowing conversions that wrap or check, the roundings and the string operations by code unit with their traps. Each is the operation itself on the target's representation of a number, which the IR has no weaker operation to write it with. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.cs` | The operations Visual Basic .NET has no expression for under `RemoveIntegerChecks`: the checked arithmetic and conversions computed exactly in `Decimal` that throw an `OverflowException` as the IR traps, the conversions of floating point that truncate and saturate or throw, the index of an array wider than `Integer`, a step and an assignment as values, a throw as a value, the minimum and maximum of IEEE 754 where the framework's `Math.Min` does not order the zeros, the rounding of ECMA-262, a string repeated, the clearing and filling of an array, and the empty class that picks the constructor running no code where a constructor skips its base. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.Numbers.cs` | The numbers of ECMA-262 through the framework of .NET: `ToInt32` and `ToUint32` as the low bits of a `Long`, the text of a number from the shortest digits of `Double.ToString`, the digits of an integer in a radix, and `parseInt` through `Double.Parse`, exact bits for a power of two and V8's runs of digits for any other radix. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.Views.cs` | The views as `ArraySegment(Of T)`: an element with the exception of an array's bounds, a store through `BinaryPrimitives` whose value is evaluated before the place is checked, and for a framework without spans every operation on a segment - a representation of the target. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.BigInt.cs` | `PlyBigToDouble`: the IR's conversion of an arbitrary-precision integer to `f64` rounds to nearest, where .NET's own of a `BigInteger` cuts the bits it does not keep - the conversion itself on the target's representation. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.Text.cs` | The texts of ECMA-262 through the framework of .NET: a split that keeps the first parts or gives the code units, a padding by several characters in one `StringBuilder`, the first occurrence replaced, and `toFixed` through the exact digits of `Double.ToString`, a tie taken to the larger magnitude. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.Keyed.cs` | The lookups of a `Dictionary`: the value of a key that may be absent, which `TryGetValue` gives through a variable, and `TryAdd` for a framework without it - members of the target's own class. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VbNetHelpers.Host.cs` | The console and the strings it is given: a text written in UTF-8 as node writes it, where `Console.Out` takes the code page of a Windows console, a random number drawn by one thread at a time, secure random bytes in a new array, and a string of an array of `UShort` code units, which .NET makes of a `Char()` alone - operations of the host and a representation of the target. |
| `Polypiler.Core.Backends.VisualBasic/Helpers/VisualBasicHelpers.cs` (`ArrayHelpers`) | The length, creation, copy and fill of a dynamic array per element type: an empty Visual Basic array has no bounds, and `ReDim` makes none - a representation of the target. |
| `Polypiler.Core.Backends.JavaScript/Helpers/JavaScriptHelpers.cs` | The level's own form of the IR's operations: `$imul`, `$fround` and `$trunc` below ECMAScript 2015; with `BigInt` the division that traps (`$div64` to `$urem64`) and the conversions from floating point (`$f2l`, `$f2lc`, `$f32`) and the range check of an arbitrary-precision integer (`$bigfit`); the bounded access, creation, filling, copying and step of an array, plain or typed (`$get`, `$set`, `$new`, `$len`, `$fill`, `$copy`, `$step` and its forms); the bits of a number through a `DataView` (`$bits64`, `$float64`), and of a pair of halves as text (`$key64`). Each is the operation itself on the target's representation, for which the IR has no weaker operation to write it with; the 64-bit arithmetic on pairs of halves (O0075) and the traps of the arithmetic on numbers are helpers of the library. |
| `Polypiler.Core.Backends.JavaScript/Helpers/HelperTexts.cs` | The notation of the helpers that stay: one text, or one for a `BigInt` and one for the halves. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Errors.cs` | The error classes the exception classes of the IR become, and the helpers that throw and chain them: a representation of the target. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Host.cs` | `$clock…`, the clock of #2067 on `Date`, `process.hrtime`/`performance.now` and `Atomics.wait` or a busy wait, in nanoseconds as a `BigInt` or a pair of halves; `$hostArgs`, `$hostWrite`, `$hostEnv` and `$hostPlatform`: node's process as the host operations of ADR 0010 need it - the arguments after the script, a write that skips a null string, an unset variable as null and `process.platform` in the IR's four names; the `$file…` helpers of the host files (#1760) on node's synchronous `fs`, with the encodings and newline handlings as the IR states them and each error of node an `IoError` by its `code` - the target's own runtime, which no IR function can express. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Optional.cs` | How an optional value that holds none is spelled at the boundary of JavaScript: a representation. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Views.cs` | A view is a `subarray` or an object `{ a, o, n }` over a plain array: its helpers work on that representation. |
| `Polypiler.Core.Backends.JavaScript/Helpers/ViewBytes.cs` | The bytes of a view over a plain array, by the index into the array beneath: what the view's endian access calls. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Collections.cs` | The slots of `$Keyed`, a map or set below ECMAScript 2015, and the list operations of the arrays the lists are: a representation. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Sequences.cs` | The cursor of a lazy sequence below ECMAScript 2015 - `$generator`, `$closeAll`, `$iterate`, `$arrayIterator` - is an object with `next()` and `"return"()` that closes over the state machine and its pending `finally` blocks: the iterator protocol of ECMA-262, a representation of the IR's sequence, which has no type the library could be written in. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Pointers.cs` | A pointer is a region object `{ a, o, n, s, k }` and a byte offset, its loads and stores of another kind go through a `DataView` or the bits of a plain array's elements: a representation of the IR's bounded pointer, like the view's. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Async.cs` | `$async` drives the generator an async function is at ECMAScript 2015 on the native `Promise`, `$whenAll` waits for every promise and rejects with the first rejection in argument order (#1330): both work on the target's `Promise`, of which the IR has no type the library could be written in. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Enum/Enums.cs` | The frozen object an enum is, looked up by name and value: a representation. |
| `Polypiler.Core.Backends.JavaScript/Helpers/String/NumberText.cs` | The numbers to text and back of .NET in JavaScript: operations of the IR, not yet carried into the library (a follow-up of #1353). It keeps `$trimNet`, .NET's trim, for its parsing helpers and the enum helpers that call them; the string operations of the program take the trim from the library. |
| `Polypiler.Core.Backends.JavaScript/Helpers/Variant.cs` | `$variant`: the payload of a value of the dynamic type, which JavaScript writes as a pair `[tag, payload]`, with the cast trap on another tag; `$unionTag`, `$union` and `$unionEq`: the tag, the checked payload and the equality of a closed union, written as its members' own values or as the same pair - the target's representation of the types, which no IR function sees. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.cs` | The operations of the IR Python has no expression for, written with what Python has: it cannot raise inside an expression, so every operation that traps is a function (the checked range of an integer, the truncating division and remainder, a negative index or array length, the conversions of a float to an integer); its float division and remainder raise where IEEE 754 gives an infinity or a NaN; it has no binary32 type, so rounding to it goes through `struct`; and the operations that have no portable implementation in the IR (square root, roundings, sign, IEEE minimum and maximum) are written as Python computes them exactly. Each is the operation itself, for which the IR has no weaker operation to write it with. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.Objects.cs` | The object model where Python has no expression: the checked cast (`_ply_cast`), an exception with its cause and its message, an assignment to a cell inside an expression, a raise where a value stands, the unwrap of an optional value, the orders and equalities of generic definitions, a dict key of a NaN, an array of distinct structs, the restartable sequence `_PlySequence` (an object whose every enumeration calls the generator function anew, as the IR's restartable sequence is), the names of an enum's values as .NET writes and parses them, the payload of a variant (`_ply_variant`), the tag, the checked payload and the equalities of a closed union (`_ply_union_tag`, `_ply_union`, `_ply_union_eq`, `_ply_union_pair_eq`), and ECMA-262's `ToInt32`/`ToUint32`: representations of the target and operations of the IR not yet carried into the library. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.Strings.cs` | The string operations of the IR where Python would count from the end, clamp, split or trim otherwise, on a `str` of UTF-16 code units: operations of the IR, not yet carried into the library (a follow-up of #1353). |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.Collections.cs` | The list operations that check an index, the searches by `Equals`, the keyed operations that trap, the walks that trap after a change as .NET's enumerators do, `_PlySlots` (a `dict` in the order of .NET's slots) and `_PlyList` (a `list` that counts its changes): representations of the target. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.Views.cs` | A view is a `_PlyView` of a list, its first element and a length, or of the bytes of a list read with a `struct` format: the representation of the IR's span and memory, which Python has no type for, with the bounded copies, fills and comparisons and the bytes of the endian accesses. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.Pointers.cs` | A pointer is a `_PlyPointer` of a region and a byte offset, its loads and stores of another type go through the bytes of the elements they cover: a representation of the IR's bounded pointer, like the view's. |
| `Polypiler.Core.Backends.Python/Helpers/PythonHelpers.NumberText.cs` | The numbers to text and back of .NET and of ECMA-262 in Python: operations of the IR, not yet carried into the library (a follow-up of #1353). |
| `Polypiler.Core.Backends.Kotlin/Helpers/KotlinHelpers.cs` | The semantics of the IR Kotlin's operators state otherwise, each a private function built as a tree: the signed quotient and remainder that trap on the smallest value divided by -1 (Kotlin wraps), the checked sum, difference and product of the unsigned types and of the 8- and 16-bit steps (`Math.addExact` takes `Int` and `Long` only), the checked conversions between integers and from floating point, the `u64` to `f32` conversion Kotlin rounds twice, the sign of a floating-point number that traps on a NaN, the rounding with ties away from zero, and the copy between arrays that traps before it copies: operations of the IR on the representation of the target, for which the IR has no weaker operation. |
| `Polypiler.Core.Backends.Rust/Helpers/BigInts.cs` | The arbitrary-precision integer has no type in Rust's standard library: `PlyBigInt`, a sign and 32-bit digits, is the representation of the IR's `bigint`, and its functions (`ply_big`, `ply_big_parse`, `ply_big_add`, `ply_big_sub`, `ply_big_mul`, `ply_big_div`, `ply_big_rem`, `ply_big_and`, `ply_big_or`, `ply_big_xor`, `ply_big_neg`, `ply_big_not`, `ply_big_shift`, `ply_big_low`, `ply_big_fit`, `ply_big_to_f64`, `ply_big_of_f64` and the magnitude functions they call) are the operations themselves on it, converted from num-bigint (MIT, `THIRD-PARTY-NOTICE.num-bigint.txt`); the IR has no type the library could write them in. |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.BigInts.cs` | The C++ standard library has no integer beyond 64 bits: `PlyBigInt`, a sign and 32-bit digits, up to nine of them in the value itself and more in a `std::vector` (#3255), is the representation of the IR's `bigint`, and its operators, `low`, `fit<T>`, `to_double` and `of_double` are the operations themselves on it, converted from num-bigint (MIT, `THIRD-PARTY-NOTICE.num-bigint.txt`); the IR has no type the library could write them in (#3239). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Appends.cs` | `insert` of a `std::vector` takes no range of the vector itself and tests no bounds: `ply_append` and `ply_append_all` are one `insert` where the range lies inside another list, and else append one element a pass and throw behind the last one there is, as the loop of the source does (#3435). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Bounds.cs` | `std::clamp` is undefined for a low bound above the high one, and C++ rounds to no digits but none: `ply_clamp` throws there and ignores a NaN bound, `ply_round_digits` scales by a power of ten, rounds in the mode it is given as a template argument and throws for a number of digits the type does not have, as .NET does (#3871). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Exceptions.cs` | `std` throws one class where the IR's library has several: the library class of every throw of a helper, and the access to an element of a list as a helper beside that of an array, for a module that tells the two exceptions apart (#4139). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Joins.cs` | `std::vector` has no call that joins several ranges: `ply_join` makes the vector once with the length of all parts and copies each part from where it is with `std::copy` (#4334). |
| `Polypiler.Core.Backends.Cpp/CppHelpers.cs`, `ScopeGuard` and `ThrowingGuard` | C++ has no `finally`: `ply_finally` runs the block in a destructor, which must not throw while an exception unwinds the stack; `ply_finally_throwing` is for a block that may, as a handler runs it then and disarms the destructor (#4171). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Kept.cs` | C++ binds no temporary to the reference of a parameter that is written: `ply_kept` names a new array as such a place until the end of the expression, so that a view the function returns of it can be read there. It is a matter of value categories, which the IR does not have (#4695). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.ParsedNumbers.cs` | `std::from_chars` stops at the first character that is no digit, where `parseInt` of ECMA-262 takes white space, a sign and `0x` ahead of the digits: `ply_parse_int` and `ply_parse_int32` read one to eight digits as an integer and give any other text to `ply_parse_int_ecma`, whose double they convert as before (#4744). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Removals.cs` | C++ has no call that moves a range of a `std::vector` to another, and `erase` tests no bounds: `ply_list_take` is one `insert` and one `erase` where the range lies inside a list that is not the other one, and else moves one element a pass and throws behind the last one there is, as the loop of the source does (#3610). A `std::vector` has no cheap removal at its front: `PlyFront` reads blocks from an offset and erases them once, when the loop that takes them is left (#3749). |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.WideTexts.cs` | C++ has no conversion between UTF-16 and UTF-8 since `std::codecvt_utf8` is deprecated, and no operation of a string that throws as the IR does: the helpers of `std::string` as those of `std::u16string`, for the modules with a code unit above U+00FF (#4078); `ply_to_utf8`, `ply_to_u16`, `ply_widen` and `ply_number_text` stand in `CppHelpers.cs`. |
| `Polypiler.Core.Backends.Cpp/Helpers/CppHelpers.Steps.cs` | C++ leaves the overflow of a signed integer as wide as `int` or wider undefined, where a step of the IR wraps around: `ply_post_inc`, `ply_post_dec`, `ply_pre_inc` and `ply_pre_dec` compute the step in the unsigned type and store it in the variable they are given by reference, which a function of the library cannot take (#3359). |
| `Polypiler.Core.Backends.Rust/Helpers/Strings.cs` | A string of Rust is its UTF-16 code units, `Vec<u16>` or `&[u16]`, since `str` is UTF-8 and holds no lone surrogate: the searches, the split, the trim with the IR's white-space tables, the padding and the replacements work on that representation, which the IR has no type for (`ply_utf16`, `ply_position`, `ply_index_of`, `ply_last_index_of`, `ply_replace`, `ply_replace_first`, `ply_split`, `ply_trim`, `ply_pad`). The same file holds the other forms of Rust's own the backend writes once: `ply_non_null` and `ply_value` read an `Option` that a test before has to hold a value, `ply_with` holds the `Mutex` of a global for one access, the `ply_list_*`, `ply_map_*`, `ply_set_*` and `ply_slot_*` functions keep a list's checked indices and the order of the slots of .NET's `Dictionary` and `HashSet` on a vector. |
| `Polypiler.Core.Backends.Rust/Helpers/Strings.Results.cs` | The same helpers of `Strings.cs` that trap, in the form the trap policy `result` takes (#1415): the trap as the value, an `Option`, or a `Result` of the error each trap is given, since a panic is no value a caller can turn into an error. The same representation, not another algorithm. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.cs` | The operations of the IR Go has no expression for, written with what Go has: Go's arithmetic never reports an overflow, so the checked sum, difference, product and negation test the result (through `math/bits` on 64 bits); Go's signed division wraps the smallest value divided by -1, which the IR traps on; Go leaves the conversion of a floating-point number outside an integer type to the implementation, so the saturating and checked conversions test the range first; Go has no checked conversion between integers, no `min`/`max` before 1.21, no sign of a float that traps on a NaN and no rounding of halves upwards. Each is the operation itself, for which the IR has no weaker operation to write it with. The emitter also generates `plyEqual<T>`, the equality of a struct with a float field that lets a NaN equal a NaN. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Host.cs` | The process, the clock and random numbers of the host where Go's library takes more than one call (#3059), operations no other of the IR can express: `plyArguments`, `plyEnvironment`, `plyEnvironmentOf` and `plyProgram` make valid UTF-8 of what the process is given, `plyPlatform` names `runtime.GOOS` as the IR does, `plyRandom` stands for `math/rand/v2` before 1.22, `plySecureBytes` tests the count, `plyLocalOffset` and `plyLocalAbbreviation` take one of the two results of `Zone`, `plyDigestUpdate` tests the range a `hash.Hash` is given and `plyDigestFinish` resets it behind its sum (#4865). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Files.cs` | Go's `os` reads and writes bytes, opens a directory to read and removes an empty one like a file, and names a failure by the number of the system (#4583), and the IR has no type for an open file: `plyFile`, `plyTextFile` and `plyBinaryFile` keep what the IR says of one, made by `plyOpenFile`, `plyOpenText`, `plyOpenBinary` and `plyInput`; `plyDecodeText`, `plyEncodeText` and `plyLineEnd` are the encodings and newline handlings of ADR 0010; `plyExists`, `plyIsDirectory`, `plyRemove`, `plyMakeDirectory`, `plyRemoveDirectory`, `plyListDirectory`, `plyFileSize`, `plyModified`, `plyRename` and `plyWorkingDirectory` are the operations on a path; `plyFailed` panics with a `plyFileError` of the kind `plyFailureKind` tells, which `plyIoKind` and `plyIoPath` read. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Streams.cs` | A read of `io.Reader` may bring nothing before the end, tells the end by an error and may do both at once, and `io` has no length and no close that may be repeated (#4594): `plyReadStream`, `plyStreamLength`, `plyCloseStream` and the others of a stream of bytes |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Regex.cs` | Go's `regexp` has no look around and no backreference, matches code points and keeps other captures of a repetition, and the IR has no type for a pattern in steps (#4557): `plyRegexExec` finds the first match of a pattern in the canonical form with its groups, over UTF-16 code units, as ECMA-262 §22.2.2 defines it but for the captures .NET keeps; `plyRegex`, `plyRegexStep` and `plyRegexUndo` are its types, `plyRegexes` holds the patterns read. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Xml.cs` | Go's `encoding/xml` gives a CDATA section as text, reads no declaration of a DTD and lets an attribute be written twice, and the IR has no type for a parsed tree of a library (#4861): `plyParseXml` and `plyParseXmlBytes` parse a text and its bytes as XML 1.0 and Namespaces in XML 1.0 define it; `plyXmlDocument`, `plyXmlNode` and `plyXmlAttribute` are the tree, `plyXmlParser` with `plyXmlEntity`, `plyXmlDeclared` and `plyXmlError` the parser, `plyXmlText` and `plyXmlEncoding` find the encoding. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Search.cs` | Go's `strings` finds the same text in UTF-8 and gives its position in bytes (#3053): `plyIndexText`, `plyIndexTextFrom`, `plyLastIndexText` and `plyLastIndexTextFrom` count it in UTF-16 code units. `plyReplaceText` traps for an empty needle, `plySplitText` cuts at a limit where `SplitN` keeps the rest, `plyEcmaSpace` is ECMA-262's white space, `plyPadding` with `plyPadStart` and `plyPadEnd` fills up to a width in code units, `plyCodePointAt` and `plyCodePointUnits` read a code point, `plyTextOfUnits` and `plyTextOfUnitRange` make a string of code units; half of a surrogate pair is a panic where `utf16.Decode` gives U+FFFD. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Numbers.cs` | Go's `strconv` computes the numbers, but its grammar and its layout are neither .NET's nor ECMA-262's: `plyParseInt`, `plyParseUint`, `plyParseFloat`, `plyParseNumberEcma` and `plyParseFloatEcma` test the form of the text over the bytes of a Go `string`, `plyFormatDotNet` lays the shortest digits out, `plyFormatVisualBasic` 15 or 7 of them as oleaut32 does (#4560), `plyRoundDigits` and `plyRoundDigits32` round to digits below .NET's limit (#4561); `plyUpperRune` corrects two characters of Go's `unicode.ToUpper` for names of enums (#3734, #3735) |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Sequences.cs` | Go's sequences are functions that start anew for every loop, and the IR has no operation for either gap: `plySinglePass<T>` keeps one enumeration of `iter.Pull` for all loops over it, as a generator object is, and stops it where a loop leaves; `plyValues<T>` is `slices.Values`, which Go has from 1.23 on (#3686). A cursor is one position between statements, for which Go has no type either: `plyCursor<T>` with the value of its last step, opened by `plyOpenCursor<T>` on a sequence (`iter.Pull`) and by `plyOpenSlice<T>` on an array, and `plyRemaining<T>`, the loop over what is left that closes it (#4454). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Text.cs` | A Go `string` holds UTF-8 where the IR counts UTF-16 code units, and the IR has no type for that representation: `plyUTF16Len` and `plyCodeUnitAt` count them over its runes. A string that may be `null` is a `*string`, whose `==` compares addresses: `plyEqualText` compares two of them (#2965), `plyEmptyTexts` makes an array of them whose elements are empty, not `nil` (#3123). `plySubstring`, `plySubstringFrom` and `plyUTF16Offset` cut a string at the byte its code units end at, `plyUnitText` makes the string of one, each with a panic in place of half a surrogate pair, `plyCompareText` orders by code units where Go orders by code points, and `plyRepeat` tests the count of `strings.Repeat` (#2994). `plySplitPairs` gives `regexp`, which matches code points, a text with a character for each code unit (#4689). ECMA-262's numbers are written with what Go's `strconv` and `math` offer: `plyFormatEcma`, `plyParseIntEcma` with `plyEcmaDigit`, and `plyToInt32`, since Go leaves the conversion of a number outside the range to the implementation (#2933); such a number is the business of `plyToInt32Far`, so that the compiler inlines the other one (#3958). `plyPadZeros` puts zeros between a sign and the digits, `plyFixedEcma` takes a tie up where `strconv.FormatFloat` takes the even digit and `plyFixedDotNet` names the infinities as .NET does (#3073). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Views.cs` | A view is a Go slice, whose own operations are no exact form of the IR's: a slice expression reaches up to the capacity, `copy` moves what fits and `==` tells a NaN from a NaN, so `plySlice<T>`, `plySliceFrom<T>`, `plyCopy<T>`, `plyTryCopy<T>` and `plySlicesEqual<T>` test first; `plyFill<T>` is the loop Go has no function for; `plyLoadLittle<T>` and its kin are `encoding/binary` behind the range test, `plyView<T>As<U>` the copy that stands for a reinterpretation without `unsafe` (#2950). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Exceptions.cs` | Go has no `try`: `recover` stops a panic only in a function a `defer` runs, and gives whatever the panic was given. `plyTry` is that function, which gives the panic as an `error`; `plyNotNilError` stands in front of a `panic` whose error may be `nil`, where the IR traps (#3032). `plyAt` gives the address of an element of a list and panics outside it with a text Go does not use for an array, in a module that tells the two apart (#4753). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Slots.cs` | .NET's dictionaries put a new key into the slot freed last and show it in a loop, and the IR has no type for that representation: `plySlotMap` with its `plySlot` keeps the slots in a slice, for a map a module walks and removes from (#4441). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.HashMaps.cs` | The JVM's `HashMap` shows the order of its buckets in a loop, and the IR has no type for that representation: `plyHashMap` with its `plyHashEntry` is the table, `plyNewHashMap` makes one of a capacity, and `plyHashInt8`, `plyHashInt16`, `plyHashInt32`, `plyHashInt64`, `plyHashBool` and `plyHashString` are Java's hashes of the keys (#4578). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.ValueMaps.cs` | Go's `map` compares a pointer by identity, and the IR has no type for a table that asks the equality of a class (#4665): `plyValueMap` with its `plyValueEntry` finds a key by a digest and then by that equality, `plyValueHashMap` and `plyNewValueHashMap` are the table of the JVM with it, `plyKeyBits` and `plyKeyHeld` make a part of a digest, and `plyHashUint16`, `plyHashFloat32`, `plyHashFloat64` and `plyHashHeld` are the Java hashes of the parts of a key. |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.Maps.cs` | Go's `map` gives the zero value for a missing key, says nothing of what an insertion or removal found, has no order and never finds a NaN again, and the IR has no type for that representation: `plyMapGet`, `plyMapFind`, `plyMapHas`, `plyMapAdd`, `plyMapTryAdd` and `plyMapRemove` ask it with the second result of a lookup; `plyOrderedMap` with its `plyEntry` links the entries in the order of insertion (#3088). `plyOptionalKey` is a key that may be absent, which Go compares by what it holds and not by its pointer; `plyOptionalKeyOf` makes one and `plyHashOptional` gives its Java hash (#4894). |
| `Polypiler.Core.Backends.Go/Helpers/GoHelpers.BigInts.cs` | `math/big` has the operations of `bigint`, but leaves `Int64` and `Uint64` of a value outside their range undefined, so `plyBigLow` reads the low 64 bits from the words and `plyBigTo<T>` asks for the range first; its shift counts are unsigned where the IR's `plyBigLsh`, `plyBigRsh` go the other way below zero; the conversions of a double, `plyBigToFloat64` and `plyBigFromFloat64`, are methods of `big.Float` with two results that panic on a NaN, where a double below 2^63 needs only an `int64`; Go leaves the conversion of a double outside `int64` to the implementation, so `plyFloatLow64` takes the low 64 bits of a larger one from its significand (#4329); `plyBigOf` makes a constant beyond 64 bits from its digits, `plyNewBigs` an array of zeros where `make` leaves `nil` (#3010). |
| `Polypiler.Core.Backends.Cpp/CppHelpers.cs`, `HostRandom` to `HostMonotonicClock` | Random numbers and the clocks of the host where C++ takes more than one call (#3244), operations no other of the IR can express: `ply_random` gives the upper 53 bits of a `std::mt19937_64` per thread, seeded from `std::random_device`, since `std::generate_canonical` may give 1; `ply_secure_bytes` fills a vector from `std::random_device`, which is the source of the system in libstdc++, libc++ and Microsoft's library, though the standard leaves that to the library; `ply_wall_clock` and `ply_monotonic_clock` count nanoseconds of `system_clock` and `steady_clock`. The sleep is `std::this_thread::sleep_for` itself. |

Outside the folders the emitters keep a few more of the same kind: the C# `Throw<T>` of a throw
expression before C# 7, the C# `SinglePass<T>` that makes the one cursor of an iterator a sequence
enumerated once (a `yield return` over an `IEnumerator<T>`, which the IR has no type for), the
JavaScript `$sameValueZero` and `$compare` of the generic equality and order, and the Rust spelling
functions, built as trees by the emitter: `ply_div_<t>` and `ply_rem_<t>`, the IR's division with its
traps named as every generated panic is, `ply_f2i_trap_<t>`, the checked conversion from floating
point Rust has no method for, `ply_rs_f2i_wrap_<t>`, the wrapping one of ECMA-262's `ToInt32`, `ply_i2i_trap_<from>_<to>`, the checked narrowing below Rust 1.34, and
`ply_range`, `ply_copy` and `ply_copy_within`, the range of a copy or an endian access checked before
anything is read or written, which a slice's own panics would report as an overflow or not at all.
Under the trap policy `result` these return a `Result` instead of panicking, and `ply_trap(class)` makes
the exception a trap of a class throws, with the class's default message (ADR 0008).

## Runtime synthesis

**Status:** decided by [ADR 0301](../adr/0301-runtime-synthesis.md); the first feature is implemented.
The integer arithmetic of 32 and 64 bits over narrow limbs is the runtime library
`Polypiler.Core.IR/Helpers/Runtime/IntegerLimbs.cs`, generic in the limb width, which
`NarrowIntegerLibrary` legalizes into ([#2233](https://github.com/Hawkynt/Polypiler/issues/2233),
[O0075](../optimizations/O0075-wide-integer-legalization.md#narrow-limbs)); the C# test profile `narrow8`
(.NET 10 with integer arithmetic on bytes only) runs it end to end. The DOS Batch profile `dos622`
computes all its integer arithmetic with it at the limb width 4
([#2234](https://github.com/Hawkynt/Polypiler/issues/2234)), over the nibble table lookups that
[ADR 0303](../adr/0303-batch-runtime-primitives.md) makes its primitives; `DosBatchEmitter.Legalize`
brings the profile onto the shared path, and the helpers live in overlay frames so that the environment
stays within 32 KB. The primitives such a profile writes itself are the limb access `Limb` and
`WithLimb`, the operations whose operands and result lie within a byte, the equality of two words, and
the conversions that only move limbs.

The library above replaces an *operation* the profile lacks. A *feature* the profile lacks - classes
and dispatch, closures, exceptions, coroutines, allocation, integers wider than the target's,
arbitrary-precision integers, soft floating point, pointers, dynamic typing - is synthesized by the
middle end too, never written by a backend. Legalization takes the features a module needs and gives
each the first outcome that applies: **native** (the profile has it), **eliminated** (a proof shows it
is not observable: no escape, no type test, one implementation), **synthesized** (the runtime library
`Polypiler.Core.IR/Helpers/Runtime`, beside `Operations`, implements it in IR over the profile's
primitives), **emulated** (a rung of the fallback ladder, reported as such) or **refused** with the
backend's capability diagnostic. A synthesized feature keeps the source semantics exactly; one that
cannot be synthesized exactly is refused, never approximated. The synthesized functions are IR, so
inlining, folding, unrolling and dead-code removal make them the minimal runtime of the program.

A backend declares four things per profile and writes no feature logic:

| Declaration | What it states |
| --- | --- |
| Primitives (`IBackendPrimitives`) | the operations of the IR it computes natively, with their types |
| Representations | how a value of each IR type is stored and moved |
| Costs | `spec/targets/<language>/<profile>/cost.yaml` ([targets](TARGETS.md)) |
| Output conventions | line length, identifiers, labels, file layout, encoding |

The rule of [helpers that stay with a backend](#helpers-that-stay-with-a-backend) is unchanged: code
that manipulates the target's own representation stays with the backend. The test is whether the
helper could be written in IR over the primitives; if it could, it belongs to the library. The DOS
Batch runtime, family by family, is the worked example of the record.

## Target passes

A pass implements `ITargetPass<TTree, TProfile>` (`Polypiler.Core.Optimize.Target`): an optimization
number `Id`, a `Name` and `Run(tree, profile, applied)`, which returns the rewritten tree and reports
every change. `TargetPipeline` runs the passes in table order, skips those `--disable-opt` names and
runs none at `--opt none`; `--explain-opt` writes every change as a note, as it does for the IR rules,
with which the passes share one namespace of numbers. A pass never prints and never re-parses.

| Number | Pass | What it does |
| --- | --- | --- |
| [O0500](../optimizations/O0500-target-helper-inlining.md) | helper inlining | a call of a single-expression helper becomes its body where the cost rule says so |
| [O0501](../optimizations/O0501-target-unused-declaration-removal.md) | unused declaration removal | a helper or private constant nothing names any more is removed; in Python also an `import` nothing uses; in Kotlin a helper function |
| [O0502](../optimizations/O0502-target-mask-simplification.md) | mask simplification | Python: under a mask `& (2^n - 1)` a signed conversion or a mask that keeps the low `n` bits of `+ - * & \| ^ ~` or of what `<<` shifts is dropped |
| [O0503](../optimizations/O0503-target-region-release.md) | region release | PowerBASIC: a procedure whose allocations all die with its call sets the tops of the pools back at every exit; the writer does it while it builds the tree, from `AllocationEscape` |

The emitter declares only the helpers the code calls (and those they call); a function legalization
copied in from the library is a helper to these passes as well. O0501 removes what later passes made
unused. Most helpers are inlined before, in the IR, by [O0006](../optimizations/O0006-inlining.md),
which is not limited to one expression; O0500 takes what O0006 left - a call it was told not to inline,
a helper over its budget whose body is one expression.

### Adding a pass

1. Take a number of the "Target emission" family of the [catalog](../optimizations/README.md), write
   its page and tick it.
2. Implement `ITargetPass` for each backend it applies to and add it to the backend's pipeline in the
   order it must run.
3. Test it test-first on hand-built trees and on fixtures, both with it on and off; with `--opt none`
   the golden outputs (`tests/fixtures/backend/golden`) must not change.

## Checks

- **Golden outputs:** every source of `tests/fixtures/prototype` in every profile, module format,
  namespace form and floating-point mode, as the emitters wrote them before the trees, recorded by
  `dotnet test Polypiler.Tests -c Release --filter "FullyQualifiedName~GoldenOutputRecorder"`; with
  `--opt none` the backends must reproduce every byte (`GoldenOutputTests`).
- **Parse-back:** every generated file is parsed by Roslyn at the profile's language version and by
  Acornima at the profile's ECMAScript version, read into the tree and compared with the tree it was
  printed from, parentheses and layout aside (`ParseBackTests`). Every prototype source translated to
  Python in its oldest and its newest profile is read back by `PythonSyntaxReader` and compared the
  same way (`PythonParseBackTests`); CPython itself runs the generated modules in the differential
  tests of the Python/Perl layer. Kotlin in its oldest and its newest profile is read back by
  `KotlinSyntaxReader` into a tree that prints the same text (`KotlinParseBackTests`); `kotlinc` with
  warnings as errors compiles and the JDK runs the generated files in the differential tests of the
  Kotlin/Java layer (`KotlinDifferentialTests`).

## Locals of the JVM backend

A local is written where it gets its value, as javac does it. The method starts with a zero or `null`
only for a local that some path the verifier follows reads before it writes it, such as one written in
one branch and read under the same condition later ([#3119](https://github.com/Hawkynt/Polypiler/issues/3119)).
`JvmCodeBuilder.Assignment.cs` finds both from the emitted instructions, handlers included; a stack map
frame has `top` for a local that is not written on every path to it.

## Bounds of values in the JVM backend

The JVM has signed integers only, so an unsigned comparison or division is a call, a byte is masked and
a signed quotient is checked for the minimum by -1. The backend writes these only where the operands
need them ([#3133](https://github.com/Hawkynt/Polypiler/issues/3133)). `JvmValueBounds.cs` gives the
largest value of an integer expression that is never negative, from its operands and, for a local, from
every value written to it in the method:

| Construct | Where the bounds allow it | Else |
| --- | --- | --- |
| `<`, `<=`, `>`, `>=` of unsigned integers | `if_icmp<cond>`, `lcmp` | `compareUnsigned` |
| `/`, `%` of unsigned integers | `idiv`, `irem`, `ldiv`, `lrem` | by a constant as below, else `divideUnsigned`, `remainderUnsigned` |
| `/`, `%` of signed integers | `idiv`, `irem`, `ldiv`, `lrem` | the check for overflow first |
| unsigned to a wider integer or a float | `i2l`, `i2d`, `l2d` | the mask, the two halves |
| to a narrower integer | nothing, `l2i` | the mask, `i2b`, `i2s`, `i2c`, the check of a trap |

HotSpot multiplies where `ldiv` has a constant divisor, but compiles `Integer.remainderUnsigned` to a division of the
processor. So an unsigned number divided by a constant is written without the library
([#4279](https://github.com/Hawkynt/Polypiler/issues/4279)): `x / 8` is `x >>> 3`, `x % 8` is `x & 7`, and a `u32` by any
other constant below 2<sup>31</sup> is a division of `long`, `(int)((x & 0xFFFFFFFFL) % 65521)`. A larger constant, and
one of `u64` that is no power of two, stays with the library.

A remainder by a constant `c` takes no division where the dividend is small and never negative
([#4748](https://github.com/Hawkynt/Polypiler/issues/4748)). In `a = (a + data[i]) % 255` the sum is at most 509, so that
one subtraction gives the remainder:

| Largest dividend | Written |
| --- | --- |
| below `c` | the dividend |
| any, `c` a power of two | `x & (c - 1)` |
| below `2c` | `x >= c ? x - c : x` |
| below `3c` | the same twice |
| of 64 bits, below 2<sup>63</sup> | `lrem`, for `u64` too |

HotSpot multiplies twice, shifts and corrects the sign for `x % 255`, and in a checksum every byte waits for the sum before
it: Fletcher-16 takes 1.4 ns a byte this way and 5.0 ns with `irem` (jdk 27). `JvmDividends` asks the range analysis what
holds in front of the statement, so `a += v; a %= 65521;` counts as well. It knows nothing of the condition of a loop, the
filter of a handler, a statement that writes a variable inside of an expression, a variable a closure or a pointer leads
to, and the body of a closure that captures.

A `u8` local in a slot holds 0 to 255 and is loaded without a mask. A parameter, an element, a field, a
result and a local other code writes too have the bound of their type.

A value is written under the conditions of the loops and the `if`s around it
([#3687](https://github.com/Hawkynt/Polypiler/issues/3687)): in the body of `while (i < 8)`, up to the first
statement that writes `i`, `i` is at most 7, so `i = i + 1` gives at most 8 and `i` is never negative. An index
`r * 8L + c` of two such counters fits an `int` and is computed as one, without `Math.toIntExact`. Below a
limit nothing is known of, `i < n`, `i + 1` does not wrap around, but `i * 4L` may leave `int` and keeps its
check. A local has one bound for the whole method. A counter that runs down, one written before its step, and
what an `else`, a `do` or a condition with `||` says have none of this.

`Range` gives the smallest value too, for what may be negative
([#3731](https://github.com/Hawkynt/Polypiler/issues/3731)): from the operands of `+`, `-`, `*`, a negation, `%`, a
quotient and a right shift by a constant, a conversion and a choice. `(i & 15) - 8` is -8 to 7, `x % 5` is -4 to 4. The
check for overflow of a signed quotient and the one of a conversion that traps are left out where the range excludes
them.

## Low words of 64-bit arithmetic in the JVM backend

An index of JavaScript is computed as an `i64` and cut to 32 bits for the access. The low word of a sum, a
difference, a product, a bit operation, a negation and a left shift by less than 32 depends on the low
words of the operands only, so `JvmEmitter.LowWords.cs` computes `(int) (i * 4L + 1L)` as `i * 4 + 1`
([#3259](https://github.com/Hawkynt/Polypiler/issues/3259)). That needs a conversion that wraps, or an
operand the bounds above prove to fit. A quotient, a remainder and a right shift depend on the high words too: they are
computed on `int` where the range of each operand is within `int`
([#3731](https://github.com/Hawkynt/Polypiler/issues/3731)). `(int) ((x + 4L) % 5L)` of a counter `x` below 5 is
`(x + 4) % 5`; `(n + 1L) % 5L` of any `n` stays on `long`, as `n + 1` may leave `int`, and so does a quotient that may be
the smallest `int` by -1. Whatever may trap stays on `long` and is cut by `l2i`, as is an operation of two such values:
one `ladd` and one `l2i` are fewer than two `l2i` and an `iadd`. Two 64-bit integers that fit an `int`, and that no
`l2i` is needed for, are compared as `int`s: `(i + 1L) % 4L == 0L` is `irem` and `ifne`.

## Steps of a variable in the JVM backend

`i++` of an `i32` or `u32` in a slot of the method is one `iinc`, and so is `x = x + c`, `c + x` or `x - c`
where 16 bits hold the constant ([#3308](https://github.com/Hawkynt/Polypiler/issues/3308),
`JvmEmitter.Steps.cs`). The value of the step is loaded before it or behind it, and not at all where
nobody reads it:

| Source | Instructions |
| --- | --- |
| `i++;` | `iinc i, 1` |
| `data[i++]` | `aload data`, `iload i`, `iinc i, 1`, `baload` |
| `x -= 1000` | `iinc_w x, -1000` |
| `n++` of an `i64` | `lload n`, `lconst_1`, `ladd`, `lstore n` |

A step that traps is computed and checked first and stored behind the check, so a handler finds the variable
as it was. A variable a closure shares or a reference leads to is no slot: it is read, stepped and written.

An element and a global step on the operand stack ([#3530](https://github.com/Hawkynt/Polypiler/issues/3530)), the way
`javac` writes them, so a decoder that reads `data[pos++]` with a `ref int pos`, an `int[1]` on the JVM, stays short.
The array and the index are evaluated once, and a value nobody reads is not copied:

| Source | Instructions |
| --- | --- |
| `at[0]++;` | `aload at`, `iconst_0`, `dup2`, `iaload`, `iconst_1`, `iadd`, `iastore` |
| `data[at[0]++]` | the same with `dup_x2` behind `iaload` for the old value |
| `++at[0]`, read | the same with `dup_x2` behind `iadd` for the new value |
| `total++` of a global, read | `getstatic`, `dup`, `iconst_1`, `iadd`, `putstatic` |

A `long` or `double` is copied with `dup2_x2`, or `dup2` where it is a global. An element of a view is read and written
with the `get` and `set` of its class ([#3535](https://github.com/Hawkynt/Polypiler/issues/3535)).

## Array lengths in the JVM backend

The IR traps on a negative array length. The test stands only where the length may be negative
([#3529](https://github.com/Hawkynt/Polypiler/issues/3529), `EmitArrayLength` in `JvmEmitter.Codegen.cs`): `JvmValueBounds`
knows it is not for a constant, the length of an array, text or list, an unsigned number of up to 16 bits, a mask,
and a variable that only gets such values. `new byte[16]` is `bipush 16`, `newarray byte`. Any other length is
tested on the operand stack with `dup` and `ifge`, in front of the allocation. A `stackalloc` follows the same rule.

## Decided conditions in the JVM backend

A frontend gives a constant for a test the types decide, `if (data == null)` of a list that is always there.
The JVM backend neither loads nor tests it and writes only the side that runs
([#3517](https://github.com/Hawkynt/Polypiler/issues/3517), `Decided` in `JvmEmitter.Conditions.cs`), because
HotSpot counts the bytes of a method, dead ones too, when it decides what to inline:

| Condition | Code |
| --- | --- |
| a constant, `!`, `&&` and `\|\|` of constants | none |
| `x && true`, `x \|\| false` | that of `x` |
| `x && false`, `x \|\| true`, `x` pure | none |
| `x() && false`, `x() \|\| true` | `x()` runs and its value is dropped |

It holds for `if`, `?:`, the loops, the filter of a handler and a condition kept as a value. A comparison of two
constants is left to O0001.

## Views in the JVM backend

A view is an object of the class `<Module>$Span_<E>`, an array, the first element and a length, one class for
each number type of the JVM. What the module does with a view is a call of a method of that class
([#3279](https://github.com/Hawkynt/Polypiler/issues/3279)): `get` and `set`, `slice` and the static `of`,
`copyTo`, `tryCopyTo`, `fill`, `contentEquals` and `toArray`, `getVolatile` and `setVolatile`, and for words of
a view of bytes `getShortLE` to `setLongBE`. `JvmEmitter.Views.cs` writes a method when its first call is
written, so a class has only those its module uses. A view that may be null, as a typed array of JavaScript a variable
keeps, is a reference to that class, null for none, and in no box
([#4110](https://github.com/Hawkynt/Polypiler/issues/4110)).

The checks lie inside the methods. HotSpot inlines every method of up to 35 bytes, which `get` and `set` keep
to, and a hot one of up to 325; it never compiles one of 8,000 bytes or more, which a function reached when
every access was written out in place. The view, the index and the value are computed before the call and so
before the check, as in .NET.

A word at the start of a slice made for it, `ReadUInt64LittleEndian(data[at..])`, is `data.getLongLE(at)` without
the slice ([#4831](https://github.com/Hawkynt/Polypiler/issues/4831)): the slice and the word check together that the
word lies in the view, and both throw the same exception. So is one of `data.Slice(at, 8)`, whose length is the
size of the word. The slice is made where it has another length, where the word is not at its start, and for a word
written whose value has an effect or may throw, since the slice fails before that value is computed.

A local span over a whole new array needs no such object ([#3736](https://github.com/Hawkynt/Polypiler/issues/3736)):
`JvmWholeViews` makes `Span<int> t = stackalloc int[64]` an `int[]`, so `t[i]` is `iaload`, `t.Length` is
`arraylength` and `t.Fill(v)` is `Arrays.fill`. Every value of the local has to be a `stackalloc`, a new array, a
list of elements or a choice between such, and no closure may capture it. Where something asks for the view as a
whole too - a call, a copy, a comparison, a word of bytes - the one view of the array is made beside it
([#4282](https://github.com/Hawkynt/Polypiler/issues/4282)): `t[i]` is still `iaload`, and `Round(t)` passes the view.
A local that is only handed on stays a view. A slice of the array is a view as before. The exceptions are
those of the view.

`Round(Span<int> p)` takes an `int[]` where every call gives it all of such an array
([#4384](https://github.com/Hawkynt/Polypiler/issues/4384)), and the caller then makes no view for it. The function has to
be one only calls in functions of the module reach - not public, no method, no function value, not called in a closure -
and may ask `p` only for its elements, its length, a fill or a part, or hand it on to another such parameter. One call
with a slice or with a span of somebody else keeps the view for all.

## The length of a match in the JVM backend

`while (n < max && a[x + n] == b[y + n]) ++n` is the inner loop of an LZ compressor, and HotSpot does not vectorize a
loop that leaves on data. In front of it the backend writes a call
([#4909](https://github.com/Hawkynt/Polypiler/issues/4909)), `more = $matching_LL(a, x, b, y, n, max)`, which compares
words of eight bytes as long as they lie in both sides and below `max` and returns how many bytes more are equal. Where a
word differs, the exclusive or of both has the first such byte; the method returns the complement then, and the
loop is skipped. Otherwise the loop stays as it is: it does the last bytes, and it throws for an index outside, so nothing
has to be proven about the bounds. The two letters name what holds the bytes, an array, a view or a list; there is one
method for each pair the module has.

The first word is compared in front of the loop over the others, since most candidates of a compressor differ in it. Where
every pass of the nearest loop around the match ends by moving `x` or `y` by one, a search through a whole window, nearly
every place differs in its first byte, and `$matching_LL_scan` compares that byte alone before the word. Candidates from a table of
hashes seldom differ there, and for them this comparison costs more than it gives.

`JvmMatchLoop` reads the loop, a `while` or a `for`. Both sides have to hold bytes of one sign, `n` is an `i32` the loop adds
1 to and nothing else, and `x`, `y` and `max` have no effect and the same value in every pass; `x` and `y`
may not throw either, for the loop computes them only behind `n < max`. Java 8 has no `VarHandle`, and the loop
stays alone.

## Checked conversions of floats in the JVM backend

`d2i` and `d2l` saturate and give 0 for a NaN, and the JDK has no checked form for a `double`. A conversion
that traps, such as an index JavaScript computes with a fraction in sight, is a call of a static method of
the module, `$checked_i32(D)` for `i32`, one for each integer type the module converts to
([#3141](https://github.com/Hawkynt/Polypiler/issues/3141)). It compares with the two limits, so that a NaN
fails the first comparison, truncates, and throws the `ArithmeticException` otherwise. That of `i32` has less
than the 35 bytes up to which HotSpot inlines every method; `JvmEmitter.CheckedFloats.cs` writes them.

## Cipher known-answer tests of the JVM backend

`polypiler-tooling cipher kat --targets jvm` ([#2911](https://github.com/Hawkynt/Polypiler/issues/2911))
translates a Cipher algorithm file with `--to jvm` into `src/`, writes the driver `PolypilerKat.java`
(`Templates/PolypilerKat.java.txt`) and the vectors `kats.json` beside it and runs the driver with the
JDK of `JAVA_HOME`, else the `java` of `PATH`. Before the first vector it loads, verifies and
initializes every class of the jar: one the JVM refuses is reported as a translation that does not
build. What the driver reaches a translation through:

| What the vector does | What the driver uses |
| --- | --- |
| names its algorithm | an element of a list or an array a static field holds, whose field `name` or method `name()` is the name |
| makes the instance | `CreateInstance`, with or without the parameter `isInverse` |
| sets a property | the method of its name with one parameter, else the public field |
| calls a method | the public method of the name; of several, one per type a parameter has, that whose types take the recorded kinds, a type of its own before `Object`; the most derived one where two differ in the result only |
| gives a value | the declared type: primitives and their boxes with a range check, `String`, `BigInteger`, arrays, views (classes of the translation), lists, [lists of numbers](../reference/collections.md#jvm-backend) by their factory `of`, `null` for null and undefined |
| expects bytes | an array, a view, a list of numbers or a list of `Byte`, or of whole numbers from 0 to 255 |

A class file has `byte`, `int` and `long` for signed and unsigned integers alike, so these take the
numbers of both. It does not say what an `ArrayList` or an `Object` holds either: only where the
translation fails with a `ClassCastException` does the driver run the vector again, on a new instance,
with the next box or array the backend uses, at most 256 times. Whatever a translation throws fails its
vector alone. Each outcome is a line of `results.jsonl`, written when the vector is done: the vectors
before a hang keep theirs, the others are named as not run.

## Cipher known-answer tests of the C++ backend

`polypiler-tooling cipher kat --targets cpp` ([#3203](https://github.com/Hawkynt/Polypiler/issues/3203))
translates a Cipher algorithm file with `--to cpp` into `src/`, writes the driver `kat.cpp`
(`Templates/kat.cpp.txt`) and the vectors `kats.txt` beside it, builds them with the pinned g++
(`-std=c++20 -O2`) and runs the program. The driver includes the translated `.cpp` in front of every
other header: the registry is a variable of an unnamed namespace, and a header the translation forgets
is an error. C++ has no reflection, so `KatCpp` reads the classes, the variables and the spelling of
the members the vectors name from the translated files and lists them at the end of the driver;
templates do the rest. A spelling with a capital is a class or a type parameter and gives way to one in
lower case: the property `KeySize` is the field `key_size`, not the constructor of a class `KeySize`. What the driver reaches a translation through:

| What the vector does | What the driver uses |
| --- | --- |
| names its algorithm | an element of a sequence of `std::shared_ptr` a variable holds, itself or behind a `std::shared_ptr`, whose field `name`, method `name()` or `get_name()` is the name |
| makes the instance | `create_instance`, with or without the parameter `is_inverse` |
| sets a property | `set_x` where the class has `get_x` too or no field `x`, else the public field; where the type of the field does not take the value, `set_x` gets it, as a property with a setter alone may keep another type ([#4433](https://github.com/Hawkynt/Polypiler/issues/4433)) |
| calls a method | the public method whose name differs in case and underscores alone; for `setX` of a class that also has a property `x`, whose setter is `set_x`, the method `set_x_2` ([#3385](https://github.com/Hawkynt/Polypiler/issues/3385)) |
| gives a value | the declared type: `bool`, integers with a range check, `float`, `double`, `std::string`, `std::vector`, `std::array`, `std::span`, `std::optional`, `std::shared_ptr`, the first member of a `std::variant` that takes it, and for a recorded `bigint` the integer of any size the translation brings along ([#3375](https://github.com/Hawkynt/Polypiler/issues/3375)) |
| expects bytes | a sequence of whole numbers from 0 to 255 |

An exception fails its vector alone; a signal ends the program, and the vectors after it are named as
not run with the signal. The program limits its address space to 4 GiB. Each outcome is a line of
`results.jsonl`, written when the vector is done.

## `ToInt32` and `ToUint32` in the JVM backend

An `int` holds the bits of `i32` and `u32` alike, so both operations are a call of one static method of the
module, `$to_int32(D)` ([#3147](https://github.com/Hawkynt/Polypiler/issues/3147)): `d2l` and `l2i` below
2^63, the remainder by 2^32 first from there on. The remainder of an infinity and of a NaN is a NaN, which
`d2l` makes 0. `drem` is slow, since HotSpot has no instruction for it, and a word seldom needs it; the method
has less than the 35 bytes up to which HotSpot inlines every method. `JvmEmitter.EcmaIntegers.cs` writes it.
