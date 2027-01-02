---
name: PowerBASIC
table: languages
order: 30
dialect: DOS 3.5 (`pb35`), `pb36`
reads: partial
writes: partial
sources: powerbasic
targets: powerbasic
---

# PowerBASIC

The frontend (#2348,
`--from powerbasic`) imports whole DOS programs with its own parser,
generated from `powerbasic.pgram` ([ADR 1000](../adr/1000-grammar-described-frontends.md)):
`$INCLUDE`,
`$LINK` of units whose source stands beside them,
`$IF`/`$ELSEIF`/`$ELSE`/`$ENDIF` over equates,
`DEFtype`,
every numeric type from `BYTE` to `QUAD`,
`EXT`,
`FIX` and `BCD`,
`STRING`,
`STRING * n` and `ASCIIZ * n`,
`TYPE` records (also nested,
in arrays and as parameters),
static and dynamic arrays of any rank with `DIM`,
`REDIM [PRESERVE]`,
`ERASE`,
`OPTION BASE`,
`LBOUND`/`UBOUND`,
`SUB`,
`FUNCTION` (its result by name or by `FUNCTION = value`,
#4151) and `DEF FN` with `SHARED` and `STATIC`,
`COMMON` and `CHAIN` to the program itself,
inline assembler on the registers of `REG` (#2776) with the string manager's `GetStrLoc` and `GetStrLen` (#3878),
arguments by reference where the procedure writes them,
`IF`,
`SELECT CASE`,
`FOR`,
`DO`/`LOOP`,
`WHILE`/`WEND`,
`EXIT`/`ITERATE`,
`GOTO`,
`GOSUB`/`RETURN` and `ON GOTO`/`ON GOSUB` (a state machine where a body jumps),
`DATA`/`READ`/`RESTORE`,
`SWAP`,
`INCR`/`DECR`,
`SHIFT`/`ROTATE`,
`MID$ =`,
`PRINT` with zones,
`TAB` and `SPC`,
the string,
conversion and math functions,
and the files (#2352):
`OPEN` in every mode,
`CLOSE`,
`PRINT #`,
`WRITE`,
`INPUT #`,
`LINE INPUT #`,
`GET`/`PUT` of records,
`FIELD` with a bare `GET`/`PUT`,
`GET$`/`PUT$`,
`SEEK`,
`SETEOF`,
`KILL`,
`NAME`,
`EOF`,
`LOF`,
`LOC`,
`FREEFILE`,
`MKI$`…`CVD`,
`MKE$` and `CVE` as the ten bytes of an x87 extended real (#4088);
`SEEK` below the first position is error 63, and it moves a file written in sequence too (#4102),
a `FIELD` past the end of the record error 50 (#4103),
`EOF` of a file written in sequence error 54 and its `LOC` 0,
`LOC` of a file read in sequence its 128-byte blocks (#4104),
`LOC` and `SEEK` of a RANDOM file the last and the next record (#4105),
`INPUT$` of a file checked before it reads - error 54 of a BINARY file,
62 of a RANDOM one or past the end,
5 for a negative count,
15 past the longest string (#4106),
`GET` and `PUT` of a BINARY file at a byte from 0 (#4116),
with PowerBASIC's error numbers,
and the errors (#2355):
`ON ERROR GOTO`,
`ON ERROR RESUME NEXT`,
`ON ERROR GOTO 0`,
`RESUME`,
`RESUME NEXT`,
`RESUME label`,
`ERROR`,
`ERR`,
`ERL`,
`ERRCLEAR` and `EXIT FAR` to an `EXIT FAR AT` label out of the procedures called since,
a division by zero,
an index outside an array and an overflow of the IR being errors 11,
9 and 6,
and the checks of `$ERROR NUMERIC`,
`OVERFLOW`,
`BOUNDS` and `STACK` (#2465) with the errors 6,
9 and 201;
`PRINT USING`,
`PRINT #n, USING` and `USING$` (#2354) with every field of the format - `#`,
`.`,
`,`,
`**`,
`$$`,
`**$`,
`+`,
`-`,
`^^^^`,
`!`,
`&`,
`\ \` and `_`,
also from a format in a variable;
integers wrap at their type and reals print as PB-Compiler's runtime prints them;
arrays passed to procedures,
resized by them where they `REDIM` or `ERASE`,
array fields of a `TYPE`,
`STATIC` dynamic arrays of a procedure and shared dynamic arrays of the main program (#2356);
the keyboard read from standard input (#2353):
`INPUT` with its prompts,
one line for all its variables as in PowerBASIC 3.50 (#4107),
`LINE INPUT`,
`INPUT$`,
`INKEY$` and `INSTAT`,
standard output and input a byte per character as on DOS (#3977) - `PRINT CHR$(201)` writes the byte `C9` - in every target that writes the standard streams,
and refused with `PLY0104` by the others (PowerBASIC,
Kotlin,
VBScript,
Batch,
MSIL,
ELF);
the run-time library (#2357):
`RND` as PowerBASIC's own generator,
`RANDOMIZE`,
`TIMER`,
`TIME$`,
`DATE$`,
`DELAY`,
`SLEEP`,
`COMMAND$`,
and the text screen,
where `CLS` and `LOCATE` move the cursor `POS` and `CSRLIN` read and `COLOR`,
`WIDTH`,
`PALETTE`,
`BEEP` and `SOUND` do nothing;
`$STRING` and the longest string,
error 15 past it for what the program builds,
for `GET$` and for the lines and fields it reads,
which end at a carriage return as in PowerBASIC 3.50 (#3985,
#3993);
`PRINT #` and `WRITE #` end a line with CR LF as PowerBASIC 3.50 does (#4080);
the string,
environment and directory functions (#2405):
`TALLY`,
`EXTRACT$`,
`REMOVE$`,
`VERIFY` and `INSTR` with `ANY`,
`REPLACE`,
`LSET`,
`RSET`,
`ASC` of a position and as a statement,
`TRIM$`,
`CHR$` of a list,
`ENVIRON$`,
`DIR$`,
`MKDIR`,
`RMDIR` and `CHDIR`;
memory by segment and offset (#2358) - `DEF SEG`,
`PEEK`,
`PEEKI`,
`PEEKL`,
`PEEK$`,
`POKE`,
`POKE$` and arrays laid over it with `DIM ... AT` - in a megabyte of the program's own,
and `UNION`s,
also inside records and records inside them;
pointers - `VARPTR`,
`VARSEG`,
`VARPTR32`,
`AS type PTR` (a `TYPE`'s field pointing at its own `TYPE` too,
for lists and trees,
#4252),
`@p`,
`@p[i]`,
`@p.field` and a pointer passed `BYVAL` - over variables and arrays of the main program that then lie in that megabyte,
and `CODEPTR32` of a label with `GOTO DWORD` and `GOSUB DWORD`;
`REG` and `CALL INTERRUPT` for the DOS and BIOS services of keys,
characters,
the cursor,
the clock and the version;
`BIT SET`,
`BIT RESET` and `BIT TOGGLE`,
records compared with `=` and `<>`,
`SIZEOF`,
`CVI` and the other `CV` functions at a position,
bounds with a colon,
`DIM DYNAMIC`,
`STATIC` and `HUGE`,
`DIM VIRTUAL` in expanded memory `FRE(-11)` counts and `FRE`,
comparison operators with a blank inside and names with a period;
`ARRAY SORT` (with `FOR`,
`DESCEND`,
`TAGARRAY`,
`FROM ... TO`) and `ARRAY SCAN`.
Numbers are computed as the x87 computes them (#246):
`FIX` is a decimal of `pbvFixDigits` digits,
`BCD` an `EXT`,
and the internal variables (`pbvScrnCols` and the others) start as PB-Compiler's.
Integer `+`,
`-` and `*` keep their full value and print as the `SINGLE` or `DOUBLE` PowerBASIC types them,
and a `QUAD` prints as a real.
Twenty golden programs of PB-Compiler print the same text as C#.
Under `--dialect pb36` (PB-Compiler's superset) it computes integer `+`,
`-`,
`*` and negation exactly,
in the narrowest of `INTEGER`,
`LONG` and `QUAD` that holds the result,
and prints a `QUAD` with every digit (#4166),
and reads array initializer literals `DIM a%() = {10,
20 TO 25,
..b}`,
typing an array without suffix or type from its widest element (#4127),
`FOR EACH v IN` an array (#4134),
the sized type names `UINT8` to `INT64` of the classic scalars (#4262),
`DIM x [AS type] = value` with the type inferred as PB-Compiler infers it and `FUNCTION f(...) = expression` (#4143),
`ENUM` blocks of integer constants and type aliases `TYPE Handle AS DWORD`, of pointers too (#4242),
the ternary `IF(c, a, b)` and `ANDALSO`/`ORELSE`, which evaluate only what they need (#4198),
nullables `AS T?` with `NOTHING`, `??` and `?.`, error 5 for an empty one read as a value (#4208),
compound assignment `n% += 1`,
the shift and rotate operators `<<` `>>` `>>>` `<<>` `<>>` and `x IN {a, lo TO hi}` (#4233),
`TYPE` members `SUB` and `FUNCTION` called as `o.M` with the record as `THIS` (#4177),
`TYPE` members `PROPERTY GET`/`SET` as blocks,
one-liners or bodiless over `FIELD`,
and `PROPERTY P AS T` (#4178),
`DEFER` run when its block exits,
also on a fault (#4194),
constructors `r = Type(args)`, `DIM r = Type(args)` and `USING r = Type(args)` or `USING r AS Type` with `r.Dispose` deferred (#4180).
Not yet:
devices,
`ON KEY`,
the graphics screen,
`CHAIN` to another program,
the instructions of the machine in inline assembler,
`$LINK` of object files.
The PowerBASIC runner (#248) is the oracle the backend is checked against:
the pinned PB-Compiler (`pbc`) builds the DOS program and DOSBox-X runs it,
calling one exported `FUNCTION` or `SUB` per input image through a generated driver that checks the caller's signature against the `DECLARE` line;
`BYTE` to `QUAD`,
`SINGLE`,
`DOUBLE`,
`EXT` (the ten x87 bytes),
`STRING` and arrays of them travel as images,
run-time errors as trap classes.
The backend (`--to powerbasic`,
`--profile powerbasic/pb35` or the experimental `powerbasic/pb36`) writes one `<MODULE>.BAS` per module that PB-Compiler builds unedited:
public functions as `FUNCTION`s with the suffix of their result type and `DECLARE` lines,
scalars `BYVAL`,
arrays as dynamic arrays from 0 passed by reference,
`bool` as `INTEGER` -1/0,
`u8` `BYTE`,
`i8`/`i16` `INTEGER`,
`u16` `WORD`,
`i32` `LONG`,
`u32` `DWORD`,
`i64` `QUAD` and `u64` `QWORD` on pb36 (a `QUAD` on pb35,
which has no `QWORD`),
with PowerBASIC's own equality,
bitwise operators and `NOT`,
the ordering of a `QUAD`,
and on pb36 the ordering,
`+`,
`-`,
`*`,
`\` and `MOD` of a `QWORD`,
which wrap;
the rest (a `QUAD` sum,
difference or product past its range,
a signed quotient,
shifts,
conversions,
and an unsigned operation on pb35) by the limb library on the 32-bit halves,
`f32` `SINGLE`,
`f64` `DOUBLE`,
strings of code units up to 255 as `STRING`.
Wrapping and checked 32-bit arithmetic goes through helpers that reduce the exact x87 value (products by 16-bit halves),
shifts through `SHIFT` with the count masked,
division `\` and `MOD` with the overflow of the smallest value by -1,
conversions saturate or raise error 6;
traps are the run-time errors 6,
11,
9 (`$ERROR BOUNDS ON`),
5 and 202 for an invalid operation.
An infinity or a NaN is read from its bytes (`CVD(CHR$(...))`);
the float remainder,
`Min`,
`Max`,
`Sign`,
the roundings to even and away from zero and the moves between a float and its bits are helpers of the runtime that read a NaN from its bits,
since PowerBASIC compares one as a number,
and so are the comparisons of floats that may be NaNs (`PlyLtF%`,
`PlyLeF%`,
`PlyEqF%`);
a module carries only the helpers it calls.
A `DOUBLE` sum,
difference,
product or quotient is a helper (`PlyAddD#`,
`PlySubD#`,
`PlyMulD#`,
`PlyDivD#`, #2466) that rounds once,
as IEEE 754 does:
the x87 rounds to its 64-bit significand first,
and where that lands on a tie between two doubles the store would round to even,
so the exact residual (the two-sum error,
or Dekker's product split at 2^32 + 1) picks the side;
a product or quotient by a power of two is exact and stays an operator,
and so are sums and differences of integers the facts bound within 2^52 and products bound within 2^53 (#2547).
Loops are `DO` loops,
a switch `SELECT CASE`,
statics and tables `SHARED` variables an initializer fills,
numeric tables from `DATA` lines.
A function that returns an array is a `SUB` that fills one more array parameter,
`result()`,
which a call gives the variable it assigns or a temporary;
a local array returned is copied into it.
Exceptions (#2414):
a throw sets the shared exception in flight (class,
message,
error) and raises its `ERROR` - the trap's number for a library class,
255 for any other - and a procedure with a try arms one `ON ERROR GOTO` handler for its whole run,
which resumes at the dispatch of the region the error came from;
the dispatch tests the catch clauses in order (class,
then a filter that may run late),
a finally block is a `GOSUB` subroutine that every way out runs - the end,
a caught or passed exception,
`break`,
`continue` and `return` - and what the procedure does not catch its wrapper raises again into the caller's handler,
never through `ON ERROR GOTO 0`,
after which PB-Compiler ends the program on the next error;
`throw;`,
`e.Message` and exception classes of the module that only pass a message on are carried.
Classes (#2546):
a hierarchy is one pool,
a `TYPE` record with the class's tag and every field of its classes (strings in arrays beside it) in a `SHARED` dynamic array that `PlyNew<Root>&` grows by doubling with `REDIM PRESERVE` up to one 64 KiB array,
raising error 7 past it;
a reference is a `LONG` handle,
0 for `null`,
so identity and `null` tests compare numbers;
methods and constructors are procedures that take the receiver first,
a call on any reference but the receiver checks it with `PlyRef&` (error 91),
virtual and interface calls go through a dispatcher (`PlyV<Method>`) that runs a `SELECT CASE` on the tag,
tags are numbered so that a class and its descendants are one range,
which `is`,
`as` and casts test (a failed cast is error 13).
Function values (#3744),
which PowerBASIC has none of:
each place that makes one - a lambda,
a function of the module,
a method bound to its object - has a tag,
a lambda is a procedure that takes what it captures in front of its parameters,
a closure is a record of a pool that holds the tag and the captures,
a `LONG` handle (0 for `null`),
and a call goes through one `PlyCall<n>` per shape of signature,
a `SELECT CASE` on the tag that raises error 91 for `null`.
A closure copies what it captures,
so a lambda that captures a variable something assigns (#3774) or an array is refused by name,
and so is a function value in the signature of a public function.
An array a function value takes or returns is a handle (#3781),
a `LONG` that `PlyCall<n>` passes on,
so the function called writes the caller's array;
a table or a global,
which PowerBASIC keeps as a native array,
is passed as a copy and refused by name where the program writes elements of it or of what the function takes.
Lists (#2546) are handles too:
a table of sequences holds each list's start,
count,
capacity and version,
and one shared array per element type - numbers,
strings and references - holds the elements,
a list growing in place when its block is last and moving to the end otherwise;
`Add`,
`Insert`,
`RemoveAt`,
`pop`,
`Clear`,
the indexer (error 5 outside the list),
`Contains`/`IndexOf` of all but floats,
copies to and from arrays,
and loops over a list,
which raise error 203 where .NET's enumerator sees the list changed.
A function whose allocations all die with its call is a region (#3815, [O0503](../optimizations/O0503-target-region-release.md)):
it marks the top of every pool,
store and the table of sequences it reaches when it starts and sets them back before each exit,
zeroing released records and emptying their strings,
so a loop of temporary objects stays within one 64 KiB array;
a whole-module escape analysis (`AllocationEscape`) keeps every function that returns,
stores,
captures or passes on a reference.
Arrays the IR shares (#2546) are handles into those stores:
an array a field or a list holds,
that is assigned from another,
returned from a parameter or a field,
`null` (0) or compared by identity,
and every array it flows to,
by one union over locals,
parameters,
fields,
results and list elements;
an element outside one is error 9,
`null` error 91,
`Array.Copy`,
`Array.Fill` and `Array.Clear` reach into the store,
and a public function still takes and returns native arrays,
copied into handles and back.
The statements at the top level of a JavaScript module run once,
before its first public call,
and standard output is `PRINT ...;`,
the line end being part of the text (#2821).
`polypiler-tooling cipher kat --targets powerbasic` (#2821) spells every vector of a Cipher file out as a JavaScript driver translated with the file,
builds it with `pbc --optimize` (PB-Compiler builds one 64 KiB near segment,
PB-Compiler#891) and checks all of them in one DOSBox-X run.
For the Cipher framework (#2832):
fields no code reads go with their stores and the objects only they held (O0334),
` | 0` and `>>>0` are ECMA-262's ToInt32 and ToUint32 (`PlyToI32&`,
`PlyToU32???`),
a list literal fills a new list,
the text of an integer is `LTRIM$(STR$(...))` and of a double ECMA-262's shortest digits (`PlyFmtD$`,
an exact decimal expansion of its rounding interval in limbs of nine digits,
#2836),
but a double that is an integer by its form,
such as an index plus one,
takes the integer's text (#3623),
and a string that may be `null` holds `CHR$(0, 110, 117, 108, 108, 0)` in its place,
which every operation but equality checks for (`PlyNotNull$`,
error 91).
A view of an array a local,
a field or a global names,
or a slice of one,
taken by one operation as it is made,
is a copy,
a loop or a new array (#3587):
`CopyTo` an `ArrayCopy` after its length test,
`Fill` a loop,
`ToArray` a copy of the part,
each part tested as `AsSpan` tests it;
an array that a call in the operation may replace in its field is held first.
`ToArray` also takes a view of an element of an array or a list such a name holds,
`rows[i]`,
which is held first (#3781).
A span of numbers in a variable,
a parameter or a local,
is the array it views,
the index of its first element and its length (#4574):
`data() AS BYTE, BYVAL dataStart AS LONG, BYVAL dataLength AS LONG`.
A span that is all of an array at every call in the module is the array alone,
with PowerBASIC's own test of a subscript;
a public function called with a part of an array as well becomes two,
`SumPart&` with the three values and `Sum&` with the array.
`SpanIndex&` tests an index against the length before the array is touched (error 9) and `SpanSlice&` a cut (error 5);
an index a comparison on the way has bounded,
as the one of a `for` loop up to `Length` or of `foreach`,
is not tested again.
`stackalloc` is a new array.
A reinterpreted span,
a span as a result,
one that a lambda captures,
`SequenceEqual`,
`TryCopyTo` and the reads and writes of `BinaryPrimitives` are refused by name.
A regular expression that tests one character class - `^[...]*$`,
`^[...]+$`,
`^[...]{n,}$` or a class anywhere,
also ignoring case - is `PlyAllIn%` or `PlyAnyIn%` over the units of the class,
at most 200 of them,
any other pattern being refused by name (#3742).
ECMA-262's `parseInt` is `PlyParseInt#`,
the nearest double for the radixes 2,
4,
8,
10,
16 and 32,
and `PlyParseRadix#` with V8's approximation for any other (#3742).
The ordinal order of two strings is `(a < b) - (a > b)`,
as PowerBASIC compares strings by their bytes (#3743).
Refused with PLY1250-PLY1265:
records,
an interface implemented in two hierarchies,
an inner exception,
an exception used as a value,
a filter that must run before a finally block and a global array the IR shares.
All 24 prototype fixtures translate under pb35,
and every one gives the C# result under the runner.
The PowerBASIC runner (#248) is the oracle:
the pinned PB-Compiler (`pbc`) builds the DOS program and DOSBox-X runs it,
calling one exported `FUNCTION` or `SUB` per input image through a generated driver that checks the caller's signature against the `DECLARE` line;
`BYTE` to `QUAD`,
`SINGLE`,
`DOUBLE`,
`EXT` (the ten x87 bytes),
`STRING` and arrays of them travel as images,
run-time errors as trap classes.
