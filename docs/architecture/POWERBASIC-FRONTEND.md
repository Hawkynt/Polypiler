# PowerBASIC frontend

**Status:** implemented for the subset below ([#2348](https://github.com/Hawkynt/Polypiler/issues/2348), the slice of epic [#236](https://github.com/Hawkynt/Polypiler/issues/236)); stage 1 of the [pipeline](PIPELINE.md). The [PowerBASIC runner](../../tests/fixtures/powerbasic/runner/README.md) (#248) is the oracle of the backend to come.

`Polypiler.Core.Frontends.PowerBasic` imports one PowerBASIC 3.5 DOS program, with the files it
includes, into the IR. The main program becomes the function `Main`; every `SUB`, `FUNCTION` and
`DEF FN` a function of the module.

```mermaid
flowchart LR
  Source["PowerBASIC source"] --> Lexer["PbLexer<br/>$INCLUDE, $IF, continuation lines,<br/>equates, raw DATA"]
  Grammar["powerbasic.pgram<br/>(generated: PbParser.g.cs)"] -.-> Parser
  Lexer --> Parser["PbParser<br/>statements, expressions"]
  Parser --> Lowerer["PbLowerer<br/>types, scopes, control flow"]
  Lowerer --> Verify["IrVerifier"] --> Module["IR module"]
```

```text
polypiler translate PROGRAM.BAS --from powerbasic --to csharp --output out
```

`$INCLUDE` files are looked up beside the source, by their name and then without regard to case, as
DOS finds them. So is the source of a unit: `$LINK "unit.PBU"` (#2358) reads `unit.BAS`, from which the
unit is compiled with `$COMPILE UNIT`, in place of the line, as an `$INCLUDE` reads its file, so that the
unit's procedures are the program's own. `$LINK` of an object file, or of a unit whose source is not
beside it, is refused with PLY1201.

## Parsing

`polypiler translate` reads a program and the files it includes a byte per character (#3976): PowerBASIC's
strings are bytes and DOS sources hold CP437 above 127, so the bytes 0 to 255 are the characters 0 to 255.
A file that starts with UTF-8's byte order mark is read as UTF-8. Standard output is still written as UTF-8
(#3977); files keep a byte per character.

`Parsing/PbLexer.cs` reads the source line by line: it joins the lines a ` _` continues, drops a
Ctrl+Z at the end, evaluates `$IF`/`$ELSEIF`/`$ELSE`/`$ENDIF` over the equates defined so far (`%NAME =
constant`), reads `$INCLUDE` files and the sources of `$LINK` units up to 16 deep, splits `NEXT i, j` into two `NEXT`s and keeps the
items of `DATA` and the text of inline assembler raw. Names carry their type suffix (`%`, `&`, `&&`,
`?`, `??`, `???`, `!`, `#`, `##`, `@`, `@@`, `$`); `&H`, `&O`, `&B` and `&` literals take the
narrowest type the bit length of their value fits and are read signed at it, so `&HFFFF` and `&O177777`
are the `INTEGER` -1; a leading zero reads one unsigned, `&H0FFFF` being the `LONG` 65535.

The parser is generated from `Parsing/powerbasic.pgram` ([ADR 1000](../adr/1000-grammar-described-frontends.md),
[grammars](GRAMMARS.md)); `Parsing/PbParser.cs` holds its hooks, its nodes and its messages. A
statement of a family the frontend does not import yet - devices, the screen, error trapping -
is parsed to a marker the lowering refuses with PLY1201, so a program reports every such statement.

## Types and values

Every numeric type is an IR type of its width: `BYTE` u8, `WORD` u16, `DWORD` u32, `INTEGER` i16,
`LONG` i32, `QUAD` i64, `SINGLE` f32, `DOUBLE` and `EXT` f64. A `FIX` (`@`) is an i64 scaled by ten
to the power of `pbvFixDigits`. A store rounds the value's product with that power, a tie to the even
one, so `2.555` is 2.56 and `.125` is .12. A `BCD` (`@@`) is an `EXT` of ten bytes. Both compute as
`EXT`, as PB-Compiler's build holds them. `GET` and `PUT` of either are refused, because PowerBASIC
writes packed decimal digits there.

The internal variables `pbvScrnCols`, `pbvFixDigits` and the rest of PB-Compiler's catalog are
globals. They start with its values, which describe an 80 by 25 colour text screen.

Integer `+`, `-` and `*` compute on 32 bits when both operands are of 16 bits or fewer, else on 64,
and wrap when stored. The value is the real PowerBASIC types it: a `SINGLE` when both operands are of
two bytes (an integer literal that an `INTEGER` holds counts as one), a `DOUBLE` otherwise. `PRINT`
shows `30000 * 30000` as `9E+8`, while the full value still reaches a store. A `QUAD` prints through
the 15 digits of a `DOUBLE`. With a real operand, a sum is at least a `DOUBLE`. A quotient takes the
type of its real operand, or is a `SINGLE` of two narrow integers. `^`, `SQR`, `SIN` and the other
functions of the x87 give an `EXT`. A float literal without a suffix is a `SINGLE` when it has seven
significant digits or fewer and a normal `SINGLE` holds its magnitude. A `SINGLE` the x87 holds wider
prints its value rounded to 7 digits; `DOUBLE`, `EXT` and `BCD` print 15. A real stored into an
integer rounds half to even, saturates at 64 bits and then wraps. `CASE IS` is not PowerBASIC: `IS`
is an ordinary variable there. `\` and `MOD` round their operands first. Relations
are -1 and 0; `AND` and `OR` of relations whose right side calls nothing are the logical operators of
the IR, otherwise the bitwise ones. `STRING * n` pads and cuts to its length. `ASCIIZ * n` holds the
characters before the first NUL of what is stored into it, at most n - 1 of them; `LEN` is that
length and `SIZEOF` is n. `HEX$`, `OCT$` and `BIN$` take the low 32 bits of their number and show a
value from -32768 to -1 at sixteen bits, as PB-Compiler's runtime does: `HEX$(-1&)` is `FFFF`. A
comparison with a `DWORD` runs unsigned on 32 bits unless the other side is a `QUAD`, a real or the
result of arithmetic, which the x87 holds: `4000000000 > l&` is false for `l& = -1`. `SHIFT RIGHT` is
logical, `ROTATE` moves the bits of the variable's own width.

The IR's structs hold no strings, so a `TYPE` record is one variable per field, an array of records
one array per field, and a record parameter one parameter per field; assignment and `SWAP` copy field
by field.

## Scopes and procedures

Variables of the main program are locals of `Main` unless a procedure shares them (`DIM SHARED`,
`SHARED` in a procedure) or a `DEF FN` names them: those become globals. `STATIC` variables of a
procedure are globals of their own. A parameter is passed by reference where the procedure writes it
- assigns it, passes it on to a procedure, reads into it, counts a `FOR` with it - and by value
otherwise; an argument in parentheses, or one that is no variable, element or field, is passed as a
copy. `SUB S (x)` without `CALL` passes `x` by value, as PowerBASIC does. `COMMON [SHARED]` declares
its variables as `DIM [SHARED]` does, in globals.

A `FUNCTION` sets its result by its name (`F% = value`) or by `FUNCTION = value` (#4151). Both forms store
into the same result, converted to the function's type, and the last store wins. `EXIT FUNCTION` returns
what is stored so far, and a function that stores nothing returns 0 or `""`. `FUNCTION =` in a `SUB`, in
a `DEF FN` or in the main program is refused; PBC.EXE 3.50 stops there with error 446, "FUNCTION expected".

`CHAIN target$` ends the program and runs the one the target names. A translated program can run itself:
the target names it when the two names agree without their directories and extensions, so `CHAIN "T.EXE"`
of a program that runs as `T.dll` or `T.EXE` is a `CHAIN` to itself. The files are closed, and `Main`
runs the program again. The `COMMON` variables keep what the pass before left in them. Every other global
starts again: numbers are zero, the `DATA` are read from the first item, and the arrays of numbers are
cleared. The print column is kept, as the screen is. A target that names another program is error 53.
`CHAIN` in a `SUB` or a `FUNCTION` is refused with PLY1201. PB-Compiler hands the `COMMON` block over in
a file and starts the other program
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, docs/IR.md); the passes behave the same.

## Control flow

A body without jumps lowers to the structured statements of the IR. A body with labels, `GOTO`,
`GOSUB`/`RETURN`, `ON … GOTO`/`GOSUB`, `EXIT IF`, `EXIT SELECT` or an `EXIT`/`ITERATE` that leaves
more than the innermost loop becomes a state machine: a loop over a `switch` on the state, one case
per section between labels, with a stack of return states for `GOSUB`. Only the statements that hold
a jump are taken apart; the others stay structured inside their section.

Under `--dialect pb36` the parser reads `FOR EACH v IN array ... NEXT` (#4134, docs/PB36-LANGUAGE.md
"`FOR EACH v IN source … NEXT`"). It lowers the loop as PB-Compiler does, to a counted `FOR`: for a
one-dimensional array `a` or `a()`, a hidden counter `PLYEACHn&` runs from `LBOUND(a)` to `UBOUND(a)` and
copies the element it reaches into `v` before the body. pb36 no longer counts over a range, so
`lo TO hi [STEP s]` and `{lo TO hi}` are refused with PB-Compiler's message to write `FOR v = lo TO hi`;
a list of values, the removed `[ ... ]`, an array of more than one dimension (slices and generators are
not read yet) and any `FOR EACH ... IN` under pb35 are refused too. `FOR EACH = ...` is a loop over a
variable named `EACH` in both dialects.

## Arrays

Arrays are one flat IR array of any rank, the first subscript fastest as PowerBASIC lays them out. Arrays of constant bounds are allocated
where `Main` or the procedure starts; dynamic ones (`REDIM`, bounds that are no constants) keep their
bounds in variables, allocated by `DIM`/`REDIM`, copied by `REDIM PRESERVE`. `ERASE` frees a dynamic
array and gives a static one its first values. `OPTION BASE` sets the lower bound a dimension does
not give in the `DIM`, `REDIM` and `TYPE` statements after it in the source, up to the next one. `DATA` of the whole program, procedures included, is one table of strings with a read
position; `READ` converts as `VAL` does, `RESTORE label` moves to the first item after the label.

Under `--dialect pb36` the parser reads PB-Compiler's array initializer literals (#4127, docs/PB36-LANGUAGE.md
"Array initializer literals"): `DIM a%() = { ... }` of values, ranges `lo TO hi` (counting down where `hi`
is below `lo`) and spreads `..arr`. It lowers them as PB-Compiler does, to the `DIM` - from 0 to the count
of the elements less one where the statement gives no bounds - and one store per element through the
counters `PLYINITK&` and `PLYINITT&`; elements past the upper bound are dropped. An array with neither a
suffix nor a type takes the widest type of its elements, by PB-Compiler's rules (`Binder.cs`, `Widest`):
a real with an integer of more than four bytes is `EXT`, `/` types as `SINGLE` or `DOUBLE`, `^` as `EXT`,
`\`, `MOD` and the bitwise operators as an integer. An empty `{}` or one that mixes strings and numbers
gives such an array no type and is refused, and so is the bracketed `[ ... ]` that pb36 removed. Under
pb35 the literal is a syntax error that names pb36.

A pb36 `TYPE` may declare `SUB` and `FUNCTION` members among its fields (#4177, docs/PB36-LANGUAGE.md
"TYPE methods"). The parser lifts each to a procedure `Type.Member` of its own, after the `TYPE`, whose
first parameter `THIS` is the record, always by reference; the body names its result by the member's own
name. `o.M a`, `o.M(a)` and `o.M` call a member as a statement, the parentheses being the argument list;
`o.F(a)` and `o.F` call a `FUNCTION` member in an expression where the `TYPE` has no field `F`. A call is
resolved from the record's static type, read from the declarations without evaluating what names the
record, so `a(F()).M` calls `F` once; a member call on a value that is no record, or of a member the
`TYPE` lacks, is refused. A procedure that calls a member on a parameter, or gives a member one, takes that
parameter by reference, as the member may write it. pbc refuses a member call on an array element, which
this frontend makes as on any other record, and its x64 target does not hand a `REDIM` in a member back to
the caller's array, which this frontend does as for any `SUB`.

A `SUB` member named like its `TYPE` is its constructor (#4180, "Constructors"):
`r = Type(args)` calls it with `r` as `THIS`, which it overwrites in place, so it reads what `r` held; a
`TYPE` without one refuses the assignment. `USING r = Type(args)` declares `r` as the `TYPE`, runs the
constructor and defers `r.Dispose`; `USING r AS Type` does the same without a constructor, and the former
`USING r AS Type(args)` is refused with pbc's message. A `TYPE` without `Dispose` refuses the `USING`.
`DIM r = Type(args)` declares `r` as the `TYPE` and runs the constructor. `m = Type(args)` of a
nullable of the `TYPE` (#4208) runs it on the value `m` holds, which `m` then has; `DIM m AS Type? = Type(args)` is
refused, as in pbc.

pb36's `DEFER statement` (#4194, "DEFER") runs the statement when the enclosing block - a procedure body,
the main program, an `IF` branch, one pass of a loop - exits, normally or while a fault unwinds; several
run last-in-first-out. As pbc does, the rest of the block after a `DEFER` becomes the body of a try whose
finally is the deferred statement, so `EXIT SUB` and an error that a caller's handler takes run it too
(pbc skips it on `EXIT SUB`, PB-Compiler#1024, against its specification). A body that jumps - labels,
`GOTO`, `GOSUB`, `ON ERROR` - is a state machine, where a `DEFER` is refused.

A pb36 `PROPERTY GET P [AS T]` member (#4178, "TYPE properties") is lifted to a `FUNCTION Type.get_P`, a
`PROPERTY SET P [AS T]` to a `SUB Type.set_P` whose second parameter is `BYVAL VALUE`; a `SET` without `AS`
takes its `GET`'s type. Each accessor is a block up to `END PROPERTY`, a one-liner `= expression` (what a
`GET` gives, what a `SET` stores) or bodiless (the hidden field read, `VALUE` written); `PROPERTY P AS T` is
both bodiless accessors. As in pbc an accessor is a block when `END PROPERTY` starts a line before the next
member or `END TYPE`. Inside an accessor `FIELD` names the hidden field of `THIS`, which the record carries
only where some accessor names it. `o.P` reads through the `GET` and `o.P = v` calls the `SET` where the
`TYPE` has no field `P`; assigning a property without `SET` is refused, and so is a property as the target of
`INCR` or `SWAP`, as in pbc. Parentheses after an accessor's
name, the explicit setter parameter and `=>` one-liners are refused with pbc's messages.

pb36's compile-time generics (#4220, docs/PB36-LANGUAGE.md "Generics") are monomorphized right after
parsing (`PbGenerics`), so the lowering only ever sees plain `TYPE`s and procedures. `TYPE Box OF T` and
`TYPE Pair OF (K, V)`, each parameter optionally `AS NUMERIC` or `AS ANY`, become one `TYPE Box@Long` per
argument list a declaration names (`AS Box OF LONG`, `AS Pair OF (INTEGER, STRING * 5)`, nested ones
first), with their members; `SUB` or `FUNCTION Max OF T` becomes `Max@Long` per call, its type arguments
given (`Max OF LONG (a, b)`) or inferred from the arguments a parameter of type `T` takes: a literal by
its suffix or its value, a variable by its suffix, its declaration or its `DEFtype` letter, a function by
what it returns, a field by its `TYPE`, a property (#4178) by its `PROPERTY GET`, `FIELD` by its accessor,
a `DIM x = value` by its value, a constructor call `Type(args)` (#4180) among them, and an operator by the
rules the lowering types it with (#4166, #4233): `l& * 2` is a `QUAD`. A parameter `Box OF T` takes `T` from
the instance it is given, `T PTR` from a pointer. Aliases and `ENUM` names (#4242) count as the types they
name, for `NUMERIC` too, though `Box OF Handle` and `Box OF LONG` stay two types, as in pbc. A constructor
of a generic `TYPE` is refused, as pbc refuses it. An instance keeps the template's name for its result and stands
before the statement that first needs it; the templates leave the program. Refused as pbc refuses them:
the wrong number of type arguments, one `NUMERIC` rejects, arguments that infer two types or none, a
generic `TYPE` used without arguments, a duplicate type parameter, an instance that contains itself by
value. Under pb35 a generic is a syntax error that names pb36.
A ternary or `??` infers the wider of its two values as the binder widens them, a comparison an `INTEGER`. A
nullable (#4208) is a type argument of its own: `Box OF INTEGER?` is a box of nullables, `Box OF (INTEGER)?` a
nullable box, and `NUMERIC` rejects it. `T?` of a type parameter is refused, as pbc drops the mark and then
rejects what is done with the nullable. After type arguments parentheses are always the argument list, so
`S OF LONG (k)` passes `k` by reference.

pb36 also computes integer `+`, `-`, `*` and negation exactly (#4166, `ExactIntegerArithmetic`): over
operands of at most four bytes the result is the narrowest of `INTEGER`, `LONG` and `QUAD` that holds
every value the operands allow, a literal counting as its value and a nested exact operation as the range
it works out, so `A% * B%` is a `LONG`. A `QUAD` operand stays `QUAD` and wraps at 64 bits, and a store
into a narrower variable wraps there. `PRINT`, `STR$` and `WRITE` write every digit of a `QUAD`
(`ExactIntegerText`), where pb35 prints it as a real. Under `$ERROR OVERFLOW ON` the typing stays
PowerBASIC 3.5's in both dialects.

Also under pb36, `DIM x [AS type] = value` declares a scalar and then assigns the value to it (#4143,
docs/PB36-LANGUAGE.md "DIM with initializer"). A variable with neither a suffix nor an `AS` type takes the
type PB-Compiler's binder gives the value, by the same rules as an untyped array initializer: `42` an `INTEGER`, `100000` a `LONG`, `1.5` a `SINGLE`, `K% + 1` or `-K%` a
`LONG` and `N& * 2` a `QUAD` (exact arithmetic), `1 / 3` a `SINGLE`, a fixed-length string one of its
length. The name's DEFtype plays no part. The types are found where the scope is declared, after its other
declarations and in the order of the source, so a procedure's `SHARED x` is the main program's `x` whatever
its value made it. As in pbc, the name must be new: a second declaration, a parameter, the function itself,
or a statement or value that names it before its `DIM` is refused. pbc keeps `x` and `x%` apart where the
value of `x` is an `INTEGER`; here they are one variable, so an `x%` declared, or named before the `DIM`, is
refused too. A record or an `ASCIIZ` value, which pbc accepts, is still refused here. `FUNCTION f(...) [AS type] = expression` is a function whose body is the one assignment of its
result ("Expression-bodied FUNCTION"). Under pb35 both are syntax errors that name pb36.

pb36's operators (#4233, docs/PB36-LANGUAGE.md "Compound assignment", "Shift and rotate operators",
"IN membership test") are read by the parser. The lexer reads `<<`, `>>`, `>>>`, `<<>`, `<>>`, the
compound forms `+=` to `<>>=` and the removed `<<<`, `<<<=`, `|` and `|=` as one symbol each, none of
them pb35. `target OP= value` becomes `target = target OP value` with the target read on both sides, so a
subscript with an effect has it twice, as in pbc; a `PROPERTY` as the target runs its `GET` and then its `SET`; `FUNCTION OP= value` reads the result of the function it stands in. The
lowering refuses the bare name of a procedure, in parentheses or not, after `+=` and `-=` as pbc does, unless it
names a variable there or the result of the `FUNCTION`, or `FUNCTION` member, it stands in. The shifts bind looser than `+` and
`-` and tighter than the comparisons and work in the type pbc's binder gives the left operand: a
`DWORD` for `h??? XOR i%`, that of its operand for `ABS`, a `LONG` for a real. A rotate turns by the count modulo the width, `<<` and `>>>` by a count at or past it give 0, `>>`
gives 0 or -1 by the sign and is logical for `BYTE`, `WORD` and `DWORD`, and a negative count reads as a
large unsigned one. Constants are folded, so `DIM a%(1 << 3)` has a constant bound; plain operands stand in
the result as often as it needs them, any other is an argument of a helper (`PlyShl`, `PlyShr`, `PlySar`,
`PlyRol`), which keeps it evaluated once and in its place. `x IN lo TO hi` becomes `(x >= lo) AND (x <= hi)` and `x IN {a, lo TO hi}` the
`OR` of a test per element, each element a whole expression (`x IN {m ?? 1, a OR b}`); a bound without braces
ends before `??`, `AND` and `OR`. An `IN` without braces or `TO` stays `REPLACE`'s.

The pb36 ternary `IF(c, a, b)` (#4198, "Ternary IF()") is an expression of the arms' common type - the
binder's widest of two numbers, `STRING` of two strings, an error when they are mixed - that evaluates
only the arm the condition selects, an `IrConditional`; a constant condition is its arm, so `%N = IF(1, 3, 4)`
is an equate. The parser lowers `a ANDALSO b` to `IF(a, b <> 0, 0)` and `a ORELSE b` to `IF(a, -1, b <> 0)` as
pbc does, at the precedence of `AND` and `OR`. pb35 refuses all three.

An arm that needs statements first (the temporary of an argument passed by reference) holds them as an
`IrBlockValue`. `Lowering/PbLowerer.StatementsInValues.cs` takes these out when the function is complete: the
choice becomes an `IF` in front of the statement, and what the statement evaluates before it goes into
temporaries, so everything runs in the order of the source. The condition of a loop with such statements is
tested inside the loop; one tested after its body that an `ITERATE` reaches is tested at the start of each pass
but the first, statements included.

pb36's sized type names (#4262, docs/PB36-LANGUAGE.md "Sized type names") name the classic scalars in type
position only: `UINT8` is `BYTE`, `INT16` `INTEGER`, `UINT16` `WORD`, `INT32` `LONG`, `UINT32` `DWORD`,
`INT64` `QUAD`, so a variable may still be called `int16`. A user `TYPE` of the name wins, but for
a nullable: `INT16?` is `INTEGER?` whatever `TYPE` there is, as in pbc. The spellings
pb36 removed (`SBYTE`, `SHORT`, `DQUAD`, ...) are refused with the name that replaces them, in `SIZEOF`
too unless a variable or a `TYPE` has the name; `INT8`, `QWORD` and the wide integers are not read yet.
`SIZEOF(UINT8)` is 4, as in pbc: outside a type position the name is a variable's.

A pb36 nullable `AS T?` or `AS T ?` (#4208, "Nullable types") is a record of its own per type, `$NUL@T`, of an
`INTEGER` `HasValue` and a `Value` of `T` - a number, a string or a `TYPE`, no pointer and no string of a
given length. `x = NOTHING` clears `HasValue`, `x = value` sets both fields, `x = y` of a nullable of the same
type copies the record; one of another type is refused, as pbc refuses it. Read as a value it is its `Value`
after a test that raises error 5 when it is empty. The test is an `IrBlockValue` where the value is read, so it
runs after what stands before it in the statement and not at all in an arm that is not taken; a comparison or
a copy of a whole `TYPE` raises it too, where pbc's x64 target reads the empty one. `LEN` and `SIZEOF` take the
record, `x.Value` and `x.HasValue` written out are plain fields. `x ?? d` is `IF(x.HasValue, x.Value, d)` at the
loosest precedence, `x?.m` is `IF(x.HasValue, x.Value.m, d)` with the default of a `??` after it, else 0 or
`""`; a subscript of `x` is evaluated once. Where the `TYPE` has no field `m`, `x?.m` calls its
`FUNCTION` member `m` (#4177) or its `PROPERTY GET m` (#4178) on the value `x` holds, which the member may change, and not at all when `x` is
empty; as in pbc it takes no arguments there, and `x.m` of the nullable itself is refused.
`NOTHING` is reserved and stands nowhere else. As in pbc's lexer a `??` with a blank before it coalesces
and one glued to a name is the `WORD` suffix, refused where a digit, a string
or a `$` follows it (`a??15`) or a bracket or a string precedes it (`f(x)??5`).

pb36's `ENUM Name [AS type] ... END ENUM` and `TYPE Name AS type` (#4242, docs/PB36-LANGUAGE.md "ENUM
blocks", "Type aliases") name types before anything is lowered: an alias resolves to what it names, chains
transitively, and an `ENUM` names its type, `INTEGER` without `AS`. A name that is a type already, a
keyword or a `TYPE` among them, is refused, and so is a chain that comes back to itself. The members are
constants of the enum's type, which must be an integer one, on lines of their own or after commas; they
count up from 0 or from the value set before, a later one of the same name replacing the earlier. A member
folds to its constant wherever it is read, unless a variable of its name is in scope, and passed by
reference it is a copy. The first assignment to its name makes such a variable; as in pbc its value still reads
the member in the left operand of its outermost operator, whatever that holds, and where it is a name or a member
access alone (`q(Blue).a`, `r.F(Blue)`); the right operand, a call, `-`, `NOT`, an `IF()` and a `??` read the new
variable. Values and equates see the equates and members before them, and fold
with the bounds and lengths as pbc's constant folder folds them (64 bits, `+ - * \ MOD`, comparisons,
`NOT AND OR XOR EQV IMP`, the arm a constant `IF()` takes); in all four a member is its value even beside a
variable of its name. A member named `FIELD` or `VALUE` gives way inside a `PROPERTY` accessor (#4178) to the
accessor's own, but for those four. Exact arithmetic on a member or an equate is typed as on any value of its type, `%B + 1`
of an `INTEGER` a `LONG`, where a literal counts as itself. `T?` of an alias is the nullable of what it names,
and an alias may name a nullable, but not both at once. `ENUM` is no reserved word: without a name after it, it is a
variable, an array or a procedure. pbc lets a type name used again pass in some orders, and an `ENUM` of
reals or strings; both are refused here.

## Output

`PRINT` writes a number as `STR$` does, with a space after it, and the items before one that may raise
an error or change a variable before that one is evaluated, as PowerBASIC 3.50 prints them (#4104); `;`
and `,` separators, `TAB` and `SPC` are honoured, and a program that uses zones, `TAB` or `SPC` tracks
its output column. The text of a real follows PB-Compiler's runtime: a sign slot, no leading zero, the
exponent form below 1E-7 and from 1E7 (`SINGLE`) or 1E15 (`DOUBLE`) on. The helpers that do this -
`LEFT$`, `MID$`, `INSTR`, `VAL`, the number layout, the zones - are written in PowerBASIC in
`Lowering/PbHelpers.cs`, after PB-Compiler's portable runtime (LGPL-3.0), and lowered with the program
where it calls them.

The module's standard streams are a byte per character (`IrModule.StandardStreams` is `Latin1`, the
amendment of [ADR 0010](../adr/0010-ir-host-layer.md) for #3977): `PRINT CHR$(201)` writes the byte
`C9`, as the DOS program does, and `LINE INPUT` of the bytes `C9 CD` reads `CHR$(201) + CHR$(205)`.
C#, JavaScript, Python, Perl, C++, Go, Rust, the JVM and Visual Basic .NET write them so; a backend
that writes no standard stream refuses a program that prints or reads the keyboard with `PLY0104`.

## Files

`OPEN` in every mode (`INPUT`, `OUTPUT`, `APPEND`, `RANDOM` with its `LEN`, `BINARY`, and the older
`OPEN "O", #1, path`), `CLOSE`, `RESET`, `PRINT #`, `WRITE [#]`, `INPUT #`, `LINE INPUT #`, `GET` and
`PUT` of a variable, an element or a whole record, `GET$`, `PUT$`, `SEEK`, `KILL` and `NAME`, and the
functions `EOF`, `LOF`, `LOC`, `SEEK`, `FREEFILE`, `INPUT$(n, #f)` and `MKI$` to `CVD`, are calls of
the helpers in `Lowering/PbFileHelpers.cs`, which follow PB-Compiler's portable runtime. `MKE$` and `CVE`
are the ten bytes of an x87 extended real, as PowerBASIC 3.50 PBC.EXE writes and reads them (#4088): an
`EXT` is a double here, so `MKE$` widens it exactly - a subnormal normalised, an infinity or a NaN with
exponent 32767 - and `CVE` rounds the 64-bit significand once to the nearest double, ties to even,
subnormals too, and is error 5 on fewer than ten bytes. What PBC.EXE was not asked follows the x87 unit
itself: a NaN is made quiet and keeps the upper bits of its payload, and a significand without its integer
bit is the default NaN. The positions follow PowerBASIC 3.50 too: `SEEK` below 0, or below record 1 of a
RANDOM file, is error 63 and leaves the file where it is (#4102); it moves a file written in sequence too,
and what is written next goes over what is there, as PB-Compiler's DOS build does it, with zeros up to a
position past the end. A `FIELD` window past the end of the record is error 50, the windows before it in the
statement bound (#4103). `EOF` of a file written in sequence (OUTPUT or APPEND) is error 54 and its `LOC` is
0, while `SEEK` is its length unless a `SEEK #n` moved it; `LOC` of a file read in sequence counts the
128-byte blocks read (#4104). A RANDOM file counts records: `SEEK #n, r` goes to the start of record r,
`SEEK(n)` is the next record and `LOC(n)` the last one read or written, and a `GET` or `PUT` leaves the file
at the start of the record after the one it reached, whatever the size of the value (#4105). `INPUT$(n, #f)`
reads only a file opened for INPUT and checks before it reads: a BINARY file is error 54, a RANDOM file 62,
a negative count 5 and a count past the longest string 15, the file staying where it is; a count past the
end of the file is error 62 with the file at its end (#4106). `GET` and `PUT` of a BINARY file name a byte
from 0, as `SEEK` does, those of a RANDOM file a record from 1; a position below the first is error 63, and
`GET$` of a negative count error 15 (#4116). `INPUT` of the keyboard reads one line, as `LINE INPUT` does,
and takes its variables from it: a field the line lacks is empty and one past the last variable is dropped
(#4107). The file helpers keep a table of the file numbers 1 to 15 in global arrays. A file read, or opened
for `RANDOM` or `BINARY`, is read whole when it is opened - one character per byte, through the host's files
as Latin-1 text with nothing translated - and written back whole when it is closed if the program wrote to
it; one written in sequence is appended to the host's file in pieces, until a `SEEK` moves it and it is held
whole too. `END`, the end of the main program and an error close every file. A record is laid out as
PowerBASIC lays it out in memory: integers little-endian, reals in IEEE 754, `STRING * n` as its characters,
`ASCIIZ * n` as its characters followed by NULs up to n bytes; read back, it ends at its first NUL, or takes
all n bytes where they hold none, as PB-Compiler's build reads it. A line `PRINT #` or `WRITE #` writes ends
with a carriage return and a line feed, as PowerBASIC 3.50 PBC.EXE writes it (#4080), and a trailing `;` or
`,` ends none; reads take the line ends as the Strings section says. A path's backslashes are the host's
slashes.

`FIELD #n, width AS name$, ...` makes each variable a blank string of its width and registers its window
on the file's record, the first window of the statement at the start of the record and each next one
after it; a window reaching past the record's length is error 50 (#4103). A bare `GET #n, r` reads one record of
the file's length, zeros past the end of the file, and puts each window into its variable; a bare `PUT`
gathers the variables, each cut at its window, into a blank record and writes it. Every window of the
program has a number the frontend gives it, and a bare `GET` or `PUT` reaches the windows of its own
procedure and those of a variable the main program shares; a variable whose file has no window for it
stays as it is. Opening a file number again drops its windows. The variables are copies, not views of one
buffer: windows that overlap are gathered in the order of their `FIELD` statements, and a variable
assigned with `=` stays a window. `SETEOF #n` ends a `RANDOM` or `BINARY` file where the program is in it,
cutting it or lengthening it with zeros.

An error the program does not handle writes `Error n` with PowerBASIC's number (52 bad file number,
53 file not found, 55 already open, 57 any other failure, 62 input past end, 67 too many files, 75
access denied, 76 path not found) and ends the program with the exit code 3, as PB-Compiler's
runtime does.

## Errors

`ON ERROR GOTO label` arms a handler, `ON ERROR RESUME NEXT` goes on after a statement that fails,
`ON ERROR GOTO 0` disarms; each clears `ERR`. `RESUME` and `RESUME 0` run the statement that failed
again, `RESUME NEXT` the one after it, `RESUME label` goes to the label; each clears `ERR`, and one
where no error happened is error 20. `ERROR n` raises error `n`, `ERRCLEAR` clears `ERR` and as a
function answers it first, `ERL` is the last numeric label passed. A body with `ON ERROR` or `RESUME`
is a state machine in which every statement, also inside blocks and loops, starts a section and
records it and the section after it; the machine's loop catches what a statement throws. Without a
handler armed in the procedure the error goes on to its caller, as it does from a procedure without
`ON ERROR`; what reaches the main program unhandled is written as `Error n` and ends the program with
the exit code 3. A handler stays armed while it runs, so an error in it goes to it again. In a program
with `ON ERROR` the runtime's errors throw; in one without, they end the program where they happen. A
division by zero, an index outside an array and an overflow of the IR are errors 11, 9 and 6; `READ`
past the last `DATA` item is error 4, and `REDIM PRESERVE` that changes a dimension other than the
last of an array that has elements is error 9. `$ERROR` metastatements are read and ignored: integer
arithmetic wraps as without `$ERROR OVERFLOW`.

`EXIT FAR AT label` (#2358) takes the same way, as PB-Compiler's lowering takes it: the body that runs
it is a state machine that notes the label, and a later `EXIT FAR`, at any depth of calls, sets `ERR` to
a value no error has (-32768) and throws. Every machine on the way passes it on unhandled, also one
with a handler armed, until the one that noted a label: there `ERR` is cleared and the program goes on
at the label, the procedures called since abandoned. A later `EXIT FAR AT` notes another label. An
`EXIT FAR` with no label noted ends the program as an unhandled error does, `Error-32768`; PB-Compiler's
build crashes there.

`$ERROR NUMERIC`, `OVERFLOW`, `BOUNDS` and `STACK` (#2465) switch on PowerBASIC's run-time checks.
PowerBASIC wants these metastatements before any statement, so the last one of each check holds for the
whole program; `$ERROR` without a check, or without `ON` or `OFF`, is refused.
- `OVERFLOW`: a signed `INTEGER` or `LONG` sum or difference, and a product of two `INTEGER`s, that
  leaves its type is error 6. A product of a `LONG` is a `DOUBLE` the x87 holds in full: `PRINT`
  shows all of it, and only a store into a narrower integer is error 6. A `DWORD` wraps.
- `NUMERIC`: a `FOR` counter that passes the end of its type is error 6.
- `BOUNDS`: an index out of its array is error 9, as it always is here.
- `STACK`: every procedure takes its frame from a modelled DOS stack on entry and gives it back however
  it ends. Error 201 is raised when the stack is used up. The frame is six bytes for the return address
  and the frame pointer, plus the procedure's parameters and locals; the stack has `$STACK n` bytes,
  else 32768. Runaway recursion is then error 201 at a depth like PowerBASIC's, not a crash of the host.

## PRINT USING

`PRINT USING`, `PRINT #n, USING` and `USING$` hand the format to the helpers of `PbUsingHelpers`,
converted from FreeBASIC's runtime (`src/rtlib/io_printusg.c`, LGPL-2.1-or-later), which read it as the
program runs, so a format may be any string expression. Each value writes the text of the format up to
its field, the field and the text after it; the format starts again after its last field. The string
fields are `!`, `&` and `\ \`; the numeric field has `#`, `.`, `,`, `**`, `$$`, `**$`, a leading or
trailing `+`, a trailing `-`, `^^^` to `^^^^^`, `&` for a number in its shortest form, and `%` in front
of a number too wide for it; `_` writes the character after it. A real in a field without an exponent
is rounded as PB-Compiler rounds it: the value times ten to the decimals, to the nearest integer, a
tie to the even one. The values are evaluated before the format is handed over, so that a `USING$`
among them does not disturb it.

## Array parameters and array fields

A procedure takes an array (`SUB S (a() AS INTEGER)`, called `S x()`) as a parameter of the IR for
each bound, lower and upper of every dimension, then one for each array that holds the elements - one,
or one per field of an array of records. Its rank is the most subscripts the procedure gives it, or the
dimension `LBOUND`, `UBOUND`, `DIM` or `REDIM` names. A procedure that resizes the array - `REDIM`,
`ERASE`, or a procedure it passes the array on to that resizes it - takes them by reference, so the
caller sees the new array and its bounds; one that does not takes them by value, which shares the
elements all the same. An array of another element type or rank is a type mismatch. A `STATIC`
array of a procedure with constant bounds is a global of the module.

A `STATIC` dynamic array of a procedure and a shared dynamic array of the main program live in
globals too (`tests/fixtures/powerbasic/arrays/SHARRAY.BAS`). A shared array of the main program is
dynamic when the main program resizes it, when it has no constant bounds, or when a procedure
`REDIM`s it or passes it to a procedure that resizes it. A `REDIM` in a procedure that declares no
array of that name itself resizes the shared one; one in a `DEF FN` makes the function's own array,
as PB-Compiler's build does. The bounds are globals of `LONG`. The IR never assigns an array global
anew nor passes one by reference, so the elements are a field of one object of the module's own
(`Lowering/PbLowerer.HeldArrays.cs`), a class `PlyArrays` that `Main` makes first: `REDIM` stores a
new array into the field, and a procedure that resizes the array takes the field by reference. A
`STATIC` dynamic array starts without elements, `UBOUND` -1, and keeps its elements and bounds from
one call to the next.

An array field of a `TYPE` (`v(1 TO 3) AS INTEGER`, also of two dimensions or of records) is one
field per element, named like `v(1)`, in its place among the other fields and the first subscript fastest, so that a
copy, `LEN`, `GET`, `PUT` and a record passed to a procedure treat it as the record lays it out. A
constant subscript names the element's field; one that is no constant selects among them, reading by a
chain of conditionals and writing by a switch, and is error 9 outside the bounds of its dimension. An
array field holds 1 to 1024 elements here. PB-Compiler's runtime differs in three places, where the
frontend keeps PowerBASIC's rules: an element of an array field passed to a procedure by reference is
written by it, a resize that a procedure forwards to another reaches the caller, and a subscript
outside an array field is error 9 (PB-Compiler's x64 build reads past the field).

## The keyboard

The keyboard is standard input, read whole the first time the program asks for a key, as the table's
file 0. `INPUT` prompts once - its prompt, with PowerBASIC's `? ` after a semicolon or without a prompt,
nothing more after a comma - and then reads a field per variable as `INPUT #` reads a file: up to a
comma or the end of the line, a quoted field to its closing quote, so a line with too few fields goes on
to the next, as PB-Compiler's runtime reads it rather than asking again with `?Redo from start`.
`LINE INPUT` reads the rest of the line, `INPUT$(n)` the next `n` characters and `INKEY$` the next one,
the end of a line included. At the end of the input a field is empty, a number 0, and `INKEY$` an empty
string. Event traps - `ON KEY`, `ON TIMER`, `ON COM`, `ON PEN`, `ON PLAY`, `ON STRIG` - are refused.

## The run-time library

`RND` is PowerBASIC's own generator, as PB-Compiler's runtime has it: `seed = seed * 1103515245 + 12345`
in 32 bits from the first seed `&H12345678`, the answer the high word's low fifteen bits over 32768, a
`SINGLE`, so a program draws the numbers it draws under DOS. `RND(n)` draws the next number whatever `n`
is, `RND(a, b)` is the `LONG` `a + FIX((b - a + 1) * RND)`. `RANDOMIZE n` stores `CLNG(n)` as the seed;
`RANDOMIZE` alone seeds from the clock, the days since 1970 times 8640000 XOR the hundredths since
midnight. The clock is the host's wall clock in its local zone: `TIMER` the seconds since midnight in
hundredths, `TIME$` `HH:MM:SS`, `DATE$` `MM-DD-YYYY` by Howard Hinnant's days-to-civil algorithm.
`DELAY n` and `SLEEP n` wait `n` seconds rounded to hundredths; `SLEEP` and `SLEEP 0` wait for a key and use
it up, and `INSTAT` is -1 while standard input has a key left. `COMMAND$` is the program's arguments a
space apart.

The screen is the text the program writes, as PowerBASIC writes it to a file or a pipe. `COLOR`, `WIDTH`,
`PALETTE`, `BEEP` and `SOUND` do nothing, though their arguments are still evaluated; `SCREEN` and the
graphics are refused. A program that reads the cursor with `POS` or `CSRLIN` or moves it with `CLS` or
`LOCATE` keeps `PRINT`'s column and row: a line end moves the row down to the bottom of a 25-line screen,
`CLS` homes the cursor and `LOCATE row, column` moves it without writing anything, a left-out argument
keeping its place. Inside a `PRINT` the items before `POS` or `CSRLIN` are written before it is read.

## Strings, the environment and the directories

`TALLY`, `EXTRACT$`, `REMOVE$`, `VERIFY` and `INSTR` with `ANY` search as PB-Compiler's runtime searches:
occurrences do not overlap, an empty match occurs nowhere, `ANY set` stands for any one character of the
set, and a start before the string is its first character. `REMOVE$(s, ANY set)` takes the characters of
the set out. `REPLACE find WITH replacement IN target` replaces every occurrence in a string variable,
an array element or a field; `REPLACE ANY` is refused. `LSET` and `RSET` write a value into the length
the target has, blank-padded or cut, `ASC(s, n) = code` replaces one character and changes nothing outside
the string, and `ASC(s, n)` reads one, 0 past the end. `TRIM$` takes the blanks off both ends, `CHR$(a,
b, ...)` is the characters of the codes one after the other. `ENVIRON$(name)` is the host's variable,
empty where it is not set; `ENVIRON$(n)` is refused. `DIR$(mask)` starts a search of the directory the
mask names and `DIR$` goes on with it, matching names without regard to case, `*` any run of characters
and `?` any one; a directory counts as an entry like a file. `MKDIR` and `RMDIR` are the host's, failing
with errors 75 and 76; `CHDIR` to a directory that is there makes it the one relative paths are in.

A string the program builds is at most 32750 bytes, or what `$STRING n` gives, as PB-Compiler's
Ir/IrModule.cs `StringLengthLimitFor` holds it (#3985): 1006, 2030, 4078, 8174, 16366 and 32750 bytes for 1,
2, 4, 8, 16 and 32 KB, 32750 for any other value. A concatenation, `STRING$`, `SPACE$`, `REPEAT$` or `INPUT$`
of a file past it is error 15, "String too long", before the string is stored; a constant within it is not
checked. So are `GET$` and a line or a field `LINE INPUT #` or `INPUT #` reads (#3993): the variable keeps
its value and the next read takes what follows. Lines and fields are read as PowerBASIC 3.50 PBC.EXE reads
them under DOSBox-X, whole however long: a line ends at a carriage return, which takes the line feed after
it along, and a line feed anywhere else is part of the line; the keyboard, standard input here, also ends a
line at a line feed, so an empty line is an empty field there and a quote not closed on its line ends with
it, and `LINE INPUT` keeps at most 252 characters of it. A field skips the blanks, tabs and line feeds
before it; one that opens with a quote runs to the closing quote, across line ends, and takes the blanks and
then the comma or line end after it along, anything else being the next field; one without quotes runs to a
comma or a carriage return, drops its tabs and line feeds and keeps its trailing blanks. An empty or blank
line is an empty field. PB-Compiler's portable run time ends a line at a line feed and reads 1024 bytes of
it, and its DOS target 255 (Hawkynt/PB-Compiler#996).

## ARRAY SORT and ARRAY SCAN

`ARRAY SORT a(start) FOR n` sorts the `n` elements from `start` on, by default the array's lower bound
and every element from there to its upper bound, with PB-Compiler's insertion sort: it is stable, so equal
elements keep their order, and `TAGARRAY t(s)` moves the elements of `t` from `s` on as the keys move.
`DESCEND` reverses the order. `ARRAY SCAN a(start) FOR n, relation match, TO v` puts into `v` the position,
counted from 1 at the start element, of the first element the relation holds for, or 0; the match takes
the element's type first, so an integer array is scanned for `6.6` as for 7. `FROM x TO y` compares a
string over its characters `x` to `y`, the match of a scan as a whole. The statements are written out as
loops in the frontend's own PowerBASIC before they are lowered. An array of more than one dimension or of
records, `FROM` on numbers and a clause that does not belong to the statement are refused with PLY1202;
`COLLATE` with PLY1201.

## Bits, records and the differential battery

`BIT SET v, n`, `BIT RESET v, n` and `BIT TOGGLE v, n` change bit `n` of an integer variable, element or
field, counted from 0 at the low end; a bit outside the variable's width changes nothing, and the result is
read back in the variable's own signedness. Two records of one `TYPE` compare with `=` and `<>` byte by
byte, as PB-Compiler compares them, so a field holding a negative zero differs from one holding zero; a
record against a value or a record of another `TYPE` is a type mismatch (PLY1202). `SIZEOF` is the bytes a
variable, a record or a `TYPE` takes, a dynamic string's handle being 2. `CVI`, `CVL` and the other `CV`
functions take an optional position, 1 being the first byte and 0 read as 1. Bounds may be written
`lo : hi` as well as `lo TO hi`; `DIM DYNAMIC`, `DIM STATIC` and `DIM HUGE` declare the
array as `DIM` does (`DIM ... AT` lays one over memory, below). `DIM VIRTUAL` makes a dynamic array whose
bytes, in pages of 16 KB, it takes from 32 MB of expanded memory, the most LIM EMS 4.0 reaches: past
them it is error 7, and `ERASE` and `REDIM` give the pages back. `FRE(-11)`, written so, is the
expanded memory no `VIRTUAL` array holds; every other `FRE` evaluates its argument and gives 32767, as
PB-Compiler does, since the frontend keeps no heap of its own a program could measure. PB-Compiler's
hosted build keeps the pages of an erased array and adds a spare page to each, so a program sees the
difference only in the exact numbers. The comparison operators may have blanks between their
two characters (`> =`, `< =`, `< >`). A name with a period whose part before the first period is no record
is one variable, `Max.X` being a name like `MaxX`.

## Memory by segment and offset

A translated program reaches no absolute memory, so it gets a megabyte of its own standing in for DOS's,
as PB-Compiler's hosted builds do (`Lowering/PbLowerer.Memory.cs`, `PbMemoryHelpers.cs`): the byte at
segment * 16 + offset, both taken as unsigned words, wrapped to twenty address lines. It starts zeroed
and is made only by a program that uses it. `DEF SEG = segment` sets the segment `PEEK`, `PEEKI`,
`PEEKL`, `PEEK$`, `POKE` and `POKE$` reach, `DEF SEG` alone segment 0, the segment before the first
`DEF SEG` too. `POKE` keeps the low byte of its value; `PEEKI` and `PEEKL` read two and four bytes
little-endian with a sign. `DIM a(bounds) AT segment` lays an array of numbers over memory at offset 0
of the segment it evaluates at the `DIM`, its elements first subscript fastest, as PowerBASIC lays them
out, so that `PEEK` and a second array laid over the same segment see what it stores. `ERASE` unmaps
it: the segment becomes 0. Refused with PLY1201: an array of strings, records or `EXT` laid over memory,
`REDIM` of one, one passed to a procedure, an element of one passed by reference, `POKEI` and `POKEL`
(which PB-Compiler does not bind either).

`REG n, value` and `REG(n)` set and read the registers `CALL INTERRUPT` passes, kept as DOS keeps them
for it: 0 the flags, then AX, BX, CX, DX, SI, DI, BP, DS and ES, as words; another number is left alone
and reads 0. `CALL INTERRUPT` answers the services a program asks for most as PB-Compiler's hosted
runtime answers them (`PbRuntimeHelpers.cs`, from its `PortableRuntime.Interrupts.cs`), the carry
cleared: INT 21h with AH 01h, 07h and 08h a key of standard input (01h echoed), 02h a character out, 0Bh
whether a key waits, 2Ah the date, 2Ch the time, 30h the version 5.0 and 4Ch the end with a return code;
INT 10h with AH 00h a mode set as a clear screen, 02h and 03h the cursor placed and read, 0Eh a character
out; INT 16h with AH 00h a key and 01h whether one waits; INT 1Ah with AH 00h the timer ticks since
midnight. Any other service sets the carry and leaves the registers as they were. A constant interrupt
other than 10h, 16h, 1Ah and 21h reaches the machine and is refused with PLY1201 (`CALL INTERRUPT &H13`).

## Unions

A `UNION` (`Lowering/PbLowerer.Unions.cs`) is held as a fixed-length string of its bytes, as many as its
largest field takes and NULs at first, so that a copy, `LEN`, `SIZEOF`, `GET`, `PUT` and a field of a
`TYPE` see it as PowerBASIC lays it out. Every field starts at offset 0, an element of an array field at
its place in the array, the first subscript fastest. A field is read from the bytes at its offset as a
record field is read, and written by replacing those bytes; a record or a union inside a union is reached
the same way, field by field. A union passed to a procedure is passed by reference, a field of one that
is a union or a record by value.

## Pointers

`VARPTR`, `VARSEG` and `VARPTR32` (`Lowering/PbLowerer.Pointers.cs`) need a place in memory, so a variable
or an array of numbers of the main program whose address the program takes anywhere lies in the megabyte
of the section above, each at offset 0 of segments of its own: the variables, records and fixed-length
strings from segment `&H1000` (192 KB of them), the arrays from `&H4000`, allocated where their `DIM` or
`REDIM` runs; past `&H8000` that is error 7. Such a variable is read and written through the bytes
there, so `PEEK` with `DEF SEG = VARSEG(x)`, a pointer and the name all see the same value. `VARPTR` is
the offset as a `WORD`, `VARSEG` the segment as an `INTEGER`, `VARPTR32` both as a `DWORD`, segment in the
high word. A variable declared `AS type PTR` holds such a `DWORD`; `@p` is the value of the type at it,
`@p[i]` the element `i` values of the type after it, `@p.field` a field of a record it points at, and
`p + n` moves its offset by `n` bytes. A `TYPE`'s field may point at the `TYPE` it is declared in (#4252), the node of a list or a tree; a pointer to a `TYPE` declared later is refused, as PBC.EXE 3.50 refuses it (Error 524). A pointer passed `BYVAL` for a parameter passed by reference passes
what it points at, as PowerBASIC passes its address; a number passed `BYVAL` stays a copy. A place in
memory passed by reference is copied into a temporary that is written back after the call: a function's
value is taken first, so an item of the same statement before the call that reads the place already sees
what the call wrote. Arrays hold their elements with the first subscript fastest, as PowerBASIC does,
which is also what keeps the elements in their places when `REDIM PRESERVE` changes the last dimension. A
fixed-length string starts as NUL bytes, as PB-Compiler's build starts one. Refused with PLY1201: the
address of a dynamic string, of a variable of a procedure or a parameter, of an `EXT`, of a field of a
union, a pointer to a dynamic string, `STRPTR`, and `REDIM PRESERVE` of an array that lies in memory for
its address.

Code has no address in memory here. `CODEPTR` and `CODEPTR32` of a label give the number of the label's
section in the state machine of its body, and `GOTO DWORD` and `GOSUB DWORD` go to the label of the body
whose number they are given, a `GOSUB` returning after it; any other number is error 5. `CODEPTR` of a
procedure, or of a label of another procedure, is refused with PLY1201.

## Inline assembler

A line `! instruction`, or a statement `ASM instruction`, is read as PB-Compiler's text assembler reads it
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Asm/TextAssembler.cs): a mnemonic, operands
split by commas, registers by name, `BYTE PTR` and `WORD PTR`, `ES:` or `DS:` before a place, a place in
brackets of `BX`, `BP`, `SI`, `DI` and a displacement, numbers in PowerBASIC's radixes or with an `h`, a `;`
comment, and every other name a variable or a label of the program. The registers are the ones of `REG`:
the flags, AX to DI, BP, DS, ES, and SP. The helpers compute every instruction as the Intel 64 and IA-32
Architectures Software Developer's Manual, vol. 2, gives it: `MOV`, `XCHG`, `ADD`, `ADC`, `SUB`, `SBB`, `CMP`,
`AND`, `OR`, `XOR`, `TEST`, `INC`, `DEC`, `NEG`, `NOT`, the shifts and rotations, `MUL`, `IMUL`, `DIV`, `IDIV`,
`CBW`, `CWD`, `PUSH`, `POP`, `CLC`, `STC`, `CMC` and `NOP`. They set CF, PF, ZF, SF and OF. A variable may be
a `BYTE`, an `INTEGER` or a `WORD`; a byte written to a word leaves its high byte as it is. A parameter
passed by reference is refused with PLY1201: its name is the slot of a far pointer there. A place in memory is the memory `PEEK` and `POKE` see, and a place
through `BP`, like the stack of `PUSH` and `POP`, lies in segment &H9000. A jump, `LOOP` and `JCXZ`
become an `IF` with a `GOTO`, so their targets are the labels of the program. `INT` asks the services
`CALL INTERRUPT` answers. A division by zero, or one whose quotient does not fit, is error 11, as
PB-Compiler's lifted targets give it; that is a hypothesis, since the processor raises INT 0 and what
PowerBASIC 3.5's run time does with it, error 11 or DOS's "Divide overflow" abort, is not established. Ports,
`CLI`, `STI`, `HLT`, `PUSHF` and `POPF`, the coprocessor, the vector units, far jumps, `INT` of another
vector and any other instruction are refused with PLY1201 naming the instruction. A malformed line, or
one whose width is unknown or whose operands are of two widths, is PLY1202.

A `STRING` variable read as a word is its handle in the string manager (#3878), as PB-Compiler's portable
run time models the DOS one (docs/BACKENDS.md, Runtime/Portable/PortableRuntime.AsmHandles.cs): a number 1
to 255 for each string variable the inline assembler names, 0 while it is empty; a program that names more
is refused with PLY1201. `CALL GetStrLoc` (or `GET$LOC`) pops a handle and answers CX = its length and
DX:AX = F000h plus the handle : 0, a place whose offsets index the string's characters; `CALL GetStrLen`
(or `GET$LEN`) answers the length in AX and CX. A string of the main program that the inline assembler
names is held in the table of the handles, so an instruction anywhere, `PEEK`, `POKE`, `PEEK$`, `POKE$` and
a pointer reach its characters, and what they write is the BASIC string. A string of a procedure is a
variable of one call: it is in the table only while an instruction of that procedure reaches memory or the
string manager. A handle of no string, one of a procedure used outside its instructions, and a place past
the end are error 5. `GetStrAlloc`, `RlsStrAlloc`, a handle written to a `STRING` variable, a `CALL` of
anything else and a string parameter passed by reference are refused with PLY1201.

## Not imported yet

Devices, event traps, the graphics screen (`SCREEN`), `CHAIN` to another program or in a procedure, the instructions of the machine in inline assembler, `CALL ABSOLUTE`, a
`CALL INTERRUPT` of the machine, `$LINK` of object files, and an element of an array field with a subscript that is no constant passed to a
procedure that writes it. Each is refused with PLY1201 naming the construct.

## Diagnostics

| Code | Meaning |
| --- | --- |
| [PLY1200](../errors/PLY1200.md) | syntax error, unbalanced `$IF`, `$INCLUDE` nested too deep |
| [PLY1201](../errors/PLY1201.md) | a construct not imported yet |
| [PLY1202](../errors/PLY1202.md) | an undeclared name, label, type or field, a wrong argument count, a type mismatch |
| [PLY1203](../errors/PLY1203.md) | an `$INCLUDE` file that is not found |

## Tests

`Polypiler.Tests/Frontends/PowerBasic` runs the programs of `tests/fixtures/powerbasic/programs` (the
golden programs of PB-Compiler with the output its runtime prints, LGPL-3.0, at the pin of
`tests/fixtures/powerbasic/programs/README.md`) and of `tests/fixtures/powerbasic/frontend` on the IR
interpreter, every construct above as a small program, and every refusal. The acceptance test
translates the programs to C#, compiles and runs them, and compares the output.
