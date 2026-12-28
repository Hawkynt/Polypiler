# The classic Visual Basic backend

**Status:** implemented for integers, floating point, control flow, procedures, arrays, records,
strings, module state, exceptions and the dynamic type ([#1556](https://github.com/Hawkynt/Polypiler/issues/1556), [#1088](https://github.com/Hawkynt/Polypiler/issues/1088),
[#1085](https://github.com/Hawkynt/Polypiler/issues/1085), [#1086](https://github.com/Hawkynt/Polypiler/issues/1086),
[#1087](https://github.com/Hawkynt/Polypiler/issues/1087), [#1089](https://github.com/Hawkynt/Polypiler/issues/1089),
classic dialect), checked by LibreOffice Basic in VBA mode, the oracle of
[ADR 2600](../adr/2600-classic-visual-basic-oracle.md). Related: [classic Visual Basic frontend](VISUALBASIC-FRONTEND.md) ·
[backends](BACKENDS.md) · [exceptions](../reference/exceptions.md#visual-basic).

`polypiler translate <file> --to visualbasic --output <directory> [--profile visualbasic/vb6|vba6|vba7|vba7-64]`
writes one standard module, `<module>.bas`, with its `Attribute VB_Name` line, and the manifest beside it.

## Pipeline

```mermaid
flowchart LR
  IR[IR module] --> L[Legalize: float and integer library helpers]
  L --> C[Check: refusals PLY2655-2658]
  C --> W[Writer: VbModule tree]
  W --> P[Target passes: O0501]
  P --> T[VbPrinter: .bas text]
  T --> R[VbSyntaxReader: parse-back]
  T --> O[LibreOffice Basic oracle]
```

## Project

| Folder | What it holds |
| --- | --- |
| `Syntax/` | `VbSyntax.cs`, the tree of a standard module; `VbSyntaxRewriter` (walk, the shape two trees are compared by); `VbSyntaxReader`, which reads the printed subset back - keywords in any case, ` _` continuations, comments, the precedence of [MS-VBAL] 5.6.9 |
| `Printing/` | `VbPrinter`: four spaces, LF, parentheses exactly where precedence needs them, a right operand that starts with a minus sign always in parentheses, literals in the form Visual Basic reads (`&H80000000`, `65535&`, `1E+20`, `3#`, `0.5!`) |
| `Profiles/` | `VisualBasicProfile` (`visualbasic/vb6`, `vba6`, `vba7` - the default, which compiles on 32- and 64-bit Office - and `vba7-64`) and `VisualBasicCapabilities`: `LongLong` only on `vba7-64`, `LongPtr`/`PtrSafe` from VBA 7, `UnionVariant` (a union as a `Variant`) in every dialect |
| `Helpers/` | `VisualBasicHelpers`, the operations Visual Basic has no expression for, and `ArrayHelpers`, the length, creation, copy and fill of an array per element type (listed in [backends](BACKENDS.md#helpers-that-stay-with-a-backend)) |
| `Writing/` | the writer: module, names, types, constants, globals; statements; expressions and conversions; exceptions |
| `Passes/` | `VisualBasicTargetPasses`: O0501, which removes a helper nothing names |

## Representation

| IR | Visual Basic |
| --- | --- |
| `bool` | `Boolean` |
| `u8` | `Byte` |
| `i8`, `i16` | `Integer`, an `i8` held in its range |
| `u16`, `i32` | `Long` |
| `u32` | the bits of a `Long`; compared with the sign bit flipped |
| `i64`, `u64` | `LongLong` (`vba7-64`, its checked `+ - *`, `\` and `Mod` the operators of the type), otherwise refused with `PLY2656` |
| `IrBind`, an assignment as a value | the assignment before the expression, the variable in it |
| `f32`, `f64` | `Single`, `Double` |
| string | `String`; a character outside printable ASCII as `ChrW(n)` |
| array | a dynamic array from 0; an empty one has no bounds, so its length is `PlyLen_<T>` |
| struct | a `Public Type`; a parameter by reference, copied field by field where the body changes it |
| global, table | a module variable that `PlyInit` sets on the first call of a public procedure |
| the record of a shape (#1588, #1604) | a class module `<Shape>.cls` beside the `.bas`, a public variable per key; `IrNew` is `New <Shape>`, every assignment of a record `Set`, `null` `Nothing`, identity and the test for none `Is`; the constructor, which sets nothing, is `New` itself. The source is a map its variables share, so the record is an object, not a `Type`. A shape whose constructor sets a field, and a field of an object, an array or a struct are refused, `PLY2656` |
| `variant` ([variants](../reference/variants.md)) | `Variant`: `Empty`, `Null`, or the payload through its conversion function (`CInt(x)`, `CLng(x)`, `CDbl(x)`, …), which gives it its subtype also where a literal would have another; the tag `VarType(v)`; a payload the frontend tested `CInt(v)`, …, one it did not a test that raises error 13 first; a date `CDate(x)` and `CDbl(v)`; a currency `CCur(CDec(x) / 10000)` and `CLngLng(CDec(v) * 10000)`, only where the profile has `LongLong`; arrays of it `Variant()` |
| closed tagged union `union<…>` (#1604) | `Variant`: `IrUnionOf` is the member through its conversion function (`CLng(7)`, `CDbl(x)`), which gives the `Variant` the subtype of its type; the tag `PlyUnionTag<n>(u)`, a `Select Case VarType(u)` over the members, the last one for any other subtype; an untested payload `If VarType(u) <> k Then Err.Raise 13` and the conversion function, a tested one the conversion function alone; `=`/`<>` `PlyUnionEquals<n>` (one subtype, then Visual Basic's `=`). A member that is no value of a `Variant` of its own - a struct, an optional, an object, an array - and two members of one subtype (`i8` and `i16`, `u16`, `i32` and `u32`, `i64` and `u64`) are refused, `PLY2656` |
| `FormatVisualBasic` | `PlyFmtR8(x, sep)`/`PlyFmtR4`: `CStr` with the run-time decimal separator replaced by the IR's and a three-digit exponent with a leading zero shortened, as LibreOffice writes `1E+020` |
| `ParseDotNet` of `f64`/`f32` | `PlyParseR8`: blanks and group separators removed, error 13 for a character no number has, then `Val`, which reads a point in every locale |

## The arithmetic

Visual Basic raises run-time error 6 for every integer result outside its type, so the IR's wrapping
`+`, `-`, `*` and negation of 32 bits are `PlyAdd32`, `PlySub32`, `PlyMul32` and `PlyNeg32`, exact in
`Double` and reduced modulo 2^32 (16-bit halves for the product); of two operands of at most 16 bits the
backend writes Visual Basic's own operator, which cannot overflow. A checked operation is Visual Basic's
operator through its conversion function, `CLng(a + b)`: LibreOffice Basic computes such intermediates
wider and checks only what is stored or converted, so the conversion makes both trap at the same place.
Signed division is `PlyDiv32`, which raises error 6 for `&H80000000 \ -1` itself; LibreOffice ends with
a processor fault there. Unsigned division and remainder, the shifts, and every narrowing conversion
that wraps or checks are helpers; a float is truncated with `Fix` before `CLng`, `CInt` or `CByte`,
which round half to even. Floating-point arithmetic is Visual Basic's own; a `Single` result is
rounded with `CSng`. Visual Basic raises error 6 or 11 where IEEE 754 gives an infinity or a NaN, so a
module whose floating-point results leave the finite range traps where the IR does not (see the known
differences of [exceptions](../reference/exceptions.md#visual-basic)).

## Control flow

`And` and `Or` evaluate both operands, so `&&` and `||` are an `If` that assigns a temporary unless the
right operand can neither trap nor change anything; a conditional is `IIf` through the type's conversion
function under the same condition, an `If` otherwise. Every loop is a `Do` loop: a test that needs
statements of its own is written inside it with `Exit Do`; `continue` is a `GoTo` to a label before the
loop's end; a `break` out of a switch a `GoTo` to a label after `End Select`. A try is
`On Error GoTo Catch`, whose label takes `Err.Number` and resumes (which clears `Err`) at a dispatch
that runs the first catch clause whose class the number stands for (11 divide by zero, 6 overflow,
9 index out of range, 13 invalid cast, 91 null reference, 5 argument) or raises the number again;
every jump out of a try puts the enclosing handler in force again. A throw of a library exception is
`Err.Raise` with its number.

## Verification

- `VisualBasicParseBackTests`: every prototype fixture in every profile reads back to the tree it was
  printed from and prints the same text again.
- `VisualBasicOracleTests` (layer `visualbasic`): the prototype fixtures translated from C# print, on
  LibreOffice, what the IR interpreter computes for the same calls; the classic fixtures print their
  documented values after the round trip through the IR; Adler-32 and CRC-32 give their published values.
- `VisualBasicUnionOracleTests` (layer `visualbasic`): the union cases of numbers, Booleans and strings
  print, on LibreOffice and in every profile, what the IR interpreter computes, error 13 for a payload
  of another member; `VisualBasicUnionTests` checks the text, the shape and every refusal.
- `VisualBasicShapeOracleTests` (layer `visualbasic`): the shape cases, the standard module and the class
  modules loaded together, print on LibreOffice what the IR interpreter computes in every profile;
  `VisualBasicRunner` loads a `.cls` as a class module (`Option ClassModule`).

## Visual Basic .NET

**Status:** implemented for the first verified subset ([#1082](https://github.com/Hawkynt/Polypiler/issues/1082),
the VB.NET parts of [#1088](https://github.com/Hawkynt/Polypiler/issues/1088), [#1085](https://github.com/Hawkynt/Polypiler/issues/1085),
[#1086](https://github.com/Hawkynt/Polypiler/issues/1086), [#1087](https://github.com/Hawkynt/Polypiler/issues/1087) and
[#1089](https://github.com/Hawkynt/Polypiler/issues/1089)), checked against the Visual Basic compiler and runtime
of the pinned `dotnet-sdk` (layer `visualbasic`, [runner](#verification-of-visual-basic-net)).

`polypiler translate <file> --to visualbasic --output <directory> --profile vbnet/vb<version>[/<framework>] [--vb-integer-checks]`
writes `<Module>.vb`, one `Public Module`, and `<Module>.vbproj`, a library for the profile's framework
and language version with every option stated, `TreatWarningsAsErrors`, and `RemoveIntegerChecks`,
which the code is written for: `true` unless `--vb-integer-checks` asks for a project with integer
checks on; for .NET Standard it embeds the core of the Visual Basic runtime (`VBRuntime=Embed`), which
that framework lacks. The generated code names every type
of the framework in full and calls nothing of `Microsoft.VisualBasic` at run time: `ChrW` of a constant
and `vbLf`, `vbCr`, `vbCrLf` and `vbTab`, which a file with such a text imports, are constant expressions.

| Profile | What it is |
| --- | --- |
| `vbnet/vb9` … `vbnet/vb16.9` | Visual Basic 9 (Visual Studio 2008), 10, 11, 12, 14, 15, 15.3, 15.5, 16 and 16.9, the last, on .NET 10 |
| `vbnet/vb<version>/<framework>` | the same for `net2.0`, `net3.5`, `net4.6`, `net4.8`, `netstandard2.0`, `netstandard2.1`, `netcoreapp3.1`, `net8.0` or `net10.0` |

The tree (`Net/VnSyntax.cs`) is built by the writer (`Net/VbNetWriter*.cs`) and printed by `VnPrinter`:
four spaces, LF, parentheses where the operator precedence of the language reference needs them, a
keyword name in brackets (`[Next]`) so that the compiled member keeps the IR's name. `VbNetCapabilities`
chooses by language version and framework:

| Construct | First | Below |
| --- | --- | --- |
| implicit line continuation (a long table over several lines) | Visual Basic 10 | ` _` at the end of each line |
| a property the compiler implements (`Public Property P As T`) | Visual Basic 10 | a private field with `Get` and `Set` |
| the same without a setter (`Public ReadOnly Property P As T`) | Visual Basic 14 | a private field with `Get` |
| `BitConverter.SingleToInt32Bits`, `Int32BitsToSingle` | .NET Standard 2.1 | through `BitConverter.GetBytes` |
| `Math.Min`, `Math.Max` ordering -0 before +0 | .NET Core 3.0 | `PlyMin`, `PlyMax` |
| the shortest text of a `Double` and its exact digits (`ToString` in the invariant culture) | .NET Core 3.0 | refused, `PLY2657` |
| the nearest `Double` of a text of any length (`Double.Parse`, for `parseInt`) | .NET Core 3.0 | refused, `PLY2657` |
| `Trim`, `TrimStart`, `TrimEnd` of `Char.IsWhiteSpace` | .NET Framework 4 | refused, `PLY2657` |
| `Slice`, `CopyTo`, `ToArray` of a segment, `MemoryExtensions`, `BinaryPrimitives` (views, #3267; arrays, #3358) | .NET Standard 2.1 | `PlySlice`, `PlyView…`, `PlyLoadView`, `PlyStoreView`; of an array the helpers of the library |
| `System.Numerics.BitOperations` (#3358) | .NET Core 3.0 | the helpers of the library |
| `Byte.RotateLeft` and its kin of 8 and 16 bits (#3358) | .NET 7 | the helpers of the library |
| `System.Numerics.BigInteger` (#3280) | .NET Framework 4 | refused, `PLY2656` |
| a lambda of statements, `Function() … End Function`, `Sub() … End Sub` (#3293) | Visual Basic 10 | refused, `PLY2657`; a statement inside a larger expression `PLY0102` |
| the variable of a `For Each` being one per pass, for a lambda that captures it (#3293) | Visual Basic 11 | a copy in the body |
| `Func`, `Action` of none and of two to four parameters (#3293) | .NET Framework 3.5 | refused, `PLY2656`; `Action(Of T)` every framework has |
| `Func`, `Action` of five to sixteen parameters (#3293) | .NET Framework 4 | refused, `PLY2656` |
| a closed tagged union as an `Object` (`TypeOf … Is`, `DirectCast`) | every version | refused, `PLY2656` |

| IR | Visual Basic .NET |
| --- | --- |
| `i8` … `u64`, `f32`, `f64`, `bool`, string | `SByte` … `ULong`, `Single`, `Double`, `Boolean`, `String`; literals with their type suffix (`5UI`, `5L`, `CByte(5)`), the smallest values in hexadecimal |
| a text with a character beyond printable ASCII (#3631) | a constant expression: `"a" & vbLf`, `vbCr`, `vbCrLf`, `vbTab`, any other UTF-16 code unit `ChrW(233)`, so a constant is a `Const` and a `Case` one of the text; one character alone is `CStr(ChrW(233))`, a `String` where `ChrW` gives a `Char`, and `ChrW(233)` in a table. The file stays ASCII, whatever encoding its reader assumes. A name of the source that is one of these gets an underscore |
| array, struct | `T()` from 0, `New T(n - 1) {}`, a length of a `UInteger` through `PlyIndex` (#3257); a `Structure` with a constructor of its fields; equality `PlyEquals` |
| a comparison of integers (#3551) | two widened from one type, and one widened to the type of the other, without the conversion: `a(i) = b(i)`, `a(i) < 32`; Visual Basic widens by itself. The operands of arithmetic keep it, as it chooses the type of the result |
| `x + 0`, `x - 0` of integers (#3551) | `x` |
| wrapping `+ - *`, negation, shifts, `Divide`, `Remainder` | the operators: `\` and `Mod` throw as the IR traps; a logical shift of a signed value through its unsigned type |
| checked `+ - *`, negation, conversion | `PlyAddChk`, `PlySubChk`, `PlyMulChk`, `PlyNegChk`, `PlyChk<T>`: the exact result in `Decimal`, an `OverflowException` outside the type |
| floating point to integer | `PlySat<T>` (truncated, saturated, 0 for a NaN) or `PlyFix<T>` (truncated, an `OverflowException` for a NaN or outside the type) |
| a rotation (#3358) | `System.Numerics.BitOperations.RotateLeft(x, n)`, a signed number on its bits; of 8 and 16 bits `Byte.RotateLeft(x, n)`, `Short.RotateRight(x, n)` |
| a count of bits, `Log2`, the parity (#3358) | `System.Numerics.BitOperations.PopCount(x)` and its kin on the bits; a narrower type is counted in 32 bits: its leading zeros less the bits above it, its trailing zeros up to a bit set just above its width; the ones are the zeros of the complement |
| a byte swap (#3358) | `System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)` |
| a number read from or written to a `Byte()` (#3358) | `BinaryPrimitives.ReadUInt32LittleEndian(System.MemoryExtensions.AsSpan(a, i))` and its kin, a floating-point number by its bits; a store of a value that may trap or has an effect is `PlyWriteUInt32LittleEndian(a, i, x)`, which evaluates it before the place is checked. A place outside the array throws an `ArgumentOutOfRangeException`; a module that catches, tests or casts to a class telling it from an `IndexOutOfRangeException` keeps the helpers, which throw the latter |
| any other bit operation | the helper of the library |
| `ToInt32`, `ToUint32` of ECMA-262 (#3249) | `PlyToInt32(x)`, `PlyToUInt32(x)`: below 2^63 in magnitude the low bits of `CLng(System.Math.Truncate(x))`, above it those of `x Mod 4294967296.0`, 0 for a NaN and the infinities |
| the text of a number or a truth value of ECMA-262 (#3250) | an integer `x.ToString(CultureInfo.InvariantCulture)`; a `Double` `PlyFormatEcma(x)`, the framework's shortest digits laid out by `Number::toString`; `If(b, "true", "false")` |
| the digits of an integer in a radix (#3250) | `x.ToString("x8", …)` for hexadecimal bits, `x.ToString("D5", …)` for a padded decimal number, else `PlyRadix(bits, radix, digits, upper)` or, with a minus sign, `PlyRadixSigned` |
| `parseInt` of ECMA-262 (#3251) | `PlyParseInt(s, radix)`, a radix of 0 for none: radix 10 by `Double.Parse`, a power of two to the nearest `Double` through the leading 59 to 64 bits and a sticky one, any other radix in V8's runs of digits |
| `bigint`, an integer of any size (#3280) | `System.Numerics.BigInteger` with its own operators, `/` and `Mod` for the truncating division, which throw a `DivideByZeroException`; a variable nothing was stored into is `BigInteger.Zero`. A constant is `BigInteger.Zero`, `.One`, `.MinusOne` or `New BigInteger(255)`; one no `Long` holds is a `Private ReadOnly` field, `Big1`, parsed once and declared before every other field that may read it |
| a conversion from or to `bigint` | `CType(x, BigInteger)`, an `OverflowException` for a NaN and an infinity; a trapping one to a fixed width `CInt(x)`; a wrapping one `CInt(CUInt(x And UInteger.MaxValue))`, without the `And` where a mask of the source bounds x already; to `Double` `PlyBigToDouble(x)`, which rounds to nearest where .NET cuts the bits it does not keep |
| the test of a regular expression of ECMA-262 (#3270) | `Pattern1.IsMatch(s)`: each pattern with its flags is one `Private ReadOnly` field of the module, `New Regex("…", RegexOptions.CultureInvariant)`, declared before every other field; the pattern is the conversion the interpreter and the C# backend use, `$` as `\z` and every class written out |
| a repeated code unit, a repeated string (#3271) | `New String(c, n)`; `PlyRepeat(s, n)`, one `StringBuilder.Insert(0, s, n)` into the capacity of the result, an `OverflowException` for a negative count |
| a trim of the white space of ECMA-262 (#3315) | `s.Trim(WhiteSpace)`, `s.TrimStart(WhiteSpace)`, `s.TrimEnd(WhiteSpace)`: the 25 code units of the standard are one `Private ReadOnly` `Char()` of the module; .NET's own white space is `s.Trim()` from .NET Framework 4 on |
| a split of ECMA-262 (#3329) | `s.Split(","c)`, `s.Split(New String() {", "}, System.StringSplitOptions.None)` at a constant separator or a code unit without a limit; else `PlySplit(s, separator, limit)`, where an empty separator gives the code units and a limit the first parts |
| `padStart`, `padEnd` of ECMA-262 (#3329) | `s.PadLeft(n, "0"c)`, `s.PadRight(n, "0"c)` by a constant code unit, a length that is not a constant as `System.Math.Max(n, 0)`; `PlyPad(s, n, filler, atStart)` by any other filler |
| the first occurrence replaced (#3329) | `PlyReplaceFirst(s, needle, replacement)`, one ordinal search |
| `toFixed` of ECMA-262 (#3330) | `PlyFixed(x, n)`: `x.ToString("F2")` of the framework, whose digits are exact and which takes a tie to the even digit; a tie - `Abs(x) * 2^(n + 1)` is an odd integer - whose last digit is even has it raised by one |
| a string of code units (#3315) | `PlyFromCodeUnits(units)`, `PlyFromCodeUnits(units, start, count)`: the units copied by `Buffer.BlockCopy` into the `Char()` the string is made of, an `IndexOutOfRangeException` for a range outside the array |
| a text written to standard output or error (#3316) | `PlyWrite(Output, s)`, `PlyWrite(ErrorOutput, s)`: UTF-8 without a mark on every platform, as node writes it, each stream one `Private ReadOnly` field of the module; `Nothing` writes nothing |
| secure random bytes (#3346) | `PlySecureBytes(SecureGenerator, n)`: a new `Byte()` filled by the one `RandomNumberGenerator` of the module |
| a random number (#3316) | `PlyRandom(Generator)`: `NextDouble` of one `System.Random` of the module, one thread at a time |
| a step of a variable inside a statement (#3537) | a statement of its own: `a[i++] = v` is `a(i) = v` and `i += 1`, `a[++i] = v` is `i += 1` and `a(i) = v`, `a[i++] \| a[i++] << 8` is `a(i) Or a(i + 1) << 8` and `i += 2`, `return a[i++]` is `Return a(i)`. Only where nothing can tell: the step is always evaluated, no closure captures the variable, the statement does not write it otherwise and the function has no `Try` |
| an assignment as a value (#3632) | a statement in front: `return (t = f(x)) == null ? 0 : t.V` is `t = f(x)` and `Return If(t Is Nothing, 0, t.V)`, the declaration `Dim t As C = f(x)` where nothing but other declarations stands between the two. Only where nothing can tell: it is always evaluated, once, and what the statement evaluates before it has no effect and reads no variable the assignment changes; where that may trap, or reads memory, the value is pure (`Passes/VisualBasicSplitBindings.cs`) |
| any other step, any other assignment as a value, a throw as a value | `PlyStep`, `PlyStepChk`, `PlyBind`, `PlyThrow(Of T)` |
| an assignment that combines the target's own value (#3537) | `x += y`, `-=`, `*=`, `/=`, `\=`, `<<=`, `>>=`, of a variable, a field, or an element at a variable or a constant |
| a test of an exception's class | `TypeOf e Is T` |
| closed tagged union `union<…>` (#1604) | `Object` under `Option Strict On`: `IrUnionOf` is `CObj(v)`; the tag `PlyUnionTag<n>(u)`, the first member `TypeOf u Is T`, `Nothing` the member that may be `Nothing`; a tested payload `DirectCast(u, T)`, an untested one `PlyUnionAs<n>_<m>(u)`, which throws an `InvalidCastException` for another member; `=`/`<>` `PlyUnionEquals<n>` (the same member, a number by `=`, a string ordinally, an object by identity) |
| the record of a shape (#1588, #1604) | `Public NotInheritable Class` with a public field per key, each starting with the default of its type; `IrNew` is `New T()`, the constructor that sets nothing the class's own `New`; a class keeps the source's reference semantics, so a record written through one variable is read through another |
| class, abstract or not (#3202) | `Class` inside the module, `MustInherit` for an abstract one, `NotInheritable` where nothing derives from it; `Inherits`, `Implements`; `Overridable`, `MustOverride`, `Overrides`, `NotOverridable Overrides` and, beside a method of a base with other parameters, `Overloads`; `Sub New` with `MyBase.New` or `Me.New` first; a base call `MyBase.M` |
| interface, a method or property that implements one | `Interface`; `Implements I.M` at each member |
| getter and setter | a `Property`; the setter is the method `set_P` where a property cannot hold it (it takes another type than the getter gives) |
| an accessor that reads or sets its own property of the same object (#3314) | `DirectCast(Me, C).P`, which dispatches as `Me.P` does: of a bare `Me` the compiler warns that the property calls itself (BC42026), and the project makes a warning an error |
| shared field | a `Shared` field of its class; a private one is `Friend` where code outside the class names it |
| cast up or down, a cast that may fail, a test | `DirectCast(e, T)`, `TryCast(e, T)`, `TypeOf e Is T` |
| a constructor that does not run its base's (#1388) | `MyBase.New` with the empty class `PlyUninitialized`, a constructor of the base that runs no code |
| equality of a record class | `PlyEquals`, which accepts `Nothing` on either side |
| two blocks that each declare a variable of one name (#3211) | a declaration per block; the second gets a name of its own where Visual Basic does not let one hide the other |
| `list<T>` (#3220) | `System.Collections.Generic.List(Of T)`: `New`, `Count`, `l(i)`, `Add`, `Insert`, `RemoveAt`, `Clear`, `ToArray`; a literal is the list of an array. The last element taken is `PlyPopValue` (a `T?`) or `PlyPop` (a reference, `Nothing` for none). A search is `Contains` or `IndexOf`; one of a floating-point number by `===` `PlyIndexOfStrict`, one of a structure, or of a record by its fields, `PlyIndexOfEqual` with `PlyEquals`, where the list would use the reflection of `ValueType.Equals` |
| a loop over a list | `For Each x As T In l`, which throws an `InvalidOperationException` after a change of the list as the IR's checked loop traps; a live loop whose body may change a list or runs other code is an index that reads `l.Count` before each pass; `Exit For`, `Continue For` |
| `map<K, V>`, `set<T>` (#3343) | `System.Collections.Generic.Dictionary(Of K, V)`, `System.Collections.Generic.HashSet(Of T)`: `New`, `Count`, `m(k)`, `m(k) = v`, `Add`, `TryAdd` (`PlyTryAdd` below .NET Standard 2.1), `ContainsKey`, `Contains`, `Remove`, `Clear`. A key that may be absent is `PlyFindValue(Of K, V)(m, k)` (a `V?`) or `PlyFind(Of K, V)(m, k)` (a reference, `Nothing` for none) |
| a loop over a map or a set | `For Each entry As System.Collections.Generic.KeyValuePair(Of K, V) In m` with the key and the value declared from the entry, `For Each k As K In m.Keys`, `In m.Values`, `In s`. The framework walks its slots: the order of insertion while nothing was removed, and the order of a source of .NET always |
| an optional number, truth value or struct (#3221) | `T?`; none is `Nothing` and a value itself where the type is stated (a declaration, an assignment, an argument, a result), else `New T?()` and `New T?(v)`, as `Nothing` in `If(c, Nothing, x)` is 0; `x Is Nothing`, `x.Value`, `If(x, y)`; two fields `System.Nullable.Equals` |
| a view and a memory of numbers (#3267) | `System.ArraySegment(Of T)`, which shares the array: Visual Basic refuses a variable of a `Span(Of T)` (BC30668) but lets one stand inside an expression. A field, a property or a variable nothing was stored into is the segment of an empty array. `ViewOf` is `New System.ArraySegment(Of T)(a)`, a part of a view `.Slice(s, n)`, the length `v.Count`, a `stackalloc` the segment of a new array |
| an element of a view | `PlyViewGet(v, i)`, `PlyViewSet(v, i, x)`, and for a step `v.Array(PlyViewIndex(v, i))`: an `IndexOutOfRangeException` outside the view, where the segment's own indexer throws an `ArgumentOutOfRangeException` |
| a view copied, filled, compared, copied out | `v.CopyTo(w)`, `System.MemoryExtensions.AsSpan(v).TryCopyTo(…)`, `….Fill(x)`, `System.MemoryExtensions.SequenceEqual(Of T)(…)`, `v.ToArray()` |
| a view as elements of another type | `PlyViewCast(Of TFrom, TTo)`, a copy taken when it is made, as in C# without spans; into a writable view refused |
| an endian load or store on a view | `BinaryPrimitives.ReadUInt32LittleEndian(System.MemoryExtensions.AsSpan(v, i))` and its kin, a floating-point number by its bits; a store of a value that may trap or has an effect is `PlyWriteUInt32LittleEndian(v, i, x)`, which evaluates it before the place is checked |
| `&&`, `||`, conditional | `AndAlso`, `OrElse`, `If(c, a, b)` |
| a function type (#3293) | `System.Func(Of T1, …, TResult)`, `System.Action(Of T1, …)`, `System.Action` |
| a lambda | `Function(x As Integer) x + 1` where it only returns a value, else `Function(x As Integer) As Integer … End Function` or `Sub(x As Integer) … End Sub`; it shares the variables it captures with the procedure |
| a function or a method as a value | `AddressOf F`, `AddressOf o.M`; where nothing gives a function value its type - a branch of `If`, a comparison - `New System.Func(Of Integer, Integer)(AddressOf F)`; two are compared with `=`, which compares the procedures and objects they call |
| a call of a function value | `f(x)` of a variable, `e.Invoke(x)` of any other value; `Nothing` throws a `NullReferenceException` after the arguments |
| a conditional with a statement in a branch that is the whole value of a return, an assignment, a declaration or a store into a field (#3300) | `If c Then` … `Return a` … `Else` … `Return b` … `End If`, in every version, the statements of a branch in front of its own; not a declaration whose value names its variable, nor a field of a variable the function assigns |
| any other statement inside an expression | in front of the statement where it runs first; else `(Function() As T … End Function)()` where it stands, which runs only when the source evaluates it |
| a loop whose variable is one per pass (`let` of JavaScript) and captured | `Dim i2 As Double = i` at the start of the pass, written back in a `Finally` where the body writes it |
| a loop over the elements of an array (#3551) | `For Each x As T In a`, `x` of the elements' type or a wider integer: a loop from 0 to the length by one that starts with the read of the element, the step at the end of the pass or right after the read, as `foreach` and `for … of` arrive. Only where nothing else names the index and neither the loop nor a closure writes the variable of the array. A view stays a counted loop: the segment of `Nothing` is an empty view, `For Each` over it throws |
| a loop that counts an `Integer`, `Long`, `UInteger` or `ULong` by a constant (#3536) | `For i As Integer = 0 To a.Length - 1 Step 2` … `Next`, `Exit For`, `Continue For`. Visual Basic evaluates the bound once and runs the pass with it, so: the bound is made of constants, lengths and variables the loop leaves alone; one less or one more than it does not wrap around, which a parameter's value could; nothing in the body writes the variable, no closure captures it and nothing reads it after the loop. With integer checks on the step after the last pass stays within the type |
| other loops, `continue` of a `for` with a step, switch, `break` | `Do … Loop`, a `GoTo` to a label before the step, `Select Case` with `Case Else` last, `Exit Do` / `Exit Select` |
| try, catch with filter, finally, throw, rethrow | `Try`, `Catch e As T When c`, `Finally`, `Throw`, `Throw` |
| globals, tables, the module's initializer | `Private` fields with initializers, `Private ReadOnly` arrays, `Sub New` |

With integer checks on (`--vb-integer-checks`) the operators and conversion functions throw, so the
IR's checked `+ - *` and negation are the operators and the wrapping ones are written out through
helpers that cannot overflow: in the next wider type for 32 bits, in 32-bit halves for 64 bits
(`PlyAddWrap`, `PlySubWrap`, `PlyMulWrap`, `PlyNegWrap` over `PlyBits`, `PlyAddBits`, `PlyMulBits`), a
conversion that keeps the low bits through `PlyWrap<T>` of the two's complement, the logical right
shift of a signed value through `PlyShrU`, a step through `PlyStepWrap`.

A member whose name differs from another's by case alone, or is a member every object or exception has,
gets a name of its own; a module function a class member hides is called through the module
(`M.F(x)`).

Refused: a loop over a type of map or set in JavaScript's order where the module removes from one of that type, and
a live loop that may change what it walks, itself or in what it calls - below .NET Standard 2.1 a checked one as well -
(`PLY2657`, #3347); a set for .NET Framework 2.0 and a floating-point key below .NET Standard 2.1, whose hash tells the
NaNs and the zeros apart (`PLY2656`); the dynamic type, volatile views, foreign functions, structs without fields, a union whose members an `Object` does not tell apart (two of one .NET type, or two
that may be `Nothing`) (`PLY2656`), `=` of a union with a struct member, as in the C# backend, and
code points of a string and every other operation of the host: arguments, environment, files,
clocks (`PLY2657`).

### Verification of Visual Basic .NET

- `VbNetDifferentialTests`: every prototype fixture, emitted for `vbnet/vb16.9` with `RemoveIntegerChecks`
  and with integer checks on, compiled by Roslyn in memory with the project's options and called,
  returns what the IR interpreter returns; `VbNetIntegerChecksTests` calls the wrapping operations at
  the boundaries of each type and SplitMix64 with integer checks on; the first
  fixtures compile without a warning in every language version. `VbNetBackendTests` compiles them
  against the reference assemblies of all nine frameworks. `VbNetClassTests` does the same for
  hierarchies, interfaces, properties, clashing names and the classes of a script, whose values are node's,
  and `VbNetListTests` for lists, their loops and optional values, with integer checks on as well.
  `VbNetNumberTests` holds the words, texts and `parseInt` of ECMA-262 to the interpreter, and the texts of doubles
  to those node wrote for the reference vectors, in every language version and framework.
  `VbNetViewTests` holds the span and memory fixtures to what the C# compiler's build of them computes, in the forms with
  and without spans and with integer checks on and off. `VbNetTextTests` holds the test of a regular expression to
  node's answers for a table of patterns and subjects, and a repeated string to the texts of ECMA-262.
  `VbNetBigIntTests` holds every operation on integers of any size to the interpreter at the limits of each width, the
  conversion to `Double` at its ties, and `BigInt` of a script to node's values. `VbNetFunctionTests` holds function
  values to what the C# compiler's build of the function fixtures computes, and closures of loops and statements inside
  an expression to node's values. `VbNetHostTests` holds the trims to the white space the standard lists, over every
  code unit, strings of code units and texts in UTF-8 to those written out, and accessors that use their own property.
  `VbNetEcmaTextTests` holds splits, paddings and replacements to the interpreter over pairs of texts, and `toFixed` to
  its arbitrary precision at ties, beside them and at random numbers. `VbNetIntegerTests` holds byte orders, rotations and bit counts of every width to the bit-by-bit reference of the
  integer operations, numbers in bytes to .NET's `BinaryPrimitives`, and the handler of an index outside an array to
  the interpreter, with and without the framework's members and with integer checks on and off. `VbNetMapTests` holds maps, sets and their loops to
  the interpreter for keys and values of every kind, and each loop the framework would walk otherwise to its refusal.
- `VbNetOracleTests` (layer `visualbasic`): `VbNetRunner` builds the modules with a generated driver by
  `dotnet build` of the pinned SDK, offline, and runs it: the prototype fixtures in every language
  version, the Visual Basic .NET fixtures as written and after the round trip, the generated project, and
  the bytes of `console.log` and `console.error` on their streams.

## Cipher known-answer tests

`polypiler-tooling cipher kat --targets visualbasic` ([#3238](https://github.com/Hawkynt/Polypiler/issues/3238))
translates a Cipher algorithm file for `vbnet/vb16.9` into `src/`, writes a C# test project that
references the generated `.vbproj` (`Templates/Kat.Tests.VisualBasic.csproj.txt`) and runs
`dotnet test`. The library is compiled by the project the backend writes, warnings as errors. The
driver is the one of the C# target (`Templates/KatTests.cs.txt`): it works on the compiled assembly by
reflection, so names count with their case. What it reaches a translation through:

| What the vector does | What the driver uses |
| --- | --- |
| names its algorithm | an element of a list or an array a field of the module holds, whose `name` is the name |
| makes the instance | `CreateInstance` |
| sets a property | the property, else the field, else the method `set_<name>` of a setter with a type of its own, else the one member named so with a number after it, where another differs from the name by case alone |
| calls a method | the method of the name, optional parameters left out, else the one numbered as a property is |
| gives a value | the declared type: numbers with a range check, `String`, `BigInteger`, arrays, `List(Of T)`, `Nothing` for null and undefined |
| expects bytes | a sequence of whole numbers from 0 to 255 |

`--targets vbscript` translates and runs nothing yet.
