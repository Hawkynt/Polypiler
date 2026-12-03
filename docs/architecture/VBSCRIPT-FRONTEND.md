# The VBScript frontend

**Status:** implemented for VBScript 5.8 ([#1133](https://github.com/Hawkynt/Polypiler/issues/1133)); its parser is
generated from a grammar ([#1613](https://github.com/Hawkynt/Polypiler/issues/1613), [ADR 1000](../adr/1000-grammar-described-frontends.md)).
Related: [grammars](GRAMMARS.md) · [classic Visual Basic frontend](VISUALBASIC-FRONTEND.md) · [pipeline](PIPELINE.md).

`polypiler translate <file>.vbs --from vbscript --to <target> --output <directory> [--vbscript-contract <file>]`
imports one script: `Option Explicit`, constants, `Dim`/`ReDim` (one dimension), functions, subs,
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

Classes are classic classes: a `Dim` or `Public` field is public, `Class_Initialize` runs in `New`,
`Property Get`/`Let`/`Set` are the classic accessors, `Set`, `Nothing`, `Is` and `Me` are the classic
ones. A member is bound statically where the framework proves the class of the object; where it does
not, the object is a `Variant` and the member is looked up when it runs, failing with VBScript's 438
"Object doesn't support this property or method" where the class has no such member. An object a
`Let` stores, an operator, a condition or a built-in that does not look at the tag (`CStr`, `CLng`,
`Len`, …) reads raises 438 (91 for `Nothing`); `IsObject` and `TypeName` answer by the tag. `For Each x In a` takes any array value as
`For i = LBound(a) To UBound(a)` over a holder of its own, raises 438 over an object and 451 "Object
not a collection" over anything else. `For` takes bounds of text or `Empty` as Microsoft's cscript
does: text is a number or 13, `Empty` is 0, a `Null` bound raises 94 "Invalid use of Null", and the
counter starts in the widest kind of the start, the end and the step (`For i = 1 To "3"` counts in
`Double`s). Microsoft's cscript is the reference; where Wine's VBScript differs (13 for `CStr` of an
object, no 94 for a `Null` bound, an `Integer` counter), the oracle tests compare on Windows only. `On Error Resume Next`,
`On Error GoTo 0` and the `Err` object are the classic ones, and the error numbers are VBScript's.

What the classic lowering does not take is a diagnostic, not a second lowering: an assigned `ByRef`
parameter, a default member, a `Class_Terminate` with statements, a `Property Get` with parameters, a
`For` or `For Each` under `On Error Resume Next`, a store that replaces an array field of a class, a
contract of an array or an optional parameter, and the built-ins it lacks. Without `Option Explicit` a
name a procedure assigns is a local of its own; a name it only reads and nobody declares is not.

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
lexer (`@literals`), so the parser compares kinds, not text.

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

Before the hand-written parser was deleted, both ran side by side - the whole tree with every line and
column, and every diagnostic with its position and message - on the string literals of the tests that
are scripts, the VBScript backend's output for the C# fixtures, 3000 generated scripts, 30 mutants of
each (a cut, a run of characters deleted, a token or a line inserted, lines swapped), and scripts
nested from 1 to 3000 levels in fifteen forms: 139737 parses, 109546 of them with a diagnostic, 0
differences. Measured with the same lexer in front of both on 4497 of those scripts (3.0 MiB), ten
warm rounds after a cold one, the generated parser takes 1.51–1.60× the hand-written one's time cold
and 1.43–1.87× warm.
