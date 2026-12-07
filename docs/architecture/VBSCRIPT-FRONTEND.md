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
`On Error GoTo 0` and the `Err` object are the classic ones, and the error numbers are VBScript's.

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

The host's other members, its streams' other members, and `WScript` or `WScript.Arguments` as a value
are refused by name instead of as an undeclared variable. Wine's cscript has no streams and no `For Each`
over the arguments, and raises 5 for an index outside them, so those rows compare on Windows only. Wine's
cscript has no `StdIn` either (445).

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
- 5 for a mode other than 1, 2 or 8, and for `WriteBlankLines` of a negative count.
- 53 for a missing file that is opened without `create`, and for `DeleteFile` of a missing file.
- 58 for `CreateTextFile` without overwrite on an existing file.
- 70 for a folder opened or created as a file, whatever the overwrite.
- 62 for `ReadLine` or `ReadAll` at the end; an empty file is at its end at once.
- 54 for a stream used against its mode, which it keeps after `Close`, and 91 for one used after
  `Close` in its own mode; `AtEndOfStream` of a closed stream raises 91 in either. A second `Close`
  does nothing.

`AtEndOfStream` peeks one line, which the next read returns. `GetFileName`, `GetExtensionName`,
`GetBaseName`, `GetParentFolderName` and `BuildPath` are pure VBScript and treat `\` and `/` as
separators; a drive root keeps its separator (`C:\a` has the parent `C:\`), and `BuildPath` with an
empty name gives the path as it is.

A Unicode file (`format` -1 or `True`, `unicode` `True`), `TristateUseDefault` (-2) and a format that
is no literal of ANSI are refused by name. So is every member of cscript's objects that the classes
lack, such as `GetFile`, `CopyFile`, `Skip`, `SkipLine` or `Line`, unless a class of the script has a
member of that name. Wine's `scrrun` agrees on all of this except a few rows, which compare on Windows
only: it reads `/` as no separator in `BuildPath` and adds one before an empty name, raises `E_FAIL`
instead of 91 for a write after `Close` and 54 instead of 91 for `AtEndOfStream` after it, raises 58
for a folder created without overwrite, and has no text for errors 54 and 62.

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
