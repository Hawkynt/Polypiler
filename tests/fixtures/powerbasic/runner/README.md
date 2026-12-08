# PowerBASIC runner fixtures

The units the PowerBASIC runner (#248) compiles with the pinned PB-Compiler (`pbc`) and runs in DOSBox-X.
Every file was written by hand for this repository; none is taken from PB-Compiler.

| File | What it is for |
| --- | --- |
| `ADD16.BAS` | `Add16%`: 16-bit addition, which wraps without `-EO` (32767 + 1 is -32768) |
| `DIV16.BAS` | `Div16%`: integer division, run-time error 11 for a zero divisor |
| `ADLER.BAS` | `Adler&`: Adler-32 (RFC 1950, section 8.2) of a `STRING` |
| `EXT3.BAS` | `Ext3##`: a third of an integer as the ten bytes of an x87 extended value |
| `CONFORM.BAS` | `add???` and `div&`: the u32 and i32 operations of the runner conformance suite |
| `IDENT.BAS` | one identity function per row of the type table, and an empty `SUB` over an array |
| `TWICE.BAS` | `Twice%`: doubles a by-reference argument, for the `in` and `inout` modes |
| `DBL.BAS` | `Dbl`: a `SUB` that doubles an array in place |
| `RAISE.BAS` | `Raise%`: raises the run-time error its argument names |
| `HALT.BAS` | `Halt%`: ends the whole program with `SYSTEM` on 2 |
| `HANG.BAS` | `Hang%`: never returns |
| `LOOSE.BAS` | a `DECLARE` line without types, which the runner refuses to check a signature against |
| `BROKEN.BAS` | `PRINT 1 +`, which `pbc` rejects |

The vector files state their expectations by hand, each naming its source: the PowerBASIC rules of
`Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76:docs/DIALECTS.md` for the integer cases, the
published Adler-32 of "Wikipedia" (0x11E60398) and of the empty string (1), and 1/3 rounded to the nearest
64-bit significand for the extended value (significand `0xAAAAAAAAAAAAAAAB`, biased exponent `0x3FFD`).
PB-Compiler's own golden programs (`tests/ARITH.BAS`, `tests/UNSIGN.BAS` and their `.expected` files) and
its test library `tests/TESTLIB.BI` are read at the pin, not copied here.
