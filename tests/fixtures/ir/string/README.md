# Encoded strings (#379)

The oracles of the encoded strings of the IR, `string<enc>`. The test that reads them is
`Polypiler.Tests/IR/StringTwinTests.cs` (`StringTests.cs` for the PowerBASIC lines); the page is
[docs/reference/encoded-strings.md](../../../../docs/reference/encoded-strings.md).

| File | What it is | Produced by |
| --- | --- | --- |
| `twins.rs` | The Rust twin: byte lengths, `chars`, slicing at char boundaries, order, equality, concatenation, `String::from_utf8` and `String::from_utf8_lossy` of a fixed set of strings | — |
| `rust.expected` | What `twins.rs` prints | rustc 1.100.1, `rustc --edition 2021 -O twins.rs` |
| `twins.py` | The Python twin: scalar lengths, indices and order, `bytes.decode` with `errors="replace"`, Latin-1 and ASCII | — |
| `python.expected` | What `twins.py` prints | CPython 3.14.10, `python3 -I -B -X utf8 twins.py` |
| `fuzz.rs` | The measurement: 100 000 byte strings of SplitMix64 (seed 172) against `from_utf8` and `from_utf8_lossy`; `--lines` prints every line | — |
| `fuzz.expected` | The count of strings, the count of valid ones and the FNV-1a 64 hash of every line | rustc 1.100.1, as above |
| `STRINGS.BAS`, `STRINGS.expected` | PowerBASIC's dynamic strings and what they print, from PB-Compiler (LGPL-3.0-or-later, see `THIRD-PARTY-NOTICE.PB-Compiler.txt`) | PB-Compiler |

The twins write byte strings in upper-case hexadecimal without separators, `-` for the empty one. The
tests of the category `ExternalInterop` build and run them again and compare their output with these
files; regenerate a file by running its twin as the table says.

`tests/idioms/STRINGS1.BAS` of PB-Compiler, which the issue names as well, is not copied: it has no
recorded output, and what it calls (`TALLY`, `EXTRACT$`, `REPLACE`, `MKI$`, `LSET`, …) is library
functions, not operations of the IR.
