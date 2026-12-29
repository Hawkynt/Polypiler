---
name: Windows Batch
table: languages
order: 90
dialect: `cmd`, native Windows command extensions
reads: partial
writes: partial
sources: batch
targets: batch:cmd
---

# Windows Batch

Lifts closed Int32 scripts using the explicit SETLOCAL prologue,
decimal SET /A arithmetic (including `>>`,
`<<`,
`&`,
`|`,
`^`,
`~`,
and comma-separated assignments),
literal `FOR /L` numeric loops with single or parenthesized `SET /A` bodies (`%name%` snapshots at command entry and enabled `!name!` reads on execution),
static `CALL :label` with decimal arguments,
nested `SETLOCAL`/`ENDLOCAL`,
parenthesized command blocks and `&`/`&&` scoped return transfers,
numeric and quoted `IF`/`GOTO`/`ELSE` assignments,
two-stage `ECHO` pipes into the declared literal `FINDSTR /L /C:"…"` adapter (1–511-byte ASCII literals,
preserving stdout/status and parent environment boundaries),
`GOTO :label` / `GOTO :EOF`,
and `EXIT /B`;
its label graph goes through the shared structurer,
so `GOTO` loops come back as loops and ifs,
and a loop with two entries as one dispatch loop with `PLY4103` (info).
SET /A decimal literals must fit before unary negation and text-expanded operands must be proven to fit the same grammar.
Rejects ambient reads,
zero-step or overflowing `FOR /L` ranges,
recursion,
unmatched scopes,
unknown pipeline stages/flags,
and lines that can exceed cmd's 8,191-character limit.
Emits every supported module as a standalone pure-ASCII CRLF `cmd.exe` batch file (zero VBScript,
PowerShell,
or external scripting engines) through a single unified emitter using `SETLOCAL EnableExtensions EnableDelayedExpansion`,
`CALL :label` / `GOTO :EOF` subroutines with `%~1`–`%~9` + `SHIFT` parameters and `ENDLOCAL & SET` return propagation,
`_SP`-indexed frames for arbitrary recursion,
`_HID` environment-variable heap allocation for arrays/structs (value copy & structural equality)/classes/inheritance/virtual & interface dispatch/`is`/`as`/casts/statics/monomorphized generics (including split `hi:lo` 64-bit arithmetic and `IrGenericCompare`)/closures with capture cells/callbacks/enums (`ToString`/`IsDefined`/`Parse`/`HasFlag`/`GetNames`/`GetValues`) & optionals/collections (`List`/`Dictionary`/`HashSet`,
with opaque ordinal identities for static string keys under the [collection budget](../reference/collections.md#windows-batch-backend))/restartable iterators/LINQ/`try`/`catch`/`when`/`finally`/`using` unwinding/spans & bounded pointers (including view endian load/store and `Reinterpret`),
IEEE 754 `f32`/`f64` software floating-point arithmetic,
conversions,
rounding,
classification,
formatting,
parsing,
and legalized transcendental math via `Polypiler.Core.Legalize`,
base-32768 arbitrary-precision `BigInt` arithmetic/division/infinite two's-complement bitwise/shifts/conversions/formatting/parsing,
legalized integer/bit/byte/endian/CRC/shuffle intrinsics,
full ASCII string/radix-format/integer-parse intrinsics,
`START /B cmd /c` parallel workers with file-I/O barrier synchronization for `Task.WhenAll`,
and printable-ASCII `Console.WriteLine(string)` with interpolation;
traps report `PLY_BATCH_TRAP=<kind>` (status 97).
Round-trips closed integer kernels between C# and cmd.exe;
foreign P/Invoke (`[DllImport]`) is refused with `PLY2850`.
