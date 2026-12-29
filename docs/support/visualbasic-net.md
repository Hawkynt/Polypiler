---
name: Visual Basic .NET
table: languages
order: 190
dialect: Frontend: a `.vb` file, Visual Basic 9 to 16.9 by `--vb-langversion` (default 16.9), integer checks on or removed by `--vb-removeintchecks`, parsed and bound in process by Roslyn (`Microsoft.CodeAnalysis.VisualBasic`). Backend, by `--profile`: `vbnet/vb9` to `vbnet/vb16.9`, each for .NET 10 or for the framework after a slash (`vbnet/vb15.5/net4.8`, the nine frameworks of the C# backend); a `.vb` file of one `Module` and the `.vbproj` that compiles it with `Option Strict On` and `RemoveIntegerChecks`, or with integer checks on by `--vb-integer-checks`
reads: partial
writes: partial
sources: visualbasic
targets: visualbasic:vbnet/
---

# Visual Basic .NET

Checked against the Visual Basic compiler and runtime of the pinned `dotnet-sdk` (layer `visualbasic`).
The frontend lowers Roslyn's bound operations:
`SByte` to `ULong`,
`Single`,
`Double`,
`Boolean`,
`Char`,
`String`,
one-dimensional arrays by upper bound,
`ReDim [Preserve]`,
`Structure`s of fields with `New … With {…}`,
`Enum`s,
`Const`s and module variables;
arithmetic checked as the compiler checks it (`OverflowException`) or wrapping,
`\` and `Mod`,
`CInt` rounding half to even,
`True` as -1,
`And`/`Or` evaluating both operands,
`AndAlso`/`OrElse`;
`If`,
`Select Case` (values,
ranges,
`Is`),
`For … Step` with its checked counter,
`For Each`,
`Do`/`While` loops,
`Exit`/`Continue` of any loop around;
`GoTo` and labels,
`On Error GoTo`/`Resume Next`/`GoTo 0`/`GoTo -1`,
`Resume [Next | label]` and `Err.Number`/`Clear`/`Raise` as a state machine with the `vbnet` error table (`spec/languages/visualbasic/vbnet-errors.yaml`);
`Try`/`Catch … When`/`Finally`,
`Throw`;
`Math`,
`Len`,
`AscW`,
`ChrW`,
`Fix`,
`Int` and ordinal `String` methods.
Classes,
arrays of several dimensions or of arrays,
`Decimal`,
`Date`,
`Object` and an assigned `ByRef` are `PLY2611`.
The fixtures run translated on node and CPython too.
An [optional](../reference/optional-values.md) array,
string or object is the reference itself,
`Nothing` for none,
and `??` is `If(x, fallback)` (#1756).
The backend writes the same and the IR's wrapping arithmetic natively,
its checked arithmetic and conversions through helpers that throw an `OverflowException`;
with integer checks on the other way round;
closed tagged unions are an `Object` told apart by `TypeOf` under `Option Strict On` (#1604),
the record of a shape a class of public fields (#1604);
classes with inheritance,
abstract and virtual members,
interfaces,
properties and shared fields are Visual Basic classes (#3202);
lists are `List(Of T)` with `For Each` (#3220) and an optional number,
truth value or struct is `T?` (#3221);
views and memories of numbers are `ArraySegment(Of T)`,
which share the array (#3267);
numbers in the bytes of a view or a `Byte()` and byte swaps are `BinaryPrimitives` from .NET Standard 2.1 on,
rotations and bit counts `BitOperations` from .NET Core 3.0 on (#3358);
ECMA-262's `ToInt32`/`ToUint32` (#3249),
its texts of numbers and truth values (#3250) and `parseInt` (#3251),
the text of a `Double` and `parseInt` from .NET Core 3.0 on;
the test of a regular expression is `Regex.IsMatch` (#3270),
a repeated string one `StringBuilder.Insert` (#3271),
ECMA-262's trims `String.Trim` of its white space and strings of code units (#3315),
its `split`,
`padStart`,
`padEnd` and `replace` of a string through `String.Split`,
`PadLeft` and `PadRight` (#3329),
`toFixed` from .NET Core 3.0 on (#3330);
console output in UTF-8,
random numbers (#3316) and secure random bytes (#3346);
an integer of any size (`BigInt`) is a `System.Numerics.BigInteger` from .NET Framework 4 on (#3280);
[function values](../reference/functions-and-closures.md) are lambdas and `AddressOf` of `Func` and `Action`,
a statement inside an expression the call of a lambda from Visual Basic 10 on (#3293);
a loop that counts to a bound that stays the same is `For … Next` (#3536),
one over the elements of an array `For Each` (#3551),
a step inside a statement `i += 1` beside it (#3537);
maps and sets are `Dictionary` and `HashSet`,
a loop refused where these walk in another order than the source or refuse a change it makes (#3343);
the capability table chooses by language version and framework ([backend](../architecture/VISUALBASIC-BACKEND.md#visual-basic-net),
[frontend](../architecture/VISUALBASIC-FRONTEND.md#visual-basic-net)).
