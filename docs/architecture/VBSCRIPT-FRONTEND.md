# The VBScript frontend

**Status:** implemented for VBScript 5.8 ([#1133](https://github.com/Hawkynt/Polypiler/issues/1133)); its parser is
generated from a grammar ([#1613](https://github.com/Hawkynt/Polypiler/issues/1613), [ADR 1000](../adr/1000-grammar-described-frontends.md)).
Related: [grammars](GRAMMARS.md) · [classic Visual Basic frontend](VISUALBASIC-FRONTEND.md) · [pipeline](PIPELINE.md).

`polypiler translate <file>.vbs --from vbscript --to <target> --output <directory> [--vbscript-contract <file>]`
imports one script: `Option Explicit`, constants, `Dim`/`ReDim` (of any number of dimensions), functions, subs,
classes with fields and `Property Get`/`Let`/`Set`, every statement of the language, and the types
that the doc comments (`'@param`, `'@return`) or the contract file state.

A script is the classic Visual Basic module it is
([#1592](https://github.com/Hawkynt/Polypiler/issues/1592), [ADR 0300](../adr/0300-static-types-first.md)):
VBScript's values are VBA's `Variant`s, so `Lowering/VBScriptClassic.cs` writes its syntax tree as the
classic one and the shared component `Polypiler.Core.Languages.VisualBasic` lowers it - every value a
`Variant` with VBA's operations, typed by the shared framework as the classic frontend types its own, a
private procedure cloned per call signature, a public one keeping the `Variant` signature its host
calls it with, a contract an `As` clause. No value gets a type nobody proved. A unary plus is its
operand; VBScript's precedence is the parser's tree, kept as it is. Code outside a procedure is the
`Sub Main` of the module (`_TopLevel` where the script has its own `Main`), a variable it assigns
without declaring it is one of the module unless `Option Explicit` is on, and a script of constants
alone is a module of constants.

The built-in constants of Microsoft's list ([#1866](https://github.com/Hawkynt/Polypiler/issues/1866),
`Lowering/VbaIntrinsicConstants.cs`) are known in every scope, in any letter case, with the kind cscript
gives them: the strings `vbCr`, `vbCrLf`, `vbFormFeed`, `vbLf`, `vbNewLine`, `vbNullChar`,
`vbNullString`, `vbTab` and `vbVerticalTab`; the colors and `vbObjectError` as `Long`s; the comparisons,
days, week rules, date formats, message box buttons and answers, the tristate and the `VarType` kinds as
`Integer`s. A name the script declares itself is its own, and an assignment to a constant is refused, as
cscript refuses it: the name never becomes a variable of the module. VBA knows the same constants.

Classes are classic classes: a `Dim` or `Public` field is public, `Class_Initialize` runs in `New`,
`Property Get`/`Let`/`Set` are the classic accessors, `Set`, `Nothing`, `Is` and `Me` are the classic
ones. A member is bound statically where the framework proves the class of the object; where it does
not, the object is a `Variant` and the member is looked up when it runs, failing with VBScript's 438
"Object doesn't support this property or method" where the class has no such member. Where no object
of the script's classes can reach the host (#1746) - no `Set` and no `For Each` stores one into a
variable of the module, the result of a public procedure or a parameter of one passed by reference -
the members are private procedures the framework specialises by their calls: a member whose calls
all pass one kind is that clone (one per kind where they pass several), and a result of one kind on
every exit is of that type. An accessor whose signature is typed so is a plain method (`set_Value`),
since a property holds a `Variant`. A member a late-bound call reaches keeps its `Variant` signature,
and so do all members of a script one of whose objects escapes. An object a
`Let` stores, an operator, a condition or a built-in that does not look at the tag (`CStr`, `CLng`,
`Len`, …) reads raises 438 (91 for `Nothing`); `IsObject` and `TypeName` answer by the tag. `For Each x In a` takes any array value as
`For i = LBound(a) To UBound(a)` over a holder of its own, raises 438 over an object and 451 "Object
not a collection" over anything else. `For` takes bounds of text or `Empty` as Microsoft's cscript
does: text is a number or 13, `Empty` is 0, a `Null` bound raises 94 "Invalid use of Null", and the
counter starts in the widest kind of the start, the end and the step (`For i = 1 To "3"` counts in
`Double`s). The counter may be a variable of the module as well as a local (#1860): a name the top level
counts with is one, declared or not. The loop reads and writes that variable itself, so a procedure the
body calls sees the counter, and one that assigns it moves the loop on. Microsoft's cscript is the reference; where Wine's VBScript differs (13 for `CStr` of an
object, no 94 for a `Null` bound, an `Integer` counter), the oracle tests compare on Windows only. `On Error Resume Next`,
`On Error GoTo 0` and the `Err` object are the classic ones, and the error numbers are VBScript's. The bare `Err` read as a value is
its default member `Number` ([#1935](https://github.com/Hawkynt/Polypiler/issues/1935)), so
`If err = &h80070006& Then` compares the number. `TypeName` and `IsObject` see the object, `VarType` the type of its number (3), as Microsoft's cscript gives it.
Passing the object to a procedure or a member, or `Set` of it, is refused by name, because the
translation keeps only the number.

The operands of an expression, the arguments of a call and the parts of a `WScript.Echo` run left to
right, as cscript runs them ([#1925](https://github.com/Hawkynt/Polypiler/issues/1925)). The lowering
runs some work before the statement: the temporary of a `Variant` a built-in converts, a method's
receiver. Where an operand adds such work, every operand to its left that calls something is kept in a
temporary at the point it was evaluated, so `F(1) & Len(F(2))` calls `F(1)` first. A method of an
object reached through `Nothing` raises 424 after its arguments ran. cscript takes a variable operand
by reference and reads it only when the operator or the call takes it: `v & Bump()`, where `Bump` sets
`v` to 2, is `2x`. So in a script a call to the right of a variable runs in a temporary before the
variable is read. In parentheses, `(v)`, the variable is a value read where it stands. A standard module
shares the left-to-right order, but reads a variable where it stands: no oracle shows VBA's order.

VBScript's own forms (#1745) take the shared lowering under `Script`; the classic Visual Basic module
keeps refusing them. Under `On Error Resume Next` a `For`, a `For Each`, a `Do`, a `Select Case` and an
`If` with `ElseIf` resume statement by statement inside. An error in the head of a `For` or a `For
Each` goes on with the body, once, and its `Next` raises 92 "For loop not initialized" or 451; the head
evaluates the start, the end and the step, gives the counter the start and then converts the bounds,
so `For i = 1 To "abc"` runs the body with `i = 1`. An error in the tested value of a `Select Case`
skips the block, one in the test of a `Do` enters the body where the test comes first and leaves the
loop where it comes last, and an `ElseIf` whose test fails enters its branch. A `ByRef`
parameter the procedure assigns, or passes on to another, keeps its value in the signature the host
calls; the procedure leaves its last value in a global array of outputs however it ends, and a call that
passes a variable or an element of an array writes it back, also where the call fails. An expression,
a constant and a parenthesized argument (`Inc (k)`, `Inc(k)`, `Call Inc((k))`) are passed by value; one
variable passed twice, a module-level variable the procedure reaches itself and a field of a class are
refused, as a copy cannot tell them from a reference. The default member (`Public Default Property
Get`, `Function` or `Sub`) is the value of an object where a `Let`, an operator or a built-in reads it,
its result read as a value in turn, and what `o(1)` calls and `o(1) = v` stores into; `Set x = o`
copies the reference, a class without one raises 438, a wrong number of arguments 450 and the call of
`Nothing` or of a value that is no object 13. A `Property
Get` takes parameters, and the `Property Let` or `Set` of the same name takes them before its value.

`DateDiff` (#1968) counts the boundaries of its interval between two dates as the classic dialect
does ([Visual Basic frontend](VISUALBASIC-FRONTEND.md)); its dates are converted as `CDate`, a `Null`
one gives `Null`, and Wine's cscript, which implements it, agrees on every row.

A text converted to a date (#1970), by `CDate`, the parts of a date, `DateDiff`, date arithmetic or a
`Date` variable, is read as Microsoft's oleaut32 reads it. The reader is a conversion of Wine's
`VarDateFromStr` (`Lowering/VbaLowerer.DateTextHelpers.cs`, LGPL-2.1-or-later), brought to Microsoft's
cscript where Wine's differs: up to six numbers, a month name as any start of three letters or more
(`Sept`), `AM`/`PM` or `A`/`P`, `:` and `.` between the fields of the time, `/` and `-` between those
of the date; a day name is no date. The date takes the first order of month, day and year that makes
a real day, month first in en-US, where a script always runs, then the others, never year, day,
month for three numbers, and day, month, year first around a month name (`1-Jan-26` is 2026-01-01).
A year of two digits up to 49 is 20xx and beyond it 19xx, and a date of two numbers lies in the
current year. A text that is no date is read as a number (`CDate("45000")`, `Year("45000")`), and
one that is neither raises 13. The classic dialect reads day first under `--vb-locale en-GB`; de-DE
and fr-FR, whose names of months the frontend does not know, refuse a text read as a date by name.

A built-in function takes a `Variant` whose kind nothing proved (#1806). While the module is analysed
it keeps the value dynamic, so the framework sees the procedure and sends every call whose arguments
it proves to a typed clone (`Twice(16)` calls `Twice_Integer`), whose built-ins are the typed ones.
Where nothing is proven the argument is converted as cscript converts it: `CDbl` for `Sqr`, `Log`,
`Exp`, `Sgn` and the trigonometric functions, `CStr` for the string functions (a number or a
`Boolean` of the script as well), `CLng` for a count. `Int`, `Fix` and `Abs` keep the kind they are
given (an `Integer` for `Empty` and `Boolean`, a `Double` for a `String`, `Currency` and `Date` as
they are), and `Hex` takes the digits of an integer in its width and of any other number the `Long`
it rounds to (`Lowering/VbaLowerer.VariantBuiltins.cs`). `Null` gives `Null` through `Len`, `Left`,
`Right`, `Mid`, `InStr`, `UCase`, `LCase`, `Trim`, `LTrim`, `RTrim`, `StrComp`, `Int`, `Fix`, `Abs`
and `Hex`, as Microsoft's reference states, and error 94 through the others; Wine's VBScript raises
13 for `Trim`, `StrComp`, `Sqr` and `Log` of `Null`, so those oracle tests compare on Windows only.
In a script, `Round` and `String` of a `Variant` decide by what it holds when they run (#1967).
`Round` keeps the kind of every number, rounded to even (a `Currency` exactly, by its scaled integer),
gives the `Integer` 0 for `Empty` and a `Double` for a numeric string, and raises 94 for `Null`, as
Microsoft's cscript does. `String` raises 94 where its count or its character is `Null`, repeats the
first character of a string, and of a number takes the character of the low byte of its code converted
as an `Integer` (so -191 is "A" and 65601 overflows), as Microsoft's cscript does; a typed number takes
the same. Wine's `Round` gives a `Double` of the other kinds and Wine's `String` takes strings alone,
so those rows compare on Windows only. In the classic dialect `Round` and `String` of a `Variant` and a `Variant` that may hold
an array keep their refusal.

What the classic lowering does not take is a diagnostic, not a second lowering: a `Class_Terminate`
with statements, in the classic dialect a `Variant` that may hold an array passed or stored beyond the
locals of its procedure, a
store that replaces an array field of a class, a contract of an array or an optional parameter, and the
built-ins it lacks. Without `Option Explicit` a
name a procedure assigns is a local of its own; a name it only reads and nobody declares is not.
A built-in of the classic dialect that VBScript lacks is no built-in of a script: `Val` is the
script's own function where it declares one, and a call of it otherwise evaluates its arguments and
raises runtime error 13, as Microsoft's cscript does ([#1813](https://github.com/Hawkynt/Polypiler/issues/1813);
Wine's cscript raises 438).

`WScript`, the host's object, is no name the script declares (#1769): `WScript.Echo` writes a line
in a procedure as at the top of the script, with `Option Explicit` or without, unless a variable of
that name hides it (`Lowering/VbaLowerer.Host.cs`). Its arguments are joined by one space and written
as the host converts them - `Null` as `null`, a `Boolean` as `-1` or `0`, `Empty` as nothing, every
other value as `CStr` writes it.

The IR's host operations carry the members a command-line script uses (#1842):
- `WScript.Arguments` is `IrHostOp.Arguments`. It takes `.Count`, `.Length`, `(i)`, `.Item(i)` and `For Each`,
  which lowers to a counted loop over the arguments. An index outside them raises 9.
- `WScript.Quit [code]` is the host's exit, with the code as `CLng` converts it, or 0 without one.
- `WScript.StdOut` and `WScript.StdErr` write to standard output and error. `Write` writes the text of
  its argument as `CStr` gives it, `WriteLine` adds `vbCrLf`, and `WriteBlankLines n` writes n line ends.
- `WScript.StdIn` reads standard input, `IrHostOp.Input`, opened once per script at its first read (#1844).
  `ReadLine` gives the next line without its line end (`vbCrLf`, `vbLf` or `vbCr`), `ReadAll` the rest
  with its line ends, and `AtEndOfStream` reads a line ahead into a global that the next read takes
  first. A read at the end raises 62. `Read(n)`, `Skip`, `SkipLine`, `Line`, `Column` and `Close` are
  refused by name.
- `WScript.ScriptFullName` is `IrHostOp.Program`, the full path of the program that runs: in a translation
  the program the script became, as cscript gives the script it runs (#1874). `WScript.ScriptName` is
  its text after the last `\` or `/`. Both are read only.
- `Timer` is the seconds since local midnight of the shared clock (#2067): `HostWallClock` read once, moved by `HostLocalOffset` of that instant, its nanoseconds of the day divided into seconds, a `Single`. `Rnd` and `Randomize`
  are Visual Basic's own generator, converted from Wine's `dlls/vbscript/global.c` (LGPL-2.1-or-later)
  with Microsoft's constants: a 24-bit state, `&H50000` at the start, stepped by
  `state * &H43FD43FD + &HC39EC3`, the value `state / 2^24`. A negative argument seeds the state from its
  bits as a `Single`, 0 repeats the last value; `Randomize n` mixes the high word of `n` as a `Double`
  into the state and keeps its low byte, `Timer` where no number is given. A seed gives the numbers
  cscript gives (#1885).
- `Now`, `Date` and `Time` read the same clock
  ([#1936](https://github.com/Hawkynt/Polypiler/issues/1936)). The local time is the wall clock `w`
  read once and moved by the zone's offset at that instant, `w + HostLocalOffset(w) * 10^9`
  nanoseconds, of which the whole seconds `s` are taken floored in `i64`. The translation applies no
  time zone of its own: the host's zone and daylight saving are what the functions give, as cscript
  gives the machine's. `Now` is `25569 + s / 86400`, a `Date` with whole seconds, because
  1970-01-01 is day 25569. `Date` is that day without its time, and `Time` the time without its day. A
  clock before 1970 counts back. An argument is refused; cscript raises 450 where such a call runs.

The host's other members, its streams' other members, and `WScript` or `WScript.Arguments` as a value
are refused by name instead of as an undeclared variable. Wine's cscript has no streams and no `For Each`
over the arguments, and raises 5 for an index outside them, so those rows compare on Windows only. Wine's
cscript has no `StdIn` either (445).

`MsgBox` as a statement follows a host model, not cscript's output (#1923). cscript opens a modal
dialog there, which a console translation has no form for. So the prompt is evaluated first, then
the buttons, the title, the help file and the context, in order, and dropped, and the prompt is
written to standard output as `WScript.Echo` writes a value. `MsgBox` or `InputBox` used as a value is
refused by name: the button pressed or the text typed is an answer nobody gave, and a script must not
branch on an invented one. An argument left out before a comma (`MsgBox x, , t`, `F(, 2)`) parses;
the last one is never left out, as cscript's parser has it. A procedure of the script given one is
refused, as cscript passes it a `Variant` of the subtype Error (`VarType` 10), which the IR has no
form of, and so is a built-in function, which takes that value as it will. `FormatNumber` alone takes
one after its number, as the regional setting (#1937).

`FormatNumber` (#1937) writes the 15 significant digits `CStr` writes, rounded half away from zero
at the digits asked for: `FormatNumber(1.005, 2)` is `1.01` and `FormatNumber(-2.5, 0)` is `-3`, where
`Round` takes a tie to the even digit. The number is read as `CDbl` reads it. The digits and the three
tristates (`IncludeLeadingDigit`, `UseParensForNegativeNumbers`, `GroupDigits`) take `0` as off, `-2`
or an omitted argument as the regional setting, and any other value as on. The separators are the
locale's (`VisualBasicLocale`), and every locale the frontend knows has 2 digits, a leading zero, a
minus sign and groups of three. Wine's cscript leaves out the group separator after a carry into a new
group (`FormatNumber(999.996, 2)` gives `1000.00`), so those rows compare on Windows only.

A `Double` or `Single` negative zero is the text `-0` (#1814) through `CStr`, `&` and
`WScript.Echo`, as Microsoft's cscript writes it (`WScript.Echo Fix(-0.5)` prints `-0`); an integer
has no negative zero. The classic dialect keeps `0`, as LibreOffice writes it. Wine's cscript writes
`0` too, so those rows compare on Windows only.

## Pipeline

```mermaid
flowchart LR
  S[.vbs source] --> X[VBScriptLexer: tokens]
  X --> P[VBScriptParser, generated from vbscript.pgram: syntax tree]
  P --> K[VBScriptClassic: the classic syntax tree]
  K --> L[VbaLowerer of Polypiler.Core.Languages.VisualBasic: typed by the framework, IR]
  L --> V[IrVerifier]
  V --> M[IR module]
```

## Parsing

`Parsing/vbscript.pgram` is an overlay of the classic Visual Basic grammar
(`Polypiler.Core.Languages.VisualBasic/Parsing/vba.pgram`, `@extends`): VBScript is VBA's statements
and expressions without declared types, with `Class … End Class`, `Property Get/Let/Set` in classes,
`Execute`/`ExecuteGlobal`, only `Option Explicit`, and its own precedence - `Not` below the
comparisons, unary minus above `^` (`-2 ^ 2` is 4). The overlay replaces each rule of the base that
VBScript has with its own under the same name, removes what VBScript lacks (types, enums, `Like`,
`Imp`, `Eqv`, labels, the forms of a call statement in parentheses) and adds what only it has;
`polypiler-tooling grammar generate` makes `VBScriptParser.g.cs` of it. Keywords are token kinds of the
lexer (`@literals`), so the parser compares kinds, not text. A single-line `If` may end with `End If`,
after its last statement or after a `:`, as cscript takes it (#1879); right after a call without
arguments it is that call's first argument and a syntax error, as in Microsoft's cscript.
A name the top level declares twice, by `Dim`, `Const`, a procedure or a class, in any letter case, is
cscript's compile error "Name redefined" (#1882). A name no declaration makes a variable stays the
class's, so an assignment to it, `Set p = New P`, is Microsoft's run-time error 501 "Illegal
assignment" and the frontend refuses it; a local a procedure declares may take a class's name.
`With subject … End With` (#1881) evaluates its subject once into a holder the block declares, unless
the subject is a member of `WScript` or `Err`, which the frontend takes by name; a `.Member` with
nothing before it is a member of the innermost subject. The lexer tells the two dots apart: a `.` after
a name, a number or `)` is a member access, any other is the start of a `With` member, so `p .X` is no
member of `p`, as Wine's cscript reads it.

The lexer, `VBScriptLexer.cs`, stays written by hand as the token source (ADR 1000 decision 3): `Rem`
is a comment only at the start of a statement, `'@param` and `'@return` comments are tokens, and a
` _` continuation that a newline does not follow is an error - context a table of patterns does not
have. A script with a lexical error is not parsed.

VBScript's parser goes on after an error, as the hand-written one did, so that every error of a
script is a diagnostic (`PLY2600`): a missing keyword, symbol or name is reported where it is missing
and nothing is consumed (the `Expected*` and `*Name` rules), a statement that does not end where it
should is reported and skipped to the end of its line, and a token no expression starts with is
reported and skipped. The parser decides on the first token or two of an alternative; every error is
recorded only after an alternative is chosen, so no error is reported of an alternative given up.
`VBScriptParser.cs` is the hand-written half: the lexer's tokens as the token source, the hook of a
class body (`Class` cannot nest there, and its `Dim` declares a public field, as cscript's does), the errors and the
helpers that build the `VBScriptAst` nodes. The parse runs on a 64 MiB stack; a script nested deeper
than 200000 rules (about 9000 parentheses) is a syntax error.

The parser takes VBScript 5.8, not what only VBA takes ([#1725](https://github.com/Hawkynt/Polypiler/issues/1725)),
and cscript is the oracle (`VBScriptVbaOnlyFormsTests`). Where cscript stops at compile time, the
parser reports `PLY2600` on the same line, with cscript's wording:

- a counter after `Next` (`Next i`) is `expected end of statement, found 'i'`, the wording of every
  statement that goes on where it should end;
- a constant whose value is no literal is `expected literal constant, found 'A'`. Microsoft's cscript
  takes a number, a string, `True`, `False`, `Empty`, `Null` or `Nothing`, each also in parentheses,
  and a number with signs before it (`--1`, `-(1)`). It refuses another constant's name, an
  expression, and a sign before a string or a Boolean. Wine's VBScript, the oracle on Linux, is
  stricter: it also refuses the parentheses and a second sign, so those cases are compared on Windows
  only.

What cscript fails when it runs stays a runtime error. A `ReDim`, with or without `Preserve`, of an
array whose `Dim` gave it a size raises runtime error 10, "This array is fixed or temporarily locked",
at that statement (`Lowering/VBScriptFixedArrays.cs`, on the syntax tree before the lowering). The
variables of the `ReDim` before the fixed one are resized and those after it are not reached.
`On Error Resume Next` catches the error, and the array keeps its size. The declaration the name
resolves to decides: a local `Dim` or a parameter hides a field or a variable of the module, and a
field hides a variable of the module.

A `ReDim` of a local that held a scalar, an object or `Empty` (#1755) splits the local by live range
first (`Lowering/VbaLowerer.LiveRanges.cs`, on the syntax tree before the lowering): the definitions
of the local and the reads they reach form webs, and a web whose every definition is a `ReDim` becomes
a dynamic array of its own (`x_1` beside `x`), or the local itself where no read sees anything else.
So `x = 1 : ReDim x(5)` is an `Integer` and a `Variant()`, both typed. Where a scalar and an array reach
one read - `If c Then ReDim x(2)` and then `VarType(x)` - the local stays a `Variant` that holds the
array as the IR's `Sequence` tag (`Lowering/VbaLowerer.VariantArrays.cs`): `VarType` gives 8204,
`TypeName` `Variant()`, `IsArray` `True`, and an element, `UBound`, `LBound` and `ReDim Preserve` take
the array from it; an operator on it, or on an array variable, raises error 13 as cscript does. A
procedure with a jump, a label or a handler other than `On Error Resume Next` is left whole, and a
variable passed to a procedure that may assign its parameter joins the webs it is passed in. `ReDim
Preserve` of a variable that holds no array raises error 13, a hypothesis the Windows job's cscript
settles (Wine fails it as unimplemented).

A `Variant` that holds an array crosses procedures (#1822): in a module variable, as an argument
(`Mean(Array(3, 1, 4))`), as a result, and through a `ByRef` parameter. Two routes, the static one
first:

- **Proven by its calls.** The framework's clone of a procedure whose calls pass an array takes the
  parameter as a `Variant()` (`Mean_ArrayFrom0(object[] a)`), and a result that is always an array is
  one, as a scalar kind is carried.
- **Dynamic where nothing is proven.** In a script that can make an array (`Array`, `Split`, a
  `ReDim`, or a fixed array passed to one of its procedures, #1886), the kinds of a value from outside include the `Sequence` tag, as `Currency` joined them
  in #1809. `UBound`, `LBound`, `Join`, an element and `For Each` take the array from it. An operator
  or another built-in raises error 13 where it holds one, and an array operation on a value that
  holds none raises error 13 where it runs, as cscript does. An assignment copies the array, and so
  does an argument passed by value, to a `ByVal` parameter or in parentheses (#1916); a `ByRef`
  argument shares it. In a script that declares a class, where such a value may hold an
  object too, `x(i)` and `x(i) = v` take the element where it holds an array and the default member
  where it holds an object, decided when they run (#1912). A module variable that no statement may
  give an array (no `ReDim` of it, no assignment of anything but a literal or an operator's result,
  never passed, never a `For Each` variable), a local whose assignments give none, and the result of
  a helper keep their narrower kinds. A module that makes no array keeps its tags and its code.

A parameter is a `Variant` too, and takes a `ReDim` as a local of one does (#1909): `ReDim d(n)` gives
it a new array of `Empty` elements, whatever it held, and `ReDim Preserve d(n)` copies what fits of
the array it holds, error 13 where it holds none. A `ByRef` parameter writes the array back to the
variable passed, a `ByVal` one does not. A dynamic array of the module (`Dim b()`) passed to such a
parameter stays refused: cscript lets the procedure give it any value, a scalar too, which the typed
array cannot hold.

Wine's VBScript raises 458 where cscript raises 13 for an operator on an array, so those rows
compare on Windows only. The VBScript backend writes a `Sequence` variant as the array itself
(#1839, [the backend](VBSCRIPT-BACKEND.md#a-variant-that-holds-an-array)).

`Scripting.Dictionary` ([#1846](https://github.com/Hawkynt/Polypiler/issues/1846)) is the first ProgID
`CreateObject` takes, as a literal matched without case; any other but the file system below, and one that is no literal, is
refused by name. A script that creates one carries a class of its own, written in VBScript in
`Lowering/VBScriptDictionary.cs` and added to the module (`PlyDictionary`, or `PlyDictionary2` and so
on where the script uses the name). Its object lives in a `Variant` of the tag `Object`, so `Set`,
`Nothing`, `IsObject`, late binding and 438 for a member it lacks work as for a class of the script;
`TypeName` gives `Dictionary`. Besides its `CompareMode` field the class has two maps of the IR in
insertion order, from the canonical text of a key to the key as given and to the value, which its
members reach through the built-ins `PlyIrDict…` of `Lowering/VbaLowerer.Dictionary.cs` in the shared
component; only a member of that class names them. The text of a key is `N` for `Null`, `S` and
the string, in lower case under text comparison (`Empty` is `S` alone, one key with `""`), `O` and the
number of an object in the order the dictionary first saw it, found with `Is` in a second dictionary
made when the first object comes, so an object is a key by identity, and `D` and the shortest digits of
the `Double` of a number of any subtype, `Boolean`, `Date` and `Currency` among them, so `1`, `CLng(1)`,
`1.0`, `CByte(1)` and `True`'s `-1` are one key and `"1"` is another.

The members are cscript's: `Add` raises 457 for a key present, `Item(k)` and the default member `d(k)`
read the value and add a missing key with `Empty`, `d(k) = v` and `Set d(k) = o` write it (a key
present keeps the key it was first given, so text comparison keeps `"Abc"` after `d("aBC") = 2`),
`Exists`, `Count`, `Remove` (32811 for a missing key), `RemoveAll`, `Keys` and `Items` as `Sequence`
variants, `Key(k) = k2` renames in place (32811 for a missing key, 457 for one present), and
`CompareMode` 0 binary or 1 text, which raises 5 on a dictionary that holds entries. `For Each` over a
dictionary walks a copy of its keys in insertion order, a key removed and added again last. `Set o(i) = v`
reaches the `Property Set` of a default member, and in a module that may hold arrays and objects in one
`Variant`, `x(i)` and `x(i) = v` take the element where it holds an array and the default member where
it holds an object, decided when they run. Wine's `scrrun` agrees on all of this but two rows, which
compare on Windows only: it compares `0.1 + 0.2` and `0.3` as one key, and has no `Currency` key (445).

`Scripting.FileSystemObject` ([#1852](https://github.com/Hawkynt/Polypiler/issues/1852)) is the second
ProgID `CreateObject` takes. A script that creates one carries two classes written in VBScript in
`Lowering/VBScriptFileSystem.cs`: the file system (`PlyFileSystem`) and its text stream
(`PlyTextStream`), renamed like the dictionary's where the script uses a name. `TypeName` gives
`FileSystemObject` and `TextStream`. The classes reach the IR's host file operations through the
built-ins `PlyIrFile…` of `Lowering/VbaLowerer.FileSystem.cs`, which only their members may name. A
stream keeps the IR's open text file in a field of its own. Every file is opened as Latin-1 with lines
ending at `\n`, the nearest the IR has to cscript's ANSI files. `ReadLine` drops a `CRLF` or `LF`, and a
lone `CR` stays in the line, as cscript's `ReadLine` does.

The host only says whether a path exists. A folder is therefore a path that exists and cannot be
opened for reading because it is a directory; the interpreter and the C# and JavaScript hosts all
report that case. VBScript has no optional parameters, so the lowering gives the members cscript's
defaults where a call leaves arguments out. `OpenTextFile(path [, iomode [, create [, format]]])`
defaults to mode 1, no create and ANSI. `CreateTextFile(path [, overwrite [, unicode]])` defaults to
overwrite. `DeleteFile` takes an optional `force`, and `WriteLine` without an argument writes a bare
`CRLF`.

The members raise cscript's errors:
- 5 for a mode other than 1, 2 or 8, and for `WriteBlankLines`, `Read` or `Skip` of a negative count.
- 53 for a missing file that is opened without `create`, and for `DeleteFile` of a missing file.
- 58 for `CreateTextFile` without overwrite on an existing file.
- 70 for a folder opened or created as a file, whatever the overwrite.
- 62 for `ReadLine`, `ReadAll`, `SkipLine`, or `Read` and `Skip` of a positive count, at the end; an empty
  file is at its end at once. `Read(0)` gives an empty text there.
- 54 for a stream used against its mode, which it keeps after `Close`, and 91 for one used after
  `Close` in its own mode; `AtEndOfStream` of a closed stream raises 91 in either. A second `Close`
  does nothing.

A stream holds the unread rest of its current line (#1939). `AtEndOfStream` and `AtEndOfLine` peek
it, and `Read(n)` and `Skip n` take characters from it across line ends. `SkipLine` drops it up to its
line feed. `Line` and `Column` count from 1 what was read or written: a line feed starts a new line,
and every other character, a CR among them, is a column. `AtEndOfLine` is true before a CR LF or an LF,
and at the end of the file. Wine's `scrrun` has `Read` alone and raises 445 for the other five, so
their rows follow Microsoft's VBScript reference and compare on Windows only. `GetFileName`, `GetExtensionName`,
`GetBaseName`, `GetParentFolderName` and `BuildPath` are pure VBScript and treat `\` and `/` as
separators; a drive root keeps its separator (`C:\a` has the parent `C:\`), and `BuildPath` with an
empty name gives the path as it is.

Folders and files (#1942) are four more classes: a folder (`PlyFolder`), a file (`PlyFile`) and the
collections of each (`PlyFolders`, `PlyFiles`), whose `TypeName`s are `Folder`, `File`, `Folders` and
`Files`. They stand on the IR's host operations on directories (ADR 0010): `PlyIrFileMakeDir`,
`PlyIrFileRemoveDir`, `PlyIrFileList` (the names in a folder, as an array of `Variant`s in ordinal
order) and `PlyIrFileSize`.
- `CreateFolder(path)` gives the new folder; 58 where the path exists, 76 where its parent is missing.
- `GetFolder(path)` gives a folder, 76 where none is; `GetFile(path)` a file, 53 where none is.
- `DeleteFolder(path [, force])` and a folder's `Delete` remove it with everything in it, 76 where it
  is missing; `DeleteFolder` of a file leaves it without an error. A file's `Delete` removes it, 53
  where it is missing.
- A folder has `Name`, `Files` and `SubFolders`; a file has `Name` and `Size`, a `Long` up to
  2147483647 and a `Double` beyond, as `scrrun` gives it. A collection has `Count` and `For Each`,
  which walks the array its `PlyItems` gives, as for the regular expression's matches.

A folder and a file hold the path they were reached by and their name, its last part. A folder's
entries are reached by its path, a `/` and their name. cscript's `Path` and `ParentFolder` are absolute
paths, and so is the name of a folder reached as `.`, `..` or a drive's root; the IR's host gives no
absolute path, so `Path` and `ParentFolder` are refused by name and that name raises 5. Wine's
`scrrun` answers three rows otherwise, which compare on Windows only: `CreateFolder` under a missing
parent raises `0x80070003` instead of 76, `GetFile` of a folder `E_FAIL` instead of 53, and
`DeleteFolder` of a missing folder 53 instead of 76.

A Unicode file (`format` -1 or `True`, `unicode` `True`), `TristateUseDefault` (-2) and a format that
is no literal of ANSI are refused by name. So is every member of cscript's objects that the classes
lack, such as `CopyFile`, `MoveFile` or a file's `DateLastModified`, unless a class of the script has a
member of that name. Wine's `scrrun` agrees on all of this except a few rows, which compare on Windows
only: it reads `/` as no separator in `BuildPath` and adds one before an empty name, raises `E_FAIL`
instead of 91 for a write after `Close` and 54 instead of 91 for `AtEndOfStream` after it, raises 58
for a folder created without overwrite, and has no text for errors 54 and 62.

`System.Collections.ArrayList` ([#1890](https://github.com/Hawkynt/Polypiler/issues/1890)) is the
third ProgID. Its class, `PlyArrayList` in `Lowering/VBScriptArrayList.cs`, is plain VBScript: the
elements live in a dynamic array field that its methods `ReDim`, which any class may now do with a
field of its own. `TypeName` gives `ArrayList`. The members follow .NET's `ArrayList` as cscript
reaches it through COM:
- `Add` gives the new index. `Count`, and the default `Item` read and written with `Let` and `Set`.
- `Insert`, `RemoveAt`, `RemoveRange`, `Remove` (nothing happens for a value absent), `Clear`,
  `Reverse`, `Contains`.
- COM shows one overload of each method, and Microsoft's cscript reaches only that one:
  `IndexOf(value, start)`, which raises 5 without its start, `LastIndexOf(value)` and `Reverse()`. A
  call with the arguments of another overload, where cscript raises 450, is refused.
- `ToArray`, a `Sequence` variant. `For Each` walks a copy of the elements.

Equality is `Object.Equals` of the values COM hands to .NET: the same subtype and an equal value, so
`Integer` 5 is not `Long` 5. Strings compare with case, objects by identity, and `Empty` equals
`Empty`. `Sort` orders numbers of one subtype and strings, the strings by text comparison with lower
case first on a tie; that is an approximation of .NET's culture comparison, which the Windows job
checks. An index outside the list raises -2146233086 (`ArgumentOutOfRangeException`), a range past
its end -2147024809, and a `Sort` of elements of different subtypes -2146233079. Wine's cscript cannot
create .NET objects, so these rows compare on Windows only.

`VBScript.RegExp` ([#1895](https://github.com/Hawkynt/Polypiler/issues/1895)) is made by
`CreateObject` and by `New RegExp`, unless the script has a class `RegExp` of its own. Its classes,
in `Lowering/VBScriptRegExp.cs`, are VBScript too: `RegExp`, `PlyMatchCollection`, `PlyMatch` and
`PlySubMatches`, which `TypeName` gives as `IRegExp2`, `IMatchCollection2`, `IMatch2` and `ISubMatches`.
- `Pattern`, `Global`, `IgnoreCase` and `MultiLine`.
- `Test`, `Execute` and `Replace`. `Replace` takes `$1`…`$99`, `$&`, `` $` ``, `$'` and `$$`, and leaves
  any other `$` as text. An empty match under `Global` moves on by one character.
- A collection of matches has `Count`, the default `Item` and `For Each`. A match has `Value` (the
  default), `FirstIndex`, `Length` and `SubMatches`. A group that took part in no match is `Empty`; a
  group inside a repetition keeps its capture of an earlier repetition, as Microsoft's engine does
  (node throws where it would have to forget one).

VBScript cannot declare a member named `Execute`, as it is a statement. The class declares
`PlyExecute`, and the lowering lets a call by either name reach it. A property of a match that takes
no arguments passes any it is given to the default member of its value, `m.SubMatches(0)`, as COM's
objects do. A class of the script raises 450 there, as cscript does. A value called with arguments,
such as `re.Execute(s)(0)`, is called by its default member.

The expression translates its pattern when the program runs, in VBScript, from the syntax of JScript
5.5 (ECMAScript 3) into the canonical form of `RegexExec` (see
[string operations](../reference/string-operations.md#a-pattern-made-when-the-program-runs)). It
caches the result until the pattern or a flag changes. Only the expression's own methods can call the
built-in `PlyIrRegexExec`. The translation:
- A letter under `IgnoreCase` is the class of its two cases, as `LCase` and `UCase` give them. A
  character of 128 and above does not pair with an ASCII one, as ECMAScript's `Canonicalize` rules. A
  range in a class adds the other case of its ASCII and Latin-1 letters.
- `.` is every code unit but the line feed. `\s` is `[ \f\n\r\t\v]`. `\d` and `\w` are ASCII. All
  three follow Microsoft's documentation. Wine's cscript follows ECMAScript 3 here (`.` also leaves out
  the carriage return, and `\s` takes U+00A0), so these rows run on the Windows job only.
- `$` is the end of the subject. Under `MultiLine`, `^` and `$` also match after and before `\n` and
  `\r`. `\b` and `\B` are lookarounds over `[0-9A-Z_a-z]`.
- A backreference is `\1`…`\9` where the pattern has that many groups. Otherwise, as in ECMAScript's
  Annex B, the digits are an octal escape, and `\8` and `\9` are the digits themselves. A
  backreference past `\9` raises 5017. Under `IgnoreCase` a backreference compares case and all.
- `\xHH` and `\uHHHH` without their digits are the letter itself, as Annex B reads them. So is a `{`
  that starts no quantifier. `\c` takes the character after it, whatever it is, `Mod 32`, as
  Microsoft's cscript does (`\c1` matches no `\c1`); at the end of the pattern it is taken for NUL, a
  hypothesis.
- What is outside the syntax raises Microsoft's error where the expression is used: 5020 (*Expected
  ')'*) for a group not closed, 5019 (*Expected ']'*) for a class not closed, 5018 (*Unexpected
  quantifier*) for a quantifier with nothing to repeat or after an assertion, 5021 (*Invalid range in
  character set*) for a range out of order, and 5017 (*Syntax error in regular expression*) for
  `(?<…)`, any other `(?` and the rest. Wine raises -2147467259 instead.

Wine's cscript is the oracle except for the rows above and two more: Wine never returns from an
empty match under `Global`, and it has no `For Each` over `SubMatches`.

An array variable may have more than one dimension
([#1871](https://github.com/Hawkynt/Polypiler/issues/1871), `Lowering/VbaLowerer.Multidimensional.cs`):
`Dim a(2, 3)`, or `Dim a()` and `ReDim a(n, m)`, of the procedure or the module. One IR array holds the
elements, the first index fastest, as Visual Basic lays them out, so `a(i, j)` of `Dim a(2, 3)` is the
element `i + 3 * j`. A fixed array's type carries the lengths of its dimensions; a dynamic one carries
them in the array, one `Variant` each before the elements, as its `ReDim` gave them. Each index is
checked against its dimension, and an index outside it, the wrong number of indices or a dimension of
`UBound`/`LBound` outside the array raise 9, as in cscript. `ReDim Preserve` may change the last
dimension only (9 otherwise) and keeps the elements that fit, which come first in the layout; `Erase`,
`IsArray`, `VarType` (8204) and `TypeName` (`Variant()`) take such an array. Passing it, returning it,
assigning it whole, `For Each` over it and the field of a class of more dimensions are refused for
now, as is a `ReDim` to another number of dimensions.

A `ReDim` of a name that no `Dim` declared declares the dynamic array it sizes, under `Option
Explicit` too, as cscript does ([#1891](https://github.com/Hawkynt/Polypiler/issues/1891)).
`VBScriptClassic` adds the declaration: at the top of the script, a variable of the script; in a
procedure or a method, a local of it, unless the script, the class or the procedure already has
the name. A name both resized and assigned is declared once, as the array.

`ADODB.Stream` ([#1924](https://github.com/Hawkynt/Polypiler/issues/1924)) is made by `CreateObject`
as a text stream. Its class, in `Lowering/VBScriptAdoStream.cs`, is VBScript too, and `TypeName` gives
it as `Stream`. It keeps the stream's text and the position of the next character in fields.
- `Charset` is `Unicode` until it is set. A file is read and written in `utf-8`, with its byte order
  mark skipped where it is read and written where the file is saved, in `iso-8859-1`, or in
  `Unicode`, UTF-16 little-endian: the mark `FF FE` written, skipped where it is read, a last odd byte
  dropped. Another charset raises 3001 where a file is loaded or saved; a literal one is refused by name.
- `Type` is 2 (`adTypeText`); setting it to anything else raises 3001, a literal one is refused.
- `Open`, `Close`, `State`, `EOS`, `LoadFromFile`, `ReadText` (all of it, -1 or a count),
  `WriteText` (with `adWriteLine`, a CRLF) and `SaveToFile` (with `adSaveCreateOverWrite`).
- A member of a closed stream raises 3704, `Open` of an open one 3705, a file that cannot be read
  3002, and `SaveToFile` onto a file without `adSaveCreateOverWrite` 3004.
- A line keeps its separator: nothing is translated.
- `Read`, `Write`, `Position`, `Size`, `LineSeparator`, `SkipLine`, `CopyTo`, `Flush`, `SetEOS`,
  `Mode`, `Cancel` and `ReadText` of a line (-2) are refused by name, unless a class of the script
  has a member of that name.

The members reach the host's files through `PlyIrFileKind`, `PlyIrFileLoad` and `PlyIrFileSave`,
which only a member of the class can call. Wine's msado15 has no `LoadFromFile`, so the rows follow
Microsoft's ADO reference and compare with cscript on the Windows job only.

A dynamic array of the module (`Dim y()` outside a procedure) takes a `ReDim`, with or without
`Preserve`, at the top of the script, in a procedure or in a method of a class
([#1768](https://github.com/Hawkynt/Polypiler/issues/1768)). A `ReDim` replaces such an array, but an
array global of the IR keeps one array for its whole life. So the frontend moves every dynamic
array of the module that some statement resizes or assigns into a field of one object of the
module's own (`Lowering/VbaLowerer.ModuleArrays.cs`). That object is an instance of a class no script
can name (`PlyModuleState`, or `PlyModuleState2` and so on where a class of the script has the name).
The function `plyPlyModuleState` makes it the first time it is used, because a host may call a
procedure before the code at the top of the script runs. A `ReDim` stores a new array into the
field, and an element is stored into the array the field holds. An array of the module that no
statement replaces stays a global of the IR. Such an array passed by reference is refused, since
the parameter's copy would not reach the field. VBScript's `ReDim` also makes the empty array that
an upper bound of -1 gives, as cscript's `UBound` of -1 shows. VBA's `ReDim` makes none and raises
error 9. A bound below -1 stays error 9 in a script too. Wine's cscript cannot confirm that, so it
is a hypothesis.

`Erase` takes one name, as VBScript's does ([#1775](https://github.com/Hawkynt/Polypiler/issues/1775),
`Lowering/VbaLowerer.Erase.cs`). A fixed array keeps its bounds and gets `Empty` elements back,
also one of the module. A dynamic array of a procedure, or a `Variant` that holds an array, is
released: its `UBound`, its `LBound` and its elements are runtime error 9 until a `ReDim` or an
assignment gives it elements again, where `ReDim a(-1)` leaves the upper bound -1. The IR's array
has no released state, so such a local gets a Boolean beside it that says whether it holds an
array; `UBound`, `LBound` and an element check it first. A parameter is released too (#1914): a
procedure that erases a parameter, or passes it on to one that does, has a global array of flags,
one for each parameter. A call sets the flag before it calls, released or not as its local is, the
procedure starts its own Boolean from it, and ends by leaving its own there, which a local passed
by reference takes back. A variable of the module or an element passed so has no Boolean to take
the release back, and is refused. `Erase` of a variable that holds no array, `Empty` too, is error
13. Refused: `Erase a, b`, which cscript stops at with error 450, and `Erase`
of a dynamic array of the module, whose release the object that holds it does not keep yet. The
classic frontend keeps its own `Erase`: an array without elements, as its oracle has it.

A dynamic array that no `ReDim` has sized yet is unsized as an erased one is
([#1892](https://github.com/Hawkynt/Polypiler/issues/1892), `Lowering/VbaLowerer.UnsizedArrays.cs`):
its `UBound` and `LBound` raise 9, and so does an element, where `ReDim a(-1)` sizes it with the upper
bound -1. A local starts its Boolean unsized. A dynamic array field of a class gets a field beside it,
`ply<name>Allocated`, which is `Empty` until a `ReDim` sizes the array, and public where the array is,
so that `UBound(o.items)` from outside the class reads it late-bound as well; that check stands where
every class with a public member of the name has it as such a field. A dynamic array of the module
that a statement replaces has the same field in the module's object, and one that nothing replaces,
nor passes to a procedure or a method that might size it, is always unsized.

A variable the script declares an array, `Dim b()` or `Dim b(n)`, takes no whole value
([#1808](https://github.com/Hawkynt/Polypiler/issues/1808)). `b = c`, `b = 5` and `b = Empty` evaluate
the value, then raise runtime error 13 as Microsoft's cscript does, and the array keeps its bounds
and elements. This holds for a local, a variable of the module and a field of a class, erased or not.
A `Variant` (`Dim y`) takes an array, also after a `ReDim`, which the split of the webs makes an
array of the IR: the lowering asks the declaration, not the type. Wine's cscript answers otherwise
(it takes an array, raises 445 for a fixed one), so those tests compare on Windows only.

Before the hand-written parser was deleted, both ran side by side - the whole tree with every line and
column, and every diagnostic with its position and message - on the string literals of the tests that
are scripts, the VBScript backend's output for the C# fixtures, 3000 generated scripts, 30 mutants of
each (a cut, a run of characters deleted, a token or a line inserted, lines swapped), and scripts
nested from 1 to 3000 levels in fifteen forms: 139737 parses, 109546 of them with a diagnostic, 0
differences. Measured with the same lexer in front of both on 4497 of those scripts (3.0 MiB), ten
warm rounds after a cold one, the generated parser takes 1.51–1.60× the hand-written one's time cold
and 1.43–1.87× warm.
