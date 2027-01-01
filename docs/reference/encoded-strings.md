# Encoded strings

**Status:** implemented in the IR, the interpreter and the type registry ([#379](https://github.com/Hawkynt/Polypiler/issues/379)). No frontend produces these strings yet, and no backend writes them.

The length of `"né"` is 2 in C#, 3 in Rust and 2 in Python. In C# an index counts UTF-16 code units, in Rust UTF-8 bytes and in Python code points. BASIC strings are bytes.

A string type that does not say its encoding and its index unit translates such code into wrong offsets. So the IR has `string<enc>`:

- an immutable sequence of code units of an encoding;
- a value, never `null`;
- every index and every length states its unit.

The UTF-16 `str` of the prototype ([string operations](string-operations.md)) stays as it is.

`StringOpcodes` (`Polypiler.Core.IR/Strings`) holds the typing rules, `StringRules` the verifier's checks and `StringEvaluators` the meaning the interpreter runs. `Utf` decodes, encodes and validates the encodings.

## Types

| Type | Code unit | Well formed |
| --- | --- | --- |
| `string<ascii>` | `u8` | every unit below 0x80 |
| `string<latin1>` | `u8` | every sequence |
| `string<utf8>` | `u8` | the byte sequences of Table 3-7 of The Unicode Standard (D92) |
| `string<utf16le>` | `u16` | every surrogate in a high-low pair (D91) |

A type marked `[unvalidated]`, such as `string<utf16le>[unvalidated]`, holds the same units without the promise that they are well formed. A C# string can hold a lone surrogate, so it is `string<utf16le>[unvalidated]`.

`bytes` is an array of `u8`, not a string. Other encodings (PETSCII, EBCDIC, code pages) and transcoding arrive with #899.

The type registry spells the types `string<utf8>` and `string<utf16le,unvalidated>`, since a spelling has no brackets. `StringDescriptor` and `StringFamily` resolve them. The aliases are:

| Alias | Type |
| --- | --- |
| `csharp:string` | `string<utf16le,unvalidated>` |
| `rust:str` | `string<utf8>` |
| `python:str` | `string<utf8>`, indexed by scalar |

The interpreter carries a string as an `IrText`: the encoding and the code units, never a .NET `string`. A value crosses the boundary of `IrInterpreter.Call` as an `IrText` of the parameter's encoding. A parameter of a validated type takes only a well-formed value.

## Operations

Some arguments are `i32` constants that name a choice, and none of them has a default:

- **Unit:** 0 is code units, 1 is scalars.
- **Boundary:** 0 traps, 1 allows.
- **Policy:** 0 validates, 1 is lossy, 2 is unvalidated.

| Operation | Signature | Meaning | Trap |
| --- | --- | --- | --- |
| `StrLen` | `(string<e>, unit) → i32 \| u32 \| i64 \| u64` | the count of code units or of scalars | — |
| `StrAt` | `(string<e>, integer, unit) → u8 \| u16 \| u32` | the code unit (the encoding's unit type) or the scalar (`u32`) at the index | `IndexOutOfRange` outside `[0, length)` |
| `StrSlice` | `(string<e>, integer start, integer length, unit, boundary) → string<e>` | the units of the range | `IndexOutOfRange` outside the string; `InvalidCast` for a cut in code units inside a scalar when the boundary traps |
| `StrConcat` | `(string<e>, string<e>, …) → string<e>` | the units of every argument in order | — |
| `StrEq` | `(string<e>, string<e>) → bool` | the same units in the same order, without normalization | — |
| `StrCmp` | `(string<e>, string<e>) → i32` | -1, 0 or 1 by the first differing code unit, a proper prefix first | — |
| `StrFromUnits` | `(unit[], policy) → string<e>` | the units of an array, checked as the policy says | `InvalidCast` for ill-formed units under `validate` |
| `StrUnits` | `string<e> → unit[]` | a new array of the units | — |
| `StrFromScalar` | `integer → string<e>` | the units of one scalar | `InvalidCast` for a surrogate, a value above U+10FFFF, or one the encoding cannot hold (ASCII from U+0080, Latin-1 from U+0100) |
| `StrLiteral` | `(u16 constant, …) → string<e>` | a constant, one argument per code unit | — |

`StrConcat` shares its name with the concatenation of `str`. A node of it whose type is an encoded string is one of these operations.

### The types of the results

The type of a result follows from the arguments, and the verifier checks it:

- **`StrConcat`:** validated only when every argument is.
- **`StrSlice`:** of the unvalidated type when it cuts in code units and the boundary allows a cut inside a scalar.
- **`StrFromUnits`:** of the unvalidated type exactly under `unvalidated`.
- **Lossy:** only UTF-8 and UTF-16 can hold U+FFFD, so `lossy` is refused for ASCII and Latin-1.

### Scalars of a string that is not well formed

In a string that is not well formed, each *maximal subpart* of an ill-formed sequence (D93b) counts as one scalar, U+FFFD. `StrLen` and `StrAt` in scalars and `lossy` see the same segments.

A cut inside a well-formed sequence splits a scalar. A cut inside an ill-formed subpart does not, because nothing there was whole.

### Order

`StrCmp` compares code units as numbers. UTF-8 orders by scalar, as Rust and Python do. UTF-16 does not for supplementary characters, as C# does not. U+FF5E sorts after U+1F600 in `string<utf16le>` (0xFF5E > 0xD83D) and before it in `string<utf8>` (0xEF < 0xF0).

## Constants

A constant is written `string<utf8>("…")`. `StringOpcodes.Literal(type, body)` builds it and `StringLiterals.Parse` reads the body:

- **A character:** a scalar, encoded in the string's encoding.
- **`\u{1F600}`:** the scalar of one to six hexadecimal digits, encoded the same way.
- **`\xNN`:** one code unit as it is, so that an ill-formed constant can be written. UTF-16 takes four digits, `\xNNNN`.
- **`\\` and `\"`:** the backslash and the quote.

## Diagnostics

| Code | When |
| --- | --- |
| `PLY0172` | `StrConcat`, `StrEq` or `StrCmp` takes strings of two encodings: `'StrConcat' mixes strings of utf8 and utf16le; transcode first` |
| `PLY0173` | a constant of a validated type is ill formed: `string constant is not well-formed utf8 at code unit 0`, at the first unit of the first ill-formed subpart |
| `PLY0100` | any other ill-typed node: a unit, boundary or policy that is no constant naming one, a result type that does not follow, a code unit wider than the encoding's |

## Sources and oracles

The encodings are written from The Unicode Standard 16.0, ch. 3: D91 and D92, Table 3-7, and the U+FFFD substitution of maximal subparts (D93b, Table 3-8). This is rung 3 of the sourcing ladder.

The oracles are independent of that reading:

- **Rust:** `tests/fixtures/ir/string/twins.rs` prints the byte lengths, `chars`, slicing (which fails on a cut that is no char boundary), ordering, `String::from_utf8` and `String::from_utf8_lossy` of a fixed set of strings into `rust.expected`.
- **Python:** `twins.py` prints the scalar lengths, indices and order, `bytes.decode` with `errors="replace"`, Latin-1 and ASCII into `python.expected`.
- **C#:** .NET is the C# twin and runs in the test: `Length`, `EnumerateRunes`, the indexer, `string.CompareOrdinal`, and the strict and replacing `UnicodeEncoding`.
- **Fuzzing:** `fuzz.rs` checks 100,000 byte strings from SplitMix64 with seed 172 against `from_utf8` and `from_utf8_lossy`. `fuzz.expected` holds the count of valid strings and a hash of every line.
- **PowerBASIC:** the byte-string operations of `STRINGS.BAS` (PB-Compiler) run on `string<latin1>` and print the lines of `STRINGS.expected`.

`Polypiler.Tests/IR/StringTwinTests.cs` replays every recorded line through the interpreter. Its `ExternalInterop` tests run rustc and CPython again and compare their output with what is recorded.
