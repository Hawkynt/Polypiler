# Variants

The dynamic type of the IR: a value that carries its own tag, as Visual Basic's `Variant` and COM's
`VARIANT` do (#1556). The IR states only how a value is made, how its tag is read and how its payload
is taken out; what a language computes with its dynamic values - Visual Basic's promotion of `Integer`
arithmetic to `Long`, its `Null` - is the frontend's code written over those three operations, so
every backend that has them computes what the source language computes.
Related: [repository README](../../README.md) · [ADR 0300, static types first](../adr/0300-static-types-first.md) · [closed unions](unions.md) · [optional values](optional-values.md) ·
[exceptions](exceptions.md) · [the classic Visual Basic frontend](../architecture/VISUALBASIC-FRONTEND.md) ·
[IR and analysis](../architecture/IR.md).

## The model

- **Type.** `IrType.Variant`, written `variant`, `IrTypeKind.Variant`. A variant is a local, a
  parameter, a result, a global or an element of an array (`variant[]`, #1567), whose new elements are
  `Empty` and which `ArrayCopy` copies as values, and the payload of a sequence or a map holds more of
  them. No struct field, record field or optional value holds one, and there is no constant of it; the
  verifier refuses each.
- **Tags.** `IrVariantTag`, numbered as the COM `VARENUM` below 256 (copied exactly from `wtypes.h`,
  [MS-OAUT] §2.2.7, so Visual Basic's `VarType` is the tag itself), and from 256
  (`IrVariants.FirstOwnTag`) Polypiler's own, for values of JavaScript, Python and Perl that COM has no
  number for (#1583); no Visual Basic code observes one, and the Visual Basic backend refuses them:

  | Tag | Number | Payload |
  | --- | --- | --- |
  | `Empty` | 0 | none: a value not assigned yet |
  | `Null` | 1 | none: a value known to be missing |
  | `I16` | 2 | `i16` |
  | `I32` | 3 | `i32` |
  | `F32` | 4 | `f32` |
  | `F64` | 5 | `f64` |
  | `Currency` | 6 | `i64`, ten thousandths |
  | `Date` | 7 | `f64`, days since 1899-12-30 |
  | `String` | 8 | `str` |
  | `Object` | 9 | an object reference or none, of the root object type `IrVariants.RootObjectType`: a reference of any class |
  | `Bool` | 11 | `bool` |
  | `Decimal` | 14 | the decimal type of the IR, `IrVariants.DecimalType`: `u32[]` of the four words of .NET's `decimal.GetBits` |
  | `U8` | 17 | `u8` |
  | `I64` | 20 | `i64` |
  | `U64` | 21 | `u64`: COM's `VT_UI8`, Perl's UV |
  | `Undefined` | 256 | none: JavaScript's `undefined`, which is no `Null` |
  | `Sequence` | 257 | `variant[]`: a JavaScript or Perl array, a Python list |
  | `Map` | 258 | `map<str, variant, insertion>`: a JavaScript object, a Perl hash, a Python dict |
  | `Function` | 259 | `fn(variant[]) -> variant`: the arguments as a sequence |
  | `BigInt` | 260 | `bigint` |

  - **The root object type** (`IrVariants.RootObject`) is a class of the library named `Object`, with
    no base and no members, that every class derives from: .NET's `System.Object`, Java's `Object`,
    Python's `object`. A variant of the tag `Object` is made of a reference of any class or interface
    (`IrVariants.IsPayload`); its payload is of the root type, which `IrCast` takes back to its class.
    The module format names it as it names the exception classes of the library.
  - **The decimal type** (`IrVariants.DecimalType`) is the value COM's `DECIMAL` holds as .NET writes
    it: the low, middle and high words of the 96-bit unsigned coefficient, then the flags, the scale
    (0 to 28) in bits 16 to 23 and the sign in bit 31; the value is (-1)^sign × coefficient / 10^scale.
    No new type of the IR, so every backend that writes `u32[]` writes it; its arithmetic is the
    language's helpers, as every operation of a variant is.

  `IrVariants.PayloadType(tag)` gives the payload type, `IrVariants.TagOf(type)` the tag a value of a
  type is boxed with (never `Currency`, `Date` or `Decimal`, whose payload types are shared; `Object`
  for a reference of any class), `IrVariants.IsMissing(tag)` whether a tag has no payload, `IrVariants.Uses(module)`
  whether a module needs a backend that writes the type.
- **Operations.**
  - `IrVariantOf(tag, value)` makes a value: `value` is of the tag's payload type, and absent exactly
    for `Empty`, `Null` and `Undefined`.
  - `IrVariantTagOf(value)` is the tag as an `i32`.
  - `IrVariantValue(value, tag)` is the payload of a value of that tag, and traps with
    `IrTrap.InvalidCast` on any other tag, as a .NET cast of an `object` to a value type it does not
    hold throws. `IsTested` marks one the frontend has tested the tag of first: the meaning is the
    same, a backend may leave the test out.
- **No operators.** No arithmetic, comparison, conversion or equality takes a variant; a frontend
  tests the tag and works on payloads. A tested payload and the other two nodes never trap
  (`IrShape.IsTrapFreeNode`), which the effect summaries see.
- **Boundary.** A value crosses the interpreter's boundary as an `IrVariant(tag, value)`, the payload
  a .NET value of its type (`(short)5`, `"a"`), `IrVariant.Empty` and `IrVariant.Null` without one,
  an array of them as an `IrVariant[]`; one of another shape is refused as an argument.
- **Module format.** The type is its kind; the three nodes are tags of their own after the last
  older one, so every older layout reads as before.

## In the backends

| Backend | A variant | Tag | Payload of a tag not tested |
| --- | --- | --- | --- |
| Visual Basic | `Variant`: `Empty`, `Null`, the payload through its conversion function (`CInt(x)`, `CLng(x)`, `CDate(x)`, `CCur(CDec(x) / 10000)`); arrays `Variant()` | `VarType(v)` | a test that raises error 13, then the conversion function (`CLngLng(CDec(v) * 10000)` of a currency) |
| C# | `object`: `null` for `Empty`, `System.DBNull.Value` for `Null`, a currency the `decimal` of its amount, a date the nested `VariantDate` of its days, an object reference itself, every other scalar payload boxed as its own type; a decimal, a sequence, a map, a function, a big integer, `undefined` and an object reference that is none the nested `VariantBox` of its tag and payload; arrays `object[]` | the helper `VariantTag`, by the type of the box; `VariantTagWide` in a module that uses a tag of #1583 or a `U64`, which reads a `VariantBox`'s tag and takes any other reference for `Object` | the cast, through `VariantPayload`, which turns `Empty` and `Null` into the `InvalidCastException`; `VariantObject` for an object, `VariantBoxed` and the cast for a boxed tag |
| JavaScript | a pair `[tag, payload]` (`[0]`, `[1]` without one); arrays of pairs | `v[0]` | `$variant(v, tag)`, which throws the `InvalidCastError` |
| Python | a tuple `(tag, payload)` (`(0,)`, `(1,)`); lists of tuples | `v[0]` | `_ply_variant(v, tag)`, which raises the `InvalidCastError` |
| C++ | `PlyVariant`, a struct over a `std::variant` of the kinds the module uses, `Empty` when new, a missing kind a `std::monostate`; `PlyVariant::of<PlyVariant::I16>(x)` makes one; an object reference a `std::shared_ptr<void>`, a sequence, a map, a decimal and a function shared by a `std::shared_ptr` (#4378) | `v.tag()`, compared with the constant `PlyVariant::I16` | `v.as<PlyVariant::I16>()`, which throws `std::bad_cast` |
| Perl | an array reference `[tag, payload]` (`[0]`, `[1]` without one) | `$v->[0]` | a test of the tag that dies as an `InvalidCast`, then `$v->[1]` |
| VBScript | its own `Variant`: `Empty`, `Null`, the payload through the conversion function of the tag (`CInt`, `CLng`, `CSng`, `CDbl`, `CBool`, `CByte`, `CStr`, `CDate`, `CCur` of the ten thousandths / 10000); untyped `Dim`s, arrays of them `Empty` when made | `VarType(v)` | a test that raises the `InvalidCastException`, then the conversion function (`Round(CDbl(v) * 10000)` of a currency, `CDbl` of a date) |
| Rust | `PlyVariant`, an enum of the kinds the module uses, `Empty` and `Null` always two of them (#4757); a parameter that is only read a `&PlyVariant` | `matches!(v, PlyVariant::I16(_))` against a kind, `v.tag()` elsewhere | `v.as_i16()` gives an `Option`, whose `None` is the trap: `.expect("InvalidCast")`, or the `Error` of the trap policy `result` |
| Go | `any`: `nil` for `Empty`, the payload as Go writes its type, exported types of the package for the kinds Go has none for (`Null`, `Undefined`, `Currency`, `Date`, `Decimal`), the pointer to its own class for an object (#4392) | `plyVariantTag(v)`, a type switch | a type assertion, `v.(float64)`, which panics |
| JVM | `Object`: `null` for `Empty`, a scalar in its box (`Short`, `Integer`, `Long`, `Float`, `Double`, `Boolean`, `Byte`), a text, a `BigInteger`, an `Object[]`, a map, a function and an object as the reference itself; an object of the class `<Module>$Variant` with the fields `tag` and `value` for `Null`, `Undefined`, a `U64`, a currency, a date, a decimal and a reference that is `null` (#4881) | `<Module>$Variant.tagOf(v)`, `instanceof` of one class after the other | `<Module>$Variant.payloadOf(v, tag)`, which throws `ClassCastException`, then the cast and the unboxing; the cast alone where the tag was tested |

JavaScript and Python keep the tag because their own values cannot tell an `i16` from an `i32` or an
`f64`, which the source language can. C# boxes a date in a class of its own rather than as a `DateTime`,
whose `FromOADate` rounds to the millisecond, and boxes the tags of #1583 but an object in a
`VariantBox`, so that their tag is read from the box whatever C# type the payload has - a map of
`KeyedSlots`, a delegate type of the class. JavaScript and Python write every tag in the pair or the
tuple, its payload as they write the payload's type. JavaScript refuses a currency, and writes an `I64` and a `U64` as
their `BigInt` (`[20, value]`, `[21, value]`) where the profile has the type, refusing them before
ES2020; C# boxes a `U64` as a `ulong`, Python as its `int`. Visual Basic writes a currency only
where the profile has `LongLong` (vba7-64), and refuses a `U64`, which it has no type of, naming the
tag. VBScript, whose every value is a `Variant`, writes the subtypes it has and refuses with `PLY2650`
the tags it has none of: `I64` (no `LongLong`), `U64`, `Decimal`, an object and every tag of #1583. Perl writes every tag in the pair as it writes the payload's
type. Go refuses the identity of two functions where the module makes one a value, and an exception of
the library as an object. Rust refuses an object, a decimal, a sequence, a map and a function by the tag's
name where the module makes one or reads one it never asked for, and a global of the type. MSIL and Batch have no form of the type yet and refuse it with their
type diagnostic.

## Semantics tables

What a language computes with its dynamic values is data the shared framework reads
([ADR 0300](../adr/0300-static-types-first.md) decision 4): an `IDynamicSemantics`
(`Polypiler.Core.Analysis.Dynamic`) states, per `DynamicOperation` and pair of operand elements of the
[lattice](../architecture/IR.md), the element of the result (`Result`), how it may fail (`Trap`: an IR
trap or the language's error number), and the typed IR of the pairs that have one (`Expand`, or none,
where the language's helper stays). `Classify` recognises the frontend's helper calls as operations,
so the framework never names a helper itself. `IrModule.DynamicSemantics` names the table of a
module by its language.

The first table is classic Visual Basic's, `VisualBasicFrontend.Semantics`: the kinds are computed by
the very rules the lowering uses, so the table and the frontend cannot disagree; `Integer` arithmetic
promotes to `Long` and `Long` to `Double` instead of raising error 6, `Null` propagates, `Empty` is 0
or `""`, a string that is no number raises error 13, a division by zero error 11, a `Double` beyond
range error 6, and every two kinds are told apart (`VarType` does), so their join is a union. Typed
expansions exist where the result has one kind: `+ - *` with a `Double` result (through `PlyCheckD`),
`/` with a `Double` quotient (`PlyDivD`), `^` (`PlyPow`), the comparisons of numbers, `&` and `+` of two
strings, the negation of a `Double`, a number or a `Boolean` as a condition and a number as a `Double`.
The tests run every operator on every pair of sample values of the scalar kinds through the helpers in
the interpreter and hold each result's kind against the table, each failure against its trap; they
found that `"12" + date` is a `Date`, as the helpers compute it, where the lowering had said `Double`.

The second is JavaScript's, `JavaScriptFrontend.Semantics` (`JsSemantics`), with its runtime in
`JsHelpers`: ECMA-262's ToPrimitive, ToNumber, ToString, ToBoolean, ToInt32 and ToUint32, Abstract
and Strict Equality, the relational comparison and the operators `+ - * / % ** & | ^ << >> >>>`,
unary `-` and `~`, and `typeof`, written as IR functions (`PlyJs*`) over the variant's tag and
payload. A Number is an `f64`, and every integer or `f32` element is a Number too, so two of them
join to an `f64`; `undefined` and `null` are the two missing values; an array, a plain object and an
instance convert to their text (an array's elements joined by commas, `"[object Object]"` otherwise),
and `===` compares them by identity - a map's too, which `IrReferenceEquals` accepts. `+` is a string
when either side is only a string or an object, a Number when neither may be one, and a union of the
two otherwise; the other arithmetic and bitwise operators give a Number, the comparisons a Boolean.
A function converted (its source text is not kept) and a BigInt anywhere but in `===` and `typeof` are
refused with a `TypeError`, which `Trap` states. Typed expansions exist for numbers (the operators,
with ToInt32 and the five low bits of a shift count), for strings (`+`, the comparisons by code unit,
`==`, `===`), for a string and a primitive under `+`, for a Number and a string under `==`, and for
the conversions and `typeof` of one exact kind. The tests run every operator on every pair of 29
sample values through the helpers in the interpreter and compare each outcome with node's on the
same values, recorded in `tests/fixtures/javascript/semantics/golden/operators.golden` by
`record.mjs` beside it; an `EndToEnd` test runs node again. The refusals are the only differences,
and `**`, which ECMA-262 leaves implementation-approximated, may differ by one unit in the last place.

The third is Perl's, `PerlFrontend.Semantics` (`PerlSemantics`), with its runtime in `PerlHelpers`
(`PlyPl*`). A scalar is `undef` (`Undefined`), an IV (`i64`), a UV above the IVs (`u64`), an NV
(`f64`), a string, a comparison's result (`Bool`: `1` or the empty string, 1 or 0) or a reference to
an array, a hash or code. IVs, UVs and NVs stay apart (an integer type joins to `i64`, two `u64` to
`u64`, a float type to `f64`, any two of them to a union). The
operator decides the conversion: `+ - * / % **`, unary `-`, `== != < <= > >= <=>` take numbers; `.`,
`eq ne lt le gt ge cmp` take texts; a value as a condition, `defined` and `ref` take neither. The
helpers follow perlop and perldata, with perl as the oracle where those leave a rule open:
- **A string's number.** It is its longest numeric prefix after white space. A whole string of
  decimal digits is an IV, a UV above the IVs up to 2^64 - 1; any other number is an NV, so `"3abc"` is 3, `" 12 "` 12, `"0x10"` 0
  and `"abc"` 0. A whole string with an exponent whose value is an integer below 2^53 is an IV again
  (`"1e3"`). `inf`, `infinity` and `nan`, in any case, are the infinities and the NaN, whatever follows.
- **Integers first.** An operator takes the integers first wherever perl's `PERL_PRESERVE_IVUV`
  does. An operand counts as an integer when it is an IV, a UV, a comparison's result, a string of
  one, or an NV that is integral and below 2^53. The result is an IV where it fits, a UV where it is
  positive and fits 64 bits, and an NV beyond them.
- **The edge cases.**
  - `/` divides as NVs unless the dividend is beyond 2^53 and divides exactly.
  - `%` takes the integers with the sign of the right operand, and `fmod` beyond 2^64.
  - `**` squares an NV for a base that is a power of two, multiplies in 64 bits where the base's bit
    length times the power is at most 64 - that product wrapping as perl's does, so `3 ** 2**63` is
    1 - and calls `pow` otherwise.
- **Unary `-`.** It turns a string's sign where the string is no number (`-"foo"` is `"-foo"`,
  `-"-foo"` `"+foo"`).
- **An NV's text.** It is `%.15g`, `Inf`, `-Inf` or `NaN`, and both zeros are `0`.
- **False values.** `undef`, 0, `""` and `"0"` are false; `"0.0"`, `"00"` and a NaN are true.

One value has no element of the table, and the helpers refuse it with an `InvalidCastException`: a
reference converted, whose text is its address.

A division or a remainder by zero dies with perl's message. `Trap` states each of these. Typed
expansions exist where the result has one kind:
- the conversions and `.` of strings, IVs, UVs and comparisons' results;
- the numeric comparisons of IVs and NVs, `<=>` of IVs;
- the string comparisons of strings;
- `/` of an NV dividend;
- the negation of an NV;
- a value as a condition, `defined` and `ref` of one exact kind;
- `SvIV` of an IV or a UV and `SvNV` of an IV or an NV, where the source wants an integer or a float
  (`DynamicOperation.ToInteger` and `ToFloat`).

The tests run every operator on every pair of 64 sample scalars through the helpers in the
interpreter. Each outcome must match perl 5.42's text on the same values, and for a number also
whether perl holds it as an IV, a UV or an NV. The outcomes are recorded in
`tests/fixtures/perl/semantics/golden/operators.golden` by `record.pl` beside it, and an `EndToEnd`
test runs perl again. All 86,409 cases agree.

The Perl frontend imports its scalars onto the table (#1595): a parameter or a result without a
contract, `$_[N]`, a signature's scalar and a lexical scalar are variants, every operator on one a
helper call, and `SvIV` (`PlyPlIv`: an NV truncated, one above the IVs the bits of its UV held at
`UV_MAX`, so `1e30` is -1, a NaN 0), `SvNV` (`PlyPlNv`), the text and the truth take a variant where
the source fixes a kind. `++` is perl's magic increment (`PlyPlInc`: `"az"` to `"ba"`, `"Zz"` to
`"AAa"`, `"a9"` to `"b0"`; one added to any other value). The static ratio of the fixtures of
`tests/fixtures/perl/frontend`, translated to C# without contracts, is in the pull request of #1595
and in their type reports in `tests/fixtures/perl/golden/translations`.

The fourth is Python's, `PythonFrontend.Semantics` (#1594), with helpers over the variant in
`PyHelpers` (`Polypiler.Core.Frontends.Python/Semantics`, prefix `PlyPy`): `+ - * / // % **`,
`& | ^`, the comparisons, `==` and `is`, the negations, the truth, `str()`, `repr()`, `int()` and
`float()` of `None`, `bool`, `int`, `float`, `str`, `list` and `tuple` values. An `int` is a `bigint`
(tag 260), and the integer types join to it rather than into a union. `bool` and `int` promote to
`float`. `/` is always a `float`; `//` and `%` floor. A str or list repeats by an `int`, and `str % x`
formats `%s %r %d %i %%`. A list or a tuple compares item by item. A `TypeError` is raised where
CPython raises one, with CPython's message, and so is a `ZeroDivisionError`. Typed expansions exist
for `+ - *` of numbers, `+` of strs, the comparisons of numbers and of strs, the negation, the truth
of a scalar and a `float` or `str` already of its type; `/` keeps its helper. The tests run every
operator on every pair of 34 sample values through the helpers in the interpreter and hold each
outcome to `tests/fixtures/python/semantics/golden/operators.golden`, which `record.py` writes under
the pinned CPython (an `EndToEnd` test records it again). The deviations are documented: a negative
number to a fractional power raises `ArithmeticError` where CPython gives a complex, a `float` power
may be one unit in the last place from C's `pow`, `is` of numbers, strs and tuples compares values,
and another `str %` conversion raises `RuntimeError`.

## De-dynamicization

The shared pass `DeDynamicize` (`Polypiler.Core.Optimize/Specialize`, ADR 0300 decisions 1 and 3)
types the variants of a module that names its table. Within a function it carries the facts of every
variant place through the tree - joined where branches meet, iterated at every loop head to a fixed
point, at most 12 passes - and gives a local every read of which sees one exact kind that kind's type:
`Dim s: s = CDbl(0): For i = 1 To 10: s = s + CDbl(i): Next` makes `s` an `f64` whose additions are
typed. Exact integers carry the range the program proves (#1591): the test of a `For` loop bounds its
counter by the limit, and `Integer + Integer` whose result's range fits an `Integer` stays one, so
`For i = 1 To 10` over a `Variant` makes `i` an `i16`. A `Long` accumulator stays a variant, as
`Long + Long` may promote to `Double` and its range grows with every pass. A test of a tag -
`VarType(v) = vbDouble`, `IsNull(v)`, `IsEmpty(v)`, a switch on the tag - narrows each branch: there
an operation of `v` is typed, a payload of it is read as tested, and a branch no value reaches is
folded. Across the module a call whose variant arguments are all proven exact calls a clone of its
function for that signature (#1564's budgets: four clones, twelve rounds). Places it cannot follow -
captured by a lambda, bound inside an expression, written by a statement it does not model - stay
variants; a budget exceeded leaves a place dynamic and never refuses a program.
With `DeDynamicizeOptions.Unions` on, a local, a parameter of a clone or a result proven to hold one of
two to four exact types of distinct IR types becomes their closed union (#1589, [unions](unions.md))
instead of a variant; the command line turns it on for the backends that write unions (C#, JavaScript
and Python).
`DeDynamicize.Typing` gives the same findings without rewriting the module, for a frontend that writes
them with its own lowering: classic Visual Basic does (#1591), so its typed output is byte for byte
what its former inference wrote, and so does VBScript for a program of procedures, which it lowers
through the same classic component (#1592).
`translate --type-report` counts what the translation made of every place (ADR 0300 decision 7).
