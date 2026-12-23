# The classic Visual Basic frontend

**Status:** implemented for the classic dialect of VB6 and VBA standard modules
([#1090](https://github.com/Hawkynt/Polypiler/issues/1090), with the classic parts of
[#1094](https://github.com/Hawkynt/Polypiler/issues/1094), [#1091](https://github.com/Hawkynt/Polypiler/issues/1091),
[#1092](https://github.com/Hawkynt/Polypiler/issues/1092), [#1093](https://github.com/Hawkynt/Polypiler/issues/1093) and
[#1095](https://github.com/Hawkynt/Polypiler/issues/1095)), `Variant` ([#1556](https://github.com/Hawkynt/Polypiler/issues/1556)),
its inference across the module ([#1564](https://github.com/Hawkynt/Polypiler/issues/1564)), typed by the shared framework
([#1591](https://github.com/Hawkynt/Polypiler/issues/1591), [ADR 0300](../adr/0300-static-types-first.md)), the locale
([#1565](https://github.com/Hawkynt/Polypiler/issues/1565)), `Currency` and `Date` ([#1566](https://github.com/Hawkynt/Polypiler/issues/1566))
and bitwise `Variant`s and `Variant` arrays ([#1567](https://github.com/Hawkynt/Polypiler/issues/1567)), its oracle LibreOffice Basic in VBA mode
([ADR 2600](../adr/2600-classic-visual-basic-oracle.md)). Related: [classic Visual Basic backend](VISUALBASIC-BACKEND.md) ·
[import differences](../reference/import-differences.md) · [variants](../reference/variants.md).

`polypiler translate <file>.bas --from visualbasic --to <target> --output <directory> [--vb-locale <locale>] [--vb-dialect <dialect>]`
imports one standard module; its name is the `Attribute VB_Name`, or the file name. `--vb-locale`
(`VisualBasicImportOptions.Locale`) states the regional settings the module runs under - `en-US`
(the default, the separators of the invariant culture), `en-GB`, `de-DE` or `fr-FR` - whose decimal
separator `CStr` writes and `CDbl` reads and whose digit group separator `CDbl` skips.

The classic language itself - the lexer, the parser generated from `vba.pgram`, the lowering with its
`Variant`, locale, `Currency` and `Date` helpers, `VbaType` and the semantics table `VbaSemantics` - is
the component `Polypiler.Core.Languages.VisualBasic` ([#1633](https://github.com/Hawkynt/Polypiler/issues/1633)),
which this frontend and the [VBScript frontend](VBSCRIPT-FRONTEND.md) share: `tooling/ci/module-rules.yaml`
puts it at layer 5, beside `Polypiler.Core.Optimize`, whose de-dynamicization it uses, and lets no
frontend reference another. A frontend gives it the descriptors it reports refusals with
(`VbaReporting`); the namespaces are those of the frontend it came from, so that the generated parser
and the public `VisualBasicLocale` stay as they were. VB.NET's lowerer stays in the frontend.

The VBScript frontend is the component's only other caller, and since its own lowering was removed
([#1592](https://github.com/Hawkynt/Polypiler/issues/1592)) every script goes through `VbaLowerer`
with `Script` set. The script mode adds what VBScript has and a standard module does not: classes
(`VbaClassDeclaration`, fields, methods, `Property Get`/`Let`/`Set`, `Class_Initialize`), `New`,
`Set`, `Nothing`, `Is` and `Me`, objects in a `Variant` (the IR's object tag) with members bound
statically where the typing proves the class and looked up when they run where it does not, `For Each`
over any array value (`VbaForEach`, a holder and a counter of its own), `For` bounds of text or
`Empty` with the counter widened to the widest kind of the bounds and 94 for a `Null` one, top-level code as `Sub Main`, and a module of constants alone. A standard module keeps
refusing classes, `Set` and `For Each` as below.

## Pipeline

```mermaid
flowchart LR
  S[.bas source] --> X[VbaLexer: tokens]
  X --> P[VbaParser, generated from vba.pgram: syntax tree]
  P --> D[Declarations: types, enums, constants, globals, signatures]
  D --> A[VbaLowerer: every Variant dynamic]
  A --> F[DeDynamicize.Typing: typed locals, loop heads, clones]
  F --> L[VbaLowerer: the typing written, procedures, error handling]
  L --> H[Helpers written in the subset, lowered raw]
  H --> V[IrVerifier]
  V --> M[IR module]
```

## Parsing

The parser is generated from a grammar (ADR 1000, [grammars](GRAMMARS.md), #1612):
`Polypiler.Core.Languages.VisualBasic/Parsing/vba.pgram` writes the module bodies, procedures,
statements and expressions of [MS-VBAL] section 5 with the operator precedence of 5.6.9;
`polypiler-tooling grammar generate` makes `VbaParser.g.cs` of it. The grammars found elsewhere (ANTLR
`grammars-v4/vba`, Rubberduck) are GPL-3.0 and were not used, not even read as code (ADR 2600). The
lexer, `VbaLexer.cs`, stays written by hand as the token source, as ADR 1000 decision 3 keeps lexers
that carry context: it reads keywords in any case, ` _` continuations, `:` between statements, `'` and
`Rem` comments, the type characters of names and literals (`%`, `&`, `^`, `!`, `#`, `$`, `@`), `&H` and
`&O` literals and date literals, the whole module before the parser starts, so that a lexical error
anywhere is reported before every syntax error. `VbaParser.cs` is the hand-written half: the tokens the
grammar reads by method (a name that is no reserved word, a line number, a comparison), the hook of a
single-line `If` (in which `Else` ends a statement), the decision of a call statement on the
expression it starts with (`F (a) + 1, b` passes `(a) + 1` first), and the frontend's message for each
item the grammar forces where it is missing.

The parser decides on the first token or two of each alternative and forces what follows, as a
recursive descent does: the first error ends the parse, as `PLY2645` with its line, and a construct the
frontend refuses by name where it cannot skip it as `PLY2646`. It runs on a 64 MiB stack and refuses a
module nested deeper than 200000 rules (about 12000 parentheses) with a syntax error.

The dialect is `--vb-dialect` (`VisualBasicImportOptions.Dialect`), a guard of the grammar: `vb6`, `vba6`, `vba7` or
`vba7-64` (the default, which has every form the others have). `LongLong`, the 64-bit integer, exists
on `vba7-64` alone - elsewhere it is refused by name (`PLY2646`) and `^` after a name or a number is the
power operator, not its type character. `PtrSafe` and `LongPtr` belong to `vba7` and `vba7-64`; as
`Declare` and `LongPtr` are outside the subset on every dialect, they are refused there as before.

Before the hand-written parser was deleted, both ran side by side - the whole tree with every property
and line, or the error with its line and message - on every `.bas` fixture, the string literals of the
tests that are modules, the frontend's helper modules, the Visual Basic backend's output for the C#
fixtures in every classic profile, 400 generated modules and 24386 more that both accept, with 30 or 4
mutants of each (a cut, a run of characters deleted, a token or a line inserted, lines swapped), and
modules nested from 1 to 3000 levels in eighteen forms: 195744 parses, 135390 of them refused, 0
differences. The trees of the fixtures are recorded in `tests/fixtures/visualbasic/classic/golden/trees`.
Two crashes of the hand-written parser, on 52 of those parses, are errors now: a header line continued at the end of the module
(`Sub S() _`, an `ArgumentOutOfRangeException`) is "the block has no closing End Sub", and an exponent
without digits (`1e+`, a `FormatException` of the lexer) is the number, the name `e` and `+`, as `1e`
already was.

## Lowering

| Visual Basic | IR |
| --- | --- |
| `Boolean`, `Byte`, `Integer`, `Long`, `LongLong`, `Single`, `Double`, `String` | `bool`, `u8`, `i16`, `i32`, `i64`, `f32`, `f64`, string |
| `Currency`, `@` literals, `CCur` | `i64'Currency` ([ADR 0011](../adr/0011-logical-type-tags.md)), an `i64` of ten thousandths: exact `+ -`, the product of the ten thousandths divided by 10000 with a tie to even (`PlyCurMul`), `CCur` of a `Double` `x * 10000` rounded half to even (as `VarCyFromR8`), error 6 outside the 64 bits; with a `Single` or a `Double` `*` is a `Double`, `/` always |
| `Date`, `#1/2/2000#`, `#2000-01-02 13:30#`, `CDate` | `f64'Date`, the `f64` days since 1899-12-30, the time as the fraction (a day before the epoch minus its time); `Date ± number` a `Date`, `Date - Date` and `*`, `/` a `Double`, error 6 outside 100-01-01 … 9999-12-31 |
| A `String` as a `Date` (#1970), typed or in a `Variant` | `PlyTextDate`, a conversion of Wine's `VarDateFromStr` (LGPL-2.1-or-later): brought to Microsoft's cscript: numbers, English month names and their starts of three letters or more, `AM`/`PM`, `:`/`.` in the time and `/`/`-` in the date; the first order that makes a day, month first under en-US and day first under en-GB; else the text as a number, error 13 for neither. Refused by name under de-DE and fr-FR, whose month names are not modelled |
| `DateSerial`, `TimeSerial`, `Year`, `Month`, `Day`, `Weekday`, `Hour`, `Minute`, `Second` | helpers over Howard Hinnant's `days_from_civil`/`civil_from_days` (years 0-29 are 2000-2029, 30-99 1930-1999; months and days normalised; error 5 outside the dates); the time rounded to the second |
| `DateDiff(interval, date1, date2 [, firstdayofweek [, firstweekofyear]])` (#1968) | `PlyDateDiff`, a `Long` of the boundaries crossed: `yyyy`, `q` and `m` by year, quarter and month; `y` and `d` the days between the date parts; `w` the days divided by 7, truncated; `ww` the `firstdayofweek` days crossed (1 Sunday, 0 the system's); `h`, `n`, `s` on the time line of the date and its time, a day before the epoch keeping its time forward from midnight. The interval without case, error 5 for another; a `Null` date gives `Null`; `firstweekofyear` is evaluated and plays no part |
| `Type … End Type` | struct (no `String` or array fields, which the IR's records do not hold) |
| `Enum` | `Long` constants |
| `Const`, module variable | constant, global |
| array with its bounds | IR array from 0; the lower bound - declared, of the first `ReDim`, or `Option Base` - is subtracted from every index |
| `Function`/`Sub`, `ByVal`, `Optional … = d` | function; a parameter by reference that is not assigned is a value |
| `+ - *` on `Byte`/`Integer` | 32-bit arithmetic converted back with a trap |
| `+ - *` on `Long`/`LongLong` | checked arithmetic |
| `/`, `^`, floating-point `+ - *` | the IR's, checked by `PlyCheckD`/`PlyDivD`/`PlyPow`: error 6 for an infinite result, 11 for a zero divisor, 6 for 0/0 |
| `\`, `Mod` | operands rounded half to even to integers, then truncating division and remainder |
| `And`, `Or`, `Xor`, `Eqv`, `Imp`, `Not` | logical on two `Boolean`s, evaluating both operands; bitwise otherwise |
| `&`, `CStr`, a number assigned to a `String` | concatenation; an integer in decimal, a `Single`/`Double` by `FormatVisualBasic` (15 or 7 significant digits, `1E+20`, `0.00001` but `1.5E-07`, the locale's decimal separator), a `Currency` with up to four decimals |
| `CDbl`/`CSng`/`CLng`/… of a `String`, a `String` with a number, a `String` condition, `IsNumeric` | `PlyNumText`: blanks, a sign, digits with the locale's group separator, its decimal separator, an exponent after `E` or `D`, `&H`/`&O`, to the canonical text `ParseDotNet` reads exactly; error 13 for no number, 6 beyond the range; `"True"`/`"False"` as a `Boolean` |
| `Val` | `PlyVal`: blanks anywhere, a point in every locale, the longest number at the start, `&H`/`&O` as `Integer`/`Long` bits, 0 without one |
| `CInt`, `CLng`, `CByte`, implicit conversion | half to even, trapping outside the type |
| `For … Step` | the end and the step evaluated once; the counter's step traps after the last pass, as Visual Basic's does |
| `Select Case` | the value once, then an `If` chain over the clauses |
| `On Error GoTo h` with `h:` at the end | a try whose catch clauses set `Err.Number` and fall into the handler |
| `On Error Resume Next`, a handler that ends with `Resume Next` | a try around every following statement; an error in an `If` condition goes on inside its first branch |
| `Err.Number`, `Err.Clear`, `Err.Raise n`, `Error n` | the global `ErrNumber`; the throw of the class of 5, 6, 9, 11, 13, 91 or 94 (`InvalidOperationException`, "Invalid use of Null") |
| `Err.Description` | the global `ErrDescription`, in a module that reads it: every handler sets it to Visual Basic's text of the number it caught, `Err.Clear` to `""` |
| `Err.Raise n, source, description` of any other number, or with a source or a description | the number kept in the global `ErrRaised` and the description set (the one given, else the number's text), then the throw of the base exception, whose handler takes the number back; the source is evaluated and dropped |
| `UCase`, `LCase` | `PlyCase`: the letters of ASCII and Latin-1 |
| `Trim`, `LTrim`, `RTrim` | `PlyLTrim`/`PlyRTrim`: spaces only, as Visual Basic's |
| `Replace(s, find, with)` | `StrReplaceAll`; an empty `find` gives `s` |
| `Split(s[, sep[, limit]])` | a `Variant` array from 0 of `String`s; an empty `s` gives no element, an empty `sep` the whole string, the last of `limit` parts the rest of the string; a limit below -1 is error 5 |
| `Join(a[, sep])` | the text of every element, `sep` (a space by default) between each two |
| `InStr(start, s, find, compare)` | `compare` a constant: 0 binary, 1 text, which compares the lower case of both strings |
| `Round(x, places)` | `RoundDigits`, a tie to the even digit; places outside 0 to 15 are error 5 |
| `Dim v`, `Dim v As Variant` of one kind, assigned before every read | a local of that type (below) |
| any other `Variant`, untyped or `As Variant` parameters, results and module variables | the dynamic type `variant` ([variants](../reference/variants.md)) |
| `Empty`, `Null`, `CVar` | `IrVariantOf` |
| `IsEmpty`, `IsNull`, `VarType`, `TypeName`, `IsNumeric` | the tag of a dynamic value; a constant for a typed one |
| `Dim a(…)`, `Dim a()` of `Variant`, `Array(…)`, `IsArray` | an array of the dynamic type (`variant[]`), elements `Empty` when made; `Array(…)` from `Option Base`; a `Variant` local only ever assigned an array becomes that array |
| untyped or `Variant` parameters and results called with one kind each | clones per call signature (below) |

The built-in functions are lowered to helpers written in the subset itself and lowered with it (`PlyLeft`,
`PlyMid`, `PlyInStr`, …); a module carries those it calls.

## Variant

Every local declared without a type or `As Variant` is a candidate; the shared framework types them
([ADR 0300](../adr/0300-static-types-first.md), #1591). The module is first lowered with every candidate,
`Variant` parameter and result dynamic, its operations the helpers below; the de-dynamicization
(`DeDynamicize.Typing`, with the table `VisualBasicFrontend.Semantics`) analyses that module and finds
what every local holds at the head of every loop, which locals hold one kind on every read, and which
call goes to a clone. The module is then lowered again with that typing, so every typed operation is
the one this lowering writes for its type; the frontend keeps no fixed point of its own. Within a
lowering the kinds - `Empty`, `Null`, `Boolean`, `Byte`, `Integer`, `Long`, `LongLong`, `Single`,
`Double`, `String`, `Currency`, `Date` - flow with the statements: an assignment replaces what the
local held, the branches of an `If` or a `Select Case` join, a loop starts from its head as the
framework found it and joins with every `Exit`, an assignment under `On Error Resume Next` only adds
(it may be skipped), and a handler starts with whatever the code it guards may have assigned. A local
every read of which sees one scalar kind, and which is never read where it may still be `Empty`, is a
local of that type; a store of another kind to it is one no read sees, kept for the effects of its
value alone. A local no read sees has the one kind of everything assigned it. `TypeName`, `VarType`,
`IsEmpty` and `IsNull` of such a local are constants. A `Variant` that holds only arrays of one lower
bound, never read where it may be `Empty`, is the array its syntax (`Array`, `ReDim`) states: the IR's
dynamic type carries no array. While the module is analysed, a refusal that depends on the kinds a
value may hold is no refusal yet, for the typing found may avoid it; the lowering with the typing
refuses what is left.

A local given a fixed type is still a `Variant` to its arithmetic: `+`, `-`, `*` and the negation of
one-kind integer, `Boolean` and `Double` operands are computed exactly as a `Double` - exact for the
integers, and for a result beyond `Long` the same rounding Visual Basic's promotion to `Double` gives
- and the value with the type it started in gives its tag when it is boxed (`PlyVarFromWide`). Every
other operation with a dynamic operand calls a helper written in the subset over the three operations
of the type (`PlyVarArith`, `PlyVarDiv`, `PlyVarIntDiv`, `PlyVarNeg`, `PlyVarPow`, `PlyVarConcat`,
`PlyVarCmp`, `PlyVarLogic`, `PlyVarIsTrue`, `PlyVarCStr`, `PlyVarDbl`, …):

| Operation | Visual Basic's rule, as the helpers compute it |
| --- | --- |
| `+ - *` | in the wider type ([MS-VBAL] 5.6.9.3); a result that overflows promotes `Byte` → `Integer` → `Long` → `Double`, `Single` → `Double`, instead of error 6; `Boolean` counts as `Integer` |
| `+` of two `String`s | concatenation |
| `Empty` | `Empty + x` is `x` unchanged, `Empty + Empty` `Integer 0`; elsewhere `Integer 0` or `""` |
| `Null` | propagates through every operator and comparison; `Null & Null` is `Null`, otherwise `&` reads it as `""` |
| `/`, `^` | a `Double` (a `Single` for `Single` with the narrow integers); 0/0 error 6, a zero divisor 11 |
| `\`, `Mod` | operands rounded half to even to integers; the result in the narrower type, promoted like `+` |
| `=`, `<`, … | numbers by value, strings by code unit, a number below a string, `Empty` as 0 or `""` |
| `And`, `Or`, `Xor`, `Not` | on `Boolean` and `Null`, three-valued: `Null And False` is `False`, `Null Or True` is `True` |
| `And`, `Or`, `Xor`, `Eqv`, `Imp`, `Not` of other kinds | bitwise in the effective type of [MS-VBAL] 5.6.9.8 (`PlyVarBits`): `Byte` of two `Byte`s, `Boolean` of two `Boolean`s, `Integer` of `Byte`/`Boolean`/`Integer`/`Empty`, `Long` of anything else rounded half to even; with `Null`: `0 And Null` is 0, `x Or Null` is x for x ≠ 0, `x Imp Null` is `Not x` but for -1, `Null Imp y` is y for y ≠ 0, everything else `Null` |
| `Currency` and `Date` in a `Variant` | tags 6 and 7: `Currency` never promotes (error 6), a `Date` that leaves the dates a `Double`; a `Variant` that may hold a `Currency` uses the `…C` helpers (`PlyVarArithC`, `PlyVarDivC`, …), so a module without `Currency` carries no 64-bit integer |
| a condition | `Null` and `Empty` are false |
| assignment to a typed variable, `CInt`, `CStr`, … | `Empty` is 0, `""` or `False`; `Null` raises error 94 |
| `For` over a counter | the counter starts in the start's kind and steps by `Variant` addition; where the ranges of the limit and the step prove that no step promotes it (the framework's range facts), it keeps its type, otherwise it is dynamic |

Module variables of `Variant` may hold anything: they stay dynamic, and so does what a dynamic value
from outside may hold - every kind but `Currency`, which a module only meets through its own `CCur`,
`@` literals and `Currency` variables (a `Currency` the host passes in a dynamic `Variant` raises error 13).
Refused where the kinds say it can happen: a `LongLong` in a dynamic `Variant`, `^`, `\`, `Mod`, the
bitwise operators and a condition of one that may hold a `Currency`, a built-in function other than the
conversions and the ones above applied to a dynamic `Variant`,
a `Variant` that may hold an array and another kind, and `Variant` fields. The text of a `Date` that a
dynamic `Variant` holds raises error 13 when it runs; the text of a typed `Date` is refused.

`Debug.Print` takes the output list of [MS-VBAL] §5.4.5.8 (#1810, `Lowering/VbaLowerer.Print.cs`):
expressions, `Spc(n)` and `Tab[(n)]`, separated by `;`, by nothing, which acts as `;`, or by `,`,
which advances to the next print zone of 14 columns, a whole zone from the start of one. `Tab(n)`
moves to the column n, and where the line is already past it, the line ends and the next one moves
there. A number other than a `Date` is written after its sign slot (a space, or its `-`) and before a
space, as ` 5 ` and `-5 `; `Null` is the word, `Empty` nothing, and a dynamic `Variant` is written by
the kind it holds when it runs. The zone width and the sign slot are spec-derived: no oracle observes
`Debug.Print`. The text of a line is built as the items come and written once, as a line. A list that
ends with a separator leaves the line open: it is written with the host's write without a line
terminator (ADR 0010), and the next `Print` goes on from its column. Only a module that leaves a line
open carries that column, so only such a module needs a target with a host.

## Variant parameters and results across the module

Untyped and `As Variant` parameters and results are typed from the calls of the whole module by the
framework's specialisation (#1587): a call whose every `Variant` argument is proven of one scalar kind
calls a clone of the procedure whose parameters have those types - `Add(CLng(3), CLng(4))` calls
`Add_Long_Long(a As Long, b As Long)` - at most four clones per procedure, found in at most twelve
rounds over the call graph; a call of several kinds, or of a fifth signature, calls the procedure as
it is declared, and so does every call when the rounds do not settle. A parameter the body assigns is
never typed by its calls: `G(CDbl(1))` of `a = a & "!"` is `"1!"`, as Visual Basic computes it. A clone's
result of one kind on every exit and never `Empty` is of that type. A `Public` procedure keeps its
declared signature, which the host calls, and gets clones for the module's own calls; a `Private` one
whose calls all go to one clone is that clone under its own name, and one never called keeps its
declared signature. A clone whose lowering is refused - the text of a `Date` that its typed parameter
would hold - is none: its calls go to the procedure as declared, which the module then keeps. A
clone's typed parameters keep the arithmetic of a `Variant`: `Inc(CInt(32767))` of `Inc = x + 1` is
`Long 32768`, not error 6.

## The shared framework (ADR 0300)

`VisualBasicImportOptions.Inference` chooses how the framework's typing reaches the module.
`Framework`, the default, is the typing above, written by the frontend: on every classic fixture the
translations to C#, JavaScript, Python and Visual Basic are byte for byte those of the frontend's
former inference (`tests/fixtures/visualbasic/classic/golden`, held by `VisualBasicTypingGoldenTests`),
but for a `ByVal` parameter the body assigns, which that inference typed by its calls and so raised a
type mismatch. `Dynamic` lowers every `Variant` dynamic, names `visualbasic` as the module's
`DynamicSemantics`, and leaves the typing to the de-dynamicization of the pipeline, which rewrites the
module; it types what the default types and also the temporaries of a `For` loop's bounds.

## What is refused

`PLY2646` names the `Variant` constructs above, the text of a `Date`, a `For` loop over a `Currency` or
`Date` counter, `Decimal`, `Object`, `LongPtr`, fixed-length strings, class modules and `Property`,
`Declare`, `Static`, `GoSub`/`Return`, `GoTo`, `With`, `For Each`, `Set`, `ParamArray`, a parameter
passed by reference and assigned, `Err.Source` and the rest of `Err`, `InStr` with a comparison that is no
constant, arrays of `String` or `Boolean`,
a dynamic multidimensional array of anything but `Variant`s, one whose dimensions start at different lower
bounds, or one passed, returned or assigned whole (a variable of more dimensions is taken, #1871, as the
[VBScript frontend](VBSCRIPT-FRONTEND.md) describes), and the functions it does not import (`Format`, `Str`, `StrReverse`, `Now`, `Date`,
`Time`, `DateAdd`, `DateDiff`, `IsDate`, `CDec`, …). `PLY2648` is a name that names nothing or a type mismatch.
`Err` is not cleared when a procedure ends - documented by VBA, not done by LibreOffice (ADR 2600).

## Visual Basic .NET

**Status:** implemented for the first verified subset ([#1083](https://github.com/Hawkynt/Polypiler/issues/1083),
the VB.NET parts of [#1094](https://github.com/Hawkynt/Polypiler/issues/1094), [#1091](https://github.com/Hawkynt/Polypiler/issues/1091),
[#1092](https://github.com/Hawkynt/Polypiler/issues/1092), [#1093](https://github.com/Hawkynt/Polypiler/issues/1093) and
[#1095](https://github.com/Hawkynt/Polypiler/issues/1095)), checked against the Visual Basic compiler and
runtime of the pinned `dotnet-sdk`.

`polypiler translate <file>.vb --from visualbasic --to <target> --output <directory> [--vb-langversion 9..16.9] [--vb-removeintchecks]`
imports one `Module` of a `.vb` file. Roslyn (`Microsoft.CodeAnalysis.VisualBasic`, MIT) parses and
binds it in process - no compiler is started - with the options of a Visual Basic project: the
language version (16.9 unless named), `Option Strict On`, `Option Explicit On`, `Option Infer On`,
`Option Compare Binary` and integer checks on, which `--vb-removeintchecks` removes, as `/removeintchecks`
does; the file's own `Option` statements override them, as in the compiler. A compiler error is
`PLY2610`; a construct outside the subset `PLY2611`. The frontend lowers the bound operations
(`IOperation`), which state every conversion Visual Basic inserts and whether an operation checks for
overflow (`Polypiler.Core.Frontends.VisualBasic/Net/VbNetLowerer*.cs`):

| Visual Basic .NET | IR |
| --- | --- |
| `SByte`, `Byte`, `Short`, `UShort`, `Integer`, `UInteger`, `Long`, `ULong`, `Single`, `Double`, `Boolean`, `Char`, `String` | `i8` to `u64`, `f32`, `f64`, `bool`, `u16` (a code unit), string |
| `Structure` of fields, `New S With {.F = v}`, `Enum`, `Const`, module variables with their initializers in source order | struct, struct built in field order, the underlying integer, constant, global |
| a local | declared at the procedure's start with its default value: a `Dim` without an initializer inside a loop keeps its value from the pass before, as Visual Basic gives a local the lifetime of the procedure |
| `+ - *` of `Integer`, `Long` and their unsigned types | checked (`OverflowException`), or wrapping without integer checks |
| `+ - *` of `Byte`, `SByte`, `Short`, `UShort` | 32-bit arithmetic converted back, checked or wrapping |
| `\`, `Mod` | truncating division, remainder with the dividend's sign; `Mod` of floating point is `fmod` |
| `/`, `^` | floating-point division, `Pow`, with the operands Visual Basic converted |
| `CInt`, `CLng`, … of a floating-point number, also an implicit narrowing under `Option Strict Off` | rounded half to even, then converted: checked or, without integer checks, saturated |
| a narrowing conversion of integers | checked, or wrapping without integer checks |
| `CInt(True)`, `CByte(True)` | -1 of the target type: -1, 255 |
| `And`, `Or`, `Xor` of `Boolean`s | both operands evaluated; `AndAlso`, `OrElse` short-circuit |
| `<<`, `>>` | the count masked to the width of the left operand, also of a narrow one |
| `=`, `<` of strings | by code unit (`Option Compare Text` is refused) |
| `If`, `Select Case` | `If`; a `Select Case` of integer constants a switch, any other the clauses tested in order (`=`, `a To b`, `Is op v`) |
| `For c = a To b Step s` | start, limit and step evaluated once; the step added after each pass, checked, so a counter past its type's largest value throws |
| `For Each` over an array or a string, `Do While`/`Until`, `Loop While`/`Until`, `While`, `Exit`, `Continue` | loops; an `Exit` or `Continue` of a loop around the innermost one makes the procedure a state machine (below) |
| `GoTo`, labels, `On Error`, `Resume`, `Err` | the procedure as a state machine (below) |
| `Try`, `Catch ex As T When c`, `Finally`, `Throw`, `Throw` alone | try with filters, throw, rethrow, for the exception classes of the library |
| `ReDim [Preserve] a(n)` | a new array of n + 1 elements, the old ones copied |
| `Math`, `Len`, `AscW`, `ChrW`, `Fix`, `Int`, `Substring`, `IndexOf` (of a `Char` or ordinal), `Contains`, `Replace`, `String.Join`, `ToString`, `Console.WriteLine` | the IR's operations; the text of a number in the invariant culture (caveat `vbnet-invariant-culture`) |

A `String` variable that holds `Nothing` in Visual Basic holds the empty string in the IR, which every
operation of the subset treats alike (caveat `vbnet-nothing-string`); `s Is Nothing` of a string is
refused. Refused with `PLY2611`: `Decimal`, `Date`, `Object` and late binding, classes, a `Structure`
with members of its own, arrays of several dimensions and of arrays, `Exit Try`, a `GoTo` or a label
inside a `Try`, `Static` locals, a `ByRef` parameter the procedure assigns, `ParamArray`, properties,
the members of `Err` but `Number`, `Clear` and `Raise(n)`, and the functions of the runtime it does
not import (`Left`, `Mid`, `InStr`, `Format`, …).

### Jumps and unstructured error handling

A procedure with `GoTo`, a label, `On Error` or `Resume` - or one whose structured lowering meets an
`Exit` or `Continue` of a statement around the innermost one - is lowered as a state machine
(`Net/VbNetLowerer.Jumps.cs`): its statements flattened into sections between the labels, `If`, loops
and `Select Case` into tests and jumps, a loop over a switch of the state, each jump an assignment of
it. A `Try` stays structured inside it; a jump out of one is refused.

Under `On Error` every statement is a section of its own and the loop's body a try. An error with no
handler on, or inside the handler, goes to the caller; otherwise `Err.Number` is set from the class of
the exception as the runtime maps it and execution goes on with the next statement (`On Error Resume
Next`) or at the handler's label (`On Error GoTo label`). The next statement of an `If` or `Do While`
whose condition failed is the first one inside it, of a `Select Case` whose value failed the one after
`End Select`. `Resume` runs the statement that failed again, `Resume Next` the one after it, `Resume
label` the label; each leaves the handler and clears `Err`, and outside a handler raises error 20.
`On Error GoTo 0` turns the handler off, `On Error GoTo -1` leaves it; every `On Error` clears `Err`.
`Err.Number` is a module variable, `Err.Clear` clears it, `Err.Raise(n)` throws the exception class of
n (5, 6, 9, 11, 13, 91) or a plain `Exception` with n kept beside it, which the next trap reads. A
`Catch` sets `Err.Number` where the file reads it - by `TypeOf` of the exception for a class with classes
of other numbers below it, such as `Exception` - and clears it where it ends, as the compiler's code
does. The numbers and the rules are the table of the dialect `vbnet`,
[`spec/languages/visualbasic/vbnet-errors.yaml`](../../spec/languages/visualbasic/vbnet-errors.yaml),
which `ErrProbe.vb` records on the runtime; the fixture `Jumps.vb` and the tests compare each case with
the compiler.
