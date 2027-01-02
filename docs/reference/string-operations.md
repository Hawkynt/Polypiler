# String operations

**Status:** implemented for the prototype: the IR, the C# and the JavaScript frontend, the C# and the JavaScript backend in every profile ([#1314](https://github.com/Hawkynt/Polypiler/issues/1314)).

A string of the IR, `str`, is an immutable sequence of UTF-16 code units that is never null; a code
unit is a `u16`. An unpaired surrogate is a code unit like any other. Every comparison, search and
split is ordinal - by code unit, never by culture - and every index and length counts code units.
Only `for…of` and `codePointAt` of JavaScript see code points, and each has an operation of its own.
`StringOperations` (`Polypiler.Core.IR/String`) holds the typing rules and the meaning the
interpreter runs; each operation has a spec document under [`spec/intrinsics/string`](../../spec/intrinsics/string),
and the type is [`spec/types/text/str.yaml`](../../spec/types/text/str.yaml).

## Operations

| Operation | Signature | Meaning | Trap |
| --- | --- | --- | --- |
| `StrLength` | `str → i32` | number of code units | — |
| `StrCodeUnitAt` | `(str, i32) → u16` | the code unit at an index | `IndexOutOfRange` outside `[0, length)` |
| `StrConcat` | `(str, str, …) → str` | two strings or more, in order | — |
| `StrFromCodeUnit` | `u16 → str` | the string of one code unit | — |
| `StrFromCodeUnits` | `(u16[], i32, i32) → str`, `u16[] → str` | a range of an array, or all of it | `IndexOutOfRange` outside the array |
| `StrToCodeUnits` | `str → u16[]` | a new array of the code units | — |
| `StrRepeat` | `(u16, i32) → str`, `(str, i32) → str` | the value `count` times | `IntegerOverflow` for a negative count |
| `StrSubstring` | `(str, i32, i32) → str`, `(str, i32) → str` | a range, or from a start to the end | `IndexOutOfRange` outside the string |
| `StrEquals` | `(str, str) → bool` | the same code units in the same order | — |
| `StrCompareOrdinal` | `(str, str) → i32` | -1, 0 or 1 by the first differing code unit, a proper prefix first | — |
| `StrIndexOf` | `(str, str \| u16[, i32]) → i32` | the first start at or after `from` (0), or -1; an empty needle stands at `from` | `IndexOutOfRange` for `from` outside `[0, length]` |
| `StrLastIndexOf` | `(str, str \| u16[, i32]) → i32` | the last start at or before `from` (the length), or -1 | as `StrIndexOf` |
| `StrStartsWith`, `StrEndsWith`, `StrContains` | `(str, str \| u16) → bool` | by code unit | — |
| `StrReplaceAll` | `(str, str, str) → str`, `(str, u16, u16) → str` | every occurrence, left to right | `InvalidOperation` for an empty needle |
| `StrReplaceFirst` | `(str, str, str) → str` | the first occurrence; an empty needle stands at 0 | — |
| `StrSplit` | `(str, str \| u16, i32) → str[]` | ECMA-262's split: `""` is `[""]`, an empty separator splits between every two code units, a limit that is not negative keeps the first parts | — |
| `StrJoin` | `(str, str[]) → str` | the parts with the separator between each two | — |
| `StrTrim`, `StrTrimStart`, `StrTrimEnd` | `(str, i32 set) → str` | without the white space of the set, a constant | — |
| `StrPadStart`, `StrPadEnd` | `(str, i32, str) → str` | ECMA-262's padding: the filler repeated and its last copy cut; the string itself when it is long enough or the filler is empty | — |
| `StrCodePointAt` | `(str, i32) → i32` | a pair of surrogates as its code point, any other code unit as itself | `IndexOutOfRange` outside the string |
| `StrNextCodePoint` | `(str, i32) → i32` | 2 for a pair of surrogates at the index, 1 otherwise | `IndexOutOfRange` outside the string |

A string is storable in locals, parameters, results, module constants (`IrModuleConst.OfStrings`) and
arrays; an array of strings is always a reference array, never a typed array. `new str[n]` does not
exist: no string could fill it, and .NET fills it with `null`. A struct with a field of type `str` has
no default value, for the same reason.

### The two white-space sets

| Set | Code units | Source |
| --- | --- | --- |
| `DotNet` (0) | U+0009–U+000D, U+0020, U+0085, U+00A0, U+1680, U+2000–U+200A, U+2028, U+2029, U+202F, U+205F, U+3000 | `char.IsWhiteSpace` (Unicode `White_Space`), as the .NET API reference lists it |
| `Ecma` (1) | U+0009–U+000D, U+0020, U+00A0, U+1680, U+2000–U+200A, U+2028, U+2029, U+202F, U+205F, U+3000, U+FEFF | ECMA-262 2022 §12.2 `WhiteSpace` and §12.3 `LineTerminator` |

U+0085 is white space only to .NET and U+FEFF only to ECMA-262; U+180E and U+200B are neither.
The tests compare both tables with the Unicode data of the runtime.

## C# frontend

`CSharpStringApi` is the table; every row has a test. `string` locals, parameters, results, `const`
and `static readonly` fields and `string[]`; literals of every kind (the compiler folds them, `\U`
as a pair of surrogates); `s.Length`, `s[i]`; `+` and `+=` on strings and chars, `string.Concat`,
interpolation whose holes are strings or chars; `==`, `!=`, `Equals` (also with
`StringComparison.Ordinal`); `string.CompareOrdinal(a, b)` and `string.Compare(a, b,
StringComparison.Ordinal)` only against 0; `Substring`; `IndexOf` of a char, or of a string with
`StringComparison.Ordinal`; `LastIndexOf(char)`; `Contains`; `StartsWith`/`EndsWith` of a char or
with `StringComparison.Ordinal`; `Replace` of chars and of strings; `Split` at one char or a
constant string; `string.Join`; a range, `s[a..b]` and `s[1..^1]`, as the substring the compiler makes of it, each part
evaluated once (#4112) - where a handler of the module names `ArgumentOutOfRangeException`, `ArgumentException` or
`IndexOutOfRangeException`, `Substring` and the ranges are a call of a private function that throws what .NET throws outside
the string (#4481), elsewhere the trap `IndexOutOfRange` of `StrSubstring`; `string.IsNullOrEmpty` and `IsNullOrWhiteSpace`, which ask for the empty text alone where no
`null` can arrive (caveat `cs-null-text`), and for `null` too where one can ([#4346](optional-values.md#c-strings-that-may-be-null)); `Trim`, `TrimStart`, `TrimEnd` (the `DotNet` set), or
by one character (#4077), a call of a private function of the module; `PadLeft`, `PadRight`; `new string(char, int)` and from a `char[]`; `ToCharArray`; `char.ToString`. A `switch`
on a string chooses its section by an index computed from `StrEquals` in source order, so that every
`break` and `continue` keeps its meaning; `foreach (char c in s)` is a loop over the code units.

Refused, each by name (`PLY1002`): the overloads that compare by culture - `IndexOf(string)`,
`LastIndexOf(string)`, `StartsWith(string)`, `EndsWith(string)`, `string.Compare(a, b)`, `CompareTo`
and every `StringComparison` but `Ordinal` - with the advice to pass `StringComparison.Ordinal`
(`"é".StartsWith("e")` is false in .NET and true with `Ordinal`); the value of `CompareOrdinal`
other than its sign, which .NET documents only by its sign; `Split` with a count, whose last part
keeps the rest of the string; case mapping (`ToUpper`, `ToLower`, the invariant forms), `Normalize`,
`string.Format`, `StringBuilder`, `null` of the type string, `new string[n]`. A number joined to text
and an interpolation with a number are [conversions between numbers and text](number-text.md). `PadLeft` with a
negative width throws in .NET; the translation returns the string, as ECMA-262 does.

## JavaScript frontend

`JavaScriptStringApi` is the table; every row has a test against what node printed. A variable,
parameter or result that only strings reach is `str`: `@param {string}`, a literal, a method of a
string, and for a parameter without JSDoc a method only strings have (`charCodeAt`, `substring`,
`trim`, `split`, …) or a `for…of` over it. String literals and templates with string holes; `length`;
`charCodeAt` (`NaN` outside, written out); `s[i]`, `at` and `codePointAt` (which trap outside, the
`js-oob-read` caveat); `charAt` (`""` outside); `+`, `+=`, `concat`; `===`, `!==`, `==`, `!=` and `<`, `<=`, `>`,
`>=` between two strings; `substring` and `slice` with their clamping and swapping spelled out with
`Min` and `Max`, and the `substr(start, length)` of Annex B (B.2.2.1): a negative start counts from the
end, the length is cut to `[0, what is left]`; `indexOf` and `lastIndexOf` with a clamped position; `includes`, `startsWith`,
`endsWith`; `replace` and `replaceAll` with a constant replacement, whose `$$` and `$&` are
expanded; `split` with a limit through `ToUint32`; `join` of an array of strings; `trim`,
`trimStart`, `trimEnd` (the `Ecma` set); `padStart`, `padEnd`; `repeat`; `String.fromCharCode`, and of
the elements of an Array, a list or a typed array `String.fromCharCode.apply(null, a)` (or
`undefined` as the receiver) and `String.fromCharCode(...a)` (#1400): each element through
`ToUint16` into a `u16[]` by a function of the module per type of the codes, then `StrFromCodeUnits`;
`codePointAt` (which traps outside); `for (const ch of s)` over the code points; a `switch` on a
string, the first of two equal labels winning; `toUpperCase` and `toLowerCase` (#2470) as Unicode's
default full case mapping (ECMA-262 §22.1.3.28, §22.1.3.30) from the tables of the Unicode Character
Database 16.0.0 - a mapping may grow the string (`"ß".toUpperCase()` is `"SS"`), a capital sigma lowers
to `ς` after a cased letter with none following, case-ignorable marks skipped, and a lone surrogate stays
as it is. The mapping is a set of functions of the module over two sorted tables, the same
`IrCaseMapping` builds for Python's `str.lower` and `upper`; no target's own case mapping is used,
because its Unicode version and its special casings differ. `replace` and `replaceAll` with a regular-expression
literal every match of which is one code unit of a class or a maximal run of them - a class or a
character, alone, in a group, with `{1}`, a lazy `+?` or a greedy `+` (#2473), the flag `i` included -
and a constant replacement whose only pattern is `$$`: a function of the module per pattern walks the
code units and replaces every match with `g` and the first without, so no backend needs a
regular-expression engine for it; `replaceAll` without `g` is refused, as node throws a `TypeError`. A pattern anchored at
one end is a walk from that end (#2854, #3524): `^` followed by characters and classes, each greedy with a count, as
`/^perk[-_]?/`, or one such atom followed by `$`, as `/=+$/`. Every atom whose count varies takes no code unit an atom after
it takes, so taking as many as it may is the match ECMA-262 finds; one that takes fewer than its count leaves the string as it is.
With `g`, `^` changes nothing, and an atom at `$` that may match nothing matches once more after a run it took:
`"a==".replace(/=*$/g, "x")` is `"axx"`. A pattern that would need to go back, `/^a*ab/`, stays refused. `split` by such a literal
without a limit is a function of the module per pattern as well, which collects the pieces between the matches,
an empty one before a match at the start and after one at the end, the whole string where nothing matches (#2743).
The flag `u` (#3768) is taken by all three where the set holds no code point above U+FFFF; `\p{L}` holds some and is refused
there. An operand that the translation reads twice - the
receiver and the position of `charAt`, the positions of `substring`, a needle `$&` repeats - is
evaluated once into a local where it has an effect, the receiver first where an argument has one, so
every effect happens once and in JavaScript's order (#2477).
`s.localeCompare(t)` without locales or options (#3007) is ICU's root collation on ASCII strings, which node
uses for a default locale that orders ASCII as root does (`de-DE` and `en-US` do). The weights are those
of CLDR 48's `common/uca/allkeys_CLDR.txt` (UCA 17.0.0, node 22's ICU 78), copied into a table of the
module (`PlyJsCollationWeights`): every ASCII code point has one collation element there, so the
primary weights over the whole string decide first, then the secondary, then the tertiary - lower case
before upper, `"a" < "A" < "b"` - and the control characters U+0000 to U+0008, U+000E to U+001F and
U+007F, all of whose weights are 0, count for nothing. Punctuation and digits sort before the letters in
the file's order (`_` before `-`, `$` last before `0`). The result is -1, 0 or 1, as V8 returns it. A
function of the module compares the weights level by level, as numbers and never as text, so every target
computes the same order, the byte strings of C++ included, and none uses its own collation; a comparator
of `sort` may call it. A code unit beyond U+007F raises a
`NotSupportedException` by name where JavaScript returns its order: the caveat `js-locale-compare`
announces it.

Refused, each by name (`PLY1102`): `localeCompare` with locales or options and the locale methods (`toLocaleUpperCase`,
`toLocaleLowerCase`), `normalize`, tagged templates (`String.raw`), regular expressions but the test of a
literal and the replace of one class ([below](#regular-expressions)), the patterns
`` $` ``, `$'` and `$n` and a replacement that is no constant, `replaceAll` with a needle that may be
empty (JavaScript inserts between every two code units), `String.fromCodePoint`, `new String`, and
a number given to a method that takes a string. A number joined to text is a [conversion between
numbers and text](number-text.md).

## C# backend

Every operation is a row of `CSharpCapabilities` (`CSharpStringRows`); a row may hold a condition
on the node, which chooses the form of a trim by its white-space set and of a split by its limit.
Every search and comparison is written with its ordinal member; a code unit is a `ushort` and is
cast to `char` where a member takes one. C#'s own `char` (`u16'Char`, ADR 0011) stays a `char`: a
code unit of a string is `s[i]`, `ToCharArray()` and `new string(char[])` are the framework's members,
and `char.ToString(c)` takes it as it is.

| IR | net2.0 · net3.5 | net4.6 · net4.8 · netstandard2.0 | netstandard2.1 and later |
| --- | --- | --- | --- |
| `StrConcat` | `string.Concat(a, b, …)` | same | same |
| `StrEquals`, `StrCompareOrdinal` | `string.Equals`, `string.CompareOrdinal(a, b) <op> 0` | same | same |
| `StrIndexOf` of a string | `IndexOf(n, from, StringComparison.Ordinal)` | same | same |
| `StrStartsWith`/`StrEndsWith` of a char | helper | helper | `StartsWith(char)`/`EndsWith(char)` |
| `StrContains` of a char | `IndexOf(c) >= 0` | same | `Contains(char)` |
| `StrSplit` at a char, no limit | `Split(new char[] { c })` | same | `Split(c)` |
| `StrTrim` of `DotNet` | helper with the table (Framework 2 and 3.5 trim another list) | `Trim()` | `Trim()` |
| `StrTrim` of `Ecma`, `StrReplaceFirst`, `StrPadStart`, `StrCodePointAt`, `StrLastIndexOf` of a string, `StrSplit` at a string or with a limit, `StrRepeat` of a string | helper | helper | helper |
| `StrNextCodePoint` | `(char.IsSurrogatePair(s, i) ? 2 : 1)` | same | same |

The helpers are C# 2 for .NET Framework 2.0, like every helper of the backend. Strings are always
joined with `string.Concat`, never with an interpolation, which every profile compiles to the same.

## JavaScript backend

A `str` is a JavaScript string and a `str[]` a plain `Array` at every level, with or without
`--typed-arrays`. Each row of `JavaScriptCapabilities.Standard` names what a level has.

| IR | es5 | es2015 · es2017 | es2020 | es2022 |
| --- | --- | --- | --- | --- |
| `StrConcat`, `StrEquals` | `a + b`, `a === b` | same | same | same |
| `StrCompareOrdinal` against 0 | `a < b` (ECMA-262 §7.2.13) | same | same | same |
| `StrStartsWith`, `StrEndsWith`, `StrContains` | helpers, `indexOf(n) !== -1` | `.startsWith`, `.endsWith`, `.includes` | same | same |
| `StrReplaceAll` | `s.split(n).join(r)`; a helper for a needle that may be empty | same | same | `.replaceAll(n, r)` for constants, `$` written `$$` |
| `StrReplaceFirst` | `.replace(n, r)` for a constant replacement, `$` written `$$`; a helper otherwise | same | same | same |
| `StrTrim` of `Ecma` | `.trim()` | same | same | same |
| `StrTrimStart`/`StrTrimEnd` of `Ecma` | helper | helper | `.trimStart()`/`.trimEnd()` | same |
| `StrTrim…` of `DotNet` | helper `$trimNet` with the table | same | same | same |
| `StrPadStart`/`StrPadEnd` | helper | `.padStart`/`.padEnd` from es2017 | same | same |
| `StrRepeat` | helper | helper around `.repeat` | same | same |
| `StrCodeUnitAt`, `StrSubstring`, `StrIndexOf` from a position | helpers that throw `RangeError("index out of range")` | same | same | same |
| `StrCodePointAt` | helper | helper around `.codePointAt` | same | same |

A helper checks what the IR traps on and JavaScript would clamp or answer with `NaN` or `undefined`.
String literals are written in ASCII with `\uXXXX` escapes in both backends, so an unpaired surrogate
survives the file.

## JVM backend

A `str` is a `java.lang.String`, a `u16[]` a `char[]` and a `str[]` a `String[]`. The bytecode is the same in
`jvm/8`, `jvm/17` and `jvm/21` but for `StrRepeat`, whose member `String` has from Java 11 on. A helper is a static
method of the module's class, written only where it is called.

| IR | JVM |
| --- | --- |
| `StrConcat`, `StrEquals`, `StrCompareOrdinal` | `concat`, `Objects.equals`, the sign of `compareTo` |
| `StrRepeat` | `repeat` for a constant count from 0 on; else helper `$strRepeat`, which checks the count first and on `jvm/8` fills a `StringBuilder` of the final length |
| `StrFromCodeUnit`, `StrFromCodeUnits`, `StrToCodeUnits` | `String.valueOf` of the `char`, of the array or of its range, `toCharArray` |
| `StrPadStart`, `StrPadEnd` | helper `$strPad`, a `StringBuilder` of the final length |
| `StrCodePointAt`, `StrNextCodePoint` | `codePointAt`, `Character.charCount` of it |
| `StrTrim`, `StrTrimStart`, `StrTrimEnd` | helper `$strTrim` with the table of the set; `trim` and `strip` of Java have others |
| `StrSplit` | helper `$strSplit`; `split` of Java takes a regular expression |

A negative count is an `ArithmeticException`, an index or a range outside an `IndexOutOfBoundsException`.

## Go backend

A `str` is a Go `string` in UTF-8, which has no form for half of a surrogate pair: an operation whose operand or
result would be one panics with `half of a surrogate pair`. Every operation has a form ([Go backend](../architecture/GO-BACKEND.md)):
`strings` where it answers the same question, a helper where a position, a width or a trap counts code units.

## C++ backend

The strings of a module are all `std::string`, with a code unit in each byte, or all `std::u16string` (#4078). They
are `std::string` where every unit that gets into one is proven to be at most U+00FF: the constants are, and so are, by
the ranges of the integers, the units a string is made of, repeated, searched, replaced or split by. What is read from a
string or from an array of units counts as a byte as long as nothing wider is put into one. A module without that proof
has `std::u16string`; no unit is cut. An exported function that takes a `std::string` takes a unit per byte.

A constant with a unit above U+00FF that the module only carries, such as the icon of an algorithm, is UTF-8 in a
`std::string` and makes no module wide. Carried is a text that is stored, passed on, joined to others, tested for being
empty, compared with an ASCII constant or written out. A text whose length, units, order or parts are asked for, that is
a key, that an exported function returns or that holds half of a surrogate pair is not carried.

- Literals of the wide form are `u"…"`: a character above U+00FF as `\uXXXX` or `\UXXXXXXXX`, half of a surrogate pair as
  its number, `\xD800`.
- The operations are the same helpers in both forms; trimming is given the units of its white-space set.
- `what()` of an exception is UTF-8 in the wide form. Half of a surrogate pair keeps three bytes there, so that the
  message is read back unit by unit; standard output and a text for an ANSI parameter get U+FFFD for it.
- Text of a module with `std::string` is written as its bytes.
- `StrCodePointAt` is `ply_code_point_at` and `StrNextCodePoint` is `ply_code_point_units` in the wide form (#5011). A
  `std::string` holds no half of a surrogate pair: its code point is the unit and its width 1. A loop over its code points is
  `for (std::int32_t i = 0; i < …; ++i)` where nothing else names the position behind its step.

## Interpretations

- A trap is the exception each backend already throws (`IndexOutOfRangeException`,
  `ArgumentOutOfRangeException` from a member, `OverflowException` from a helper; `RangeError`) until
  the traps are mapped; the differential tests compare a trap as a trap.
- `StrLastIndexOf` takes the last start at or before its position, as ECMA-262 does; .NET's
  `LastIndexOf(string, int)` counts from the end of the match, so only `LastIndexOf(char)` and
  `LastIndexOf(string, StringComparison.Ordinal)` of C# import, and a helper writes the string form.
- `Split(char[], int)` of C# keeps the rest of the string in its last part, which no operation does:
  it is refused rather than given ECMA-262's limit.
- The C# backend writes no interpolated string and the JavaScript backend no template literal; both
  forms mean the same as the concatenation they write.

## Regular expressions

`/pattern/flags.test(s)` of a regular-expression literal (#1399) is the operation `RegexTest(subject,
pattern, flags) → bool`, whose pattern and flags are string constants as ECMAScript writes them; the
subject is `s` as `test` converts it to text (a number by `Number::toString`, `null` as `"null"`).
`RegexOperations` holds the subset and the one conversion of a pattern to .NET's syntax that the
interpreter and the C# backend share; it writes every set of characters out, so that nothing depends
on what .NET's classes, anchors or case folding mean:

| ECMAScript | .NET | why |
| --- | --- | --- |
| `$` | `\z` | .NET's `$` also matches before a final `\n` |
| `.` | every code unit but `\n`, `\r`, U+2028 and U+2029 | .NET's `.` leaves out `\n` only |
| `\s`, `\S` | ECMAScript's `WhiteSpace` and `LineTerminator`, U+FEFF among them | .NET's are Unicode's, with U+0085 and without U+FEFF |
| `\d`, `\w` | `[0-9]`, `[0-9A-Z_a-z]` | .NET's are Unicode's |
| a letter under `i` | both ASCII cases, `[Kk]` | `RegexOptions.IgnoreCase` would also match the Kelvin sign U+212A |

Every pattern is compiled with `RegexOptions.CultureInvariant`. The subset: literal characters, the
escapes `\d \w \s \D \W \S \t \n \v \f \r \0 \xHH \uHHHH \cX` and those of any character that is no
letter or digit, classes with ranges and negation (`[]` and `[^]` too), `.`, `^`, `$`,
`* + ? {n} {n,} {n,m}` greedy and lazy, `( )`, `(?: )`, `|`, and the flag `i` where the pattern's own
characters are ASCII. Refused by name (`PLY1102` 'a regular expression with …'): the flags `g` and
`y` (their `lastIndex` is state), `m`, `s`, `v`, `d`; backreferences, octal escapes, lookahead,
lookbehind, named groups, `\b`, `\B`, `\k`, `\p` and `\P` without `u`, a `{` that starts no quantifier, and `i` with a
character outside ASCII. Any other use of a regular expression - `exec`, `match`, `replace`,
`split`, a literal held in a variable - stays refused.

The flag `u` (#3768), not together with `i`, makes every set one of code points, and adds `\u{H…}`, a
pair of surrogates (written or as `\uHHHH\uHHHH`) as the one code point it encodes, and the property
escape `\p{L}` - also `\p{Letter}`, `\p{gc=L}`, `\p{General_Category=Letter}` and their mixes - of
General_Category Letter (Lu, Ll, Lt, Lm, Lo). Its ranges are those of the Unicode Character Database
16.0.0, the version of the case mappings, which `Polypiler.Core.Frontends.Python/Syntax/Unicode/generate.py`
writes to `Polypiler.Core.IR/String/Unicode/categories.txt.gz`; node 22.23 carries Unicode 17.0, which
adds 4644 letters. A set is then written as code units: its part below U+10000 one class, each code
point above it the pair of its surrogates, consecutive high surrogates with the same low ones in one
pair, `/[\u{10000}-\u{10BFF}]/u` as `(?:[\uD800-\uD802][\uDC00-\uDFFF])`. So every backend that writes
the subset of code units writes `u` unchanged: no such set takes half of a pair, and none starts a
match inside one. A set that takes a lone surrogate - `.`, `\D`, `\W`, `\S`, `\P{L}`, a negated class,
`\uD800` - is refused under `u` ('the flag u and a set that takes a lone surrogate'), since a pattern
of code units cannot tell it from half of a pair; so are every other property escape and `\u{…}` of
no code point. The JavaScript backend writes the literal back from ECMAScript 2018, which has the
property escapes, and below it the pattern of code units without the flag (`RegexOperations.ToEcmaScript`).

The C# backend writes a `private static readonly Regex` field per pattern and flags, named
`Pattern1`, `Pattern2`, … where no member or variable has the name, and the test as
`PatternN.IsMatch(s)`; `System.Text.RegularExpressions` is in every profile from .NET Framework 2.0
on. The JavaScript backend writes the literal back, a `/` outside a class escaped, every code unit
outside printable ASCII as its `\u` escape and the empty pattern as `(?:)`. The Python backend writes a
module-level `_PATTERN_1 = re.compile(…)` per distinct pattern and flags using
`RegexOperations.ToPython` (`\Z` for `$`, `(?!)` for the empty class, `\xHH` for non-word ASCII, and
the expanded sets) and tests with `_PATTERN_N.search(s) is not None`. The Rust backend compiles each
distinct pattern and flags into static Thompson NFA bytecode and UTF-16 range tables (`PLY_REGEX_OPS_N`,
`PLY_REGEX_RANGES_N`) executed by the dependency-free helper `ply_regex_test`, refusing oversized
repetitions that exceed the instruction cap by name (`PLY1550`). The JVM backend walks the same
program over the UTF-16 code units in the helper `$regexTest`, its instructions and ranges string constants
of the class: `java.util.regex` matches code points, so `^[^]$` would match a surrogate pair there. A pattern
of more than 4096 states, or whose ranges fill more than one constant, is refused (`PLY3152`). The Go
backend writes `var plyPattern = regexp.MustCompile(…)` per pattern and flags and tests with `MatchString`;
since `regexp` matches code points, a pattern that can match half of a surrogate pair tests `plySplitPairs(s)`, which
has a character for each code unit, and one `regexp` would not compile is refused (`PLY2151`,
[Go backend](../architecture/GO-BACKEND.md#regular-expressions)).
The C++ backend (#3207) writes a pattern that is a run of one class as a loop over the text:
`ply_all_units(s, n, ply_unitsN)`, which is `std::all_of`, for `^c*$`, `^c+$` and `^c{n,}$`, and
`ply_any_unit(s, ply_unitsN)`, which is `std::any_of`, for `c` and `c+`, with one `constexpr` predicate per class.
Any other pattern is its program in `constexpr` tables, `ply_regexN` and `ply_regexN_units`, walked by
`ply_regex_test` without heap and without backtracking. A pattern of more than 4096 instructions is refused
(`PLY1452`). A `std::string` holds one code unit per byte there, so a class is a set of 256 bits; for a `std::u16string` it is the
ranges of its units.
The VBScript backend (#3379) makes one `RegExp` of the script engine per pattern and flags,
`Set ply_rx1 = ply_regex("…")`, from .NET's form of the pattern with `$` for `\z`, and tests with `ply_rx1.Test(s)`.

### A pattern made when the program runs

`RegexExec(subject, pattern, start) → i32[]` (#1895) finds the first match of a pattern that a program
makes when it runs, from `start` on. It gives the start and the length of the match and of each group
in pairs, -1 and 0 for a group that took part in no match, and an empty array where nothing matches
or `start` lies outside the subject. Its pattern is in a canonical form, which a frontend writes and
which .NET and ECMAScript read the same way:
- Every character is a `\uHHHH` escape, and every set of characters an explicit class of such escapes.
  There are no shorthand classes and no flags.
- Groups are `( )`, `(?: )`, `(?= )`, `(?! )`, `(?<= )` and `(?<! )`, with `|` and the quantifiers
  `* + ? {n} {n,} {n,m}`, greedy and lazy.
- `^` is the start of the subject. A backreference is `\1` to `\9`.
- A backreference to a group without a match matches the empty string, as in ECMAScript;
  `RegexRuntime.ToDotNet` writes `\1` as `(?(1)\1|)` for .NET.
- A group inside a repetition keeps its capture of an earlier repetition where a later one has none,
  as .NET does and as Microsoft's VBScript does: `(?:(a)|b)+` on `ab` gives `a` for group 1, where
  ECMAScript's `RepeatMatcher` (§22.2.2.3.1) forgets it.

The interpreter runs the result with `Regex` (culture-invariant, cached by pattern), and the C# backend
through a helper of its own that does the same, from .NET Framework 2.0 on. The JavaScript backend
calls the helper `$regexExec`, which reads the indices of the groups through the flag `d` of
ECMAScript 2022 and names the global `RegExp`, which a class of the module may shadow; the capability
table refuses the operation on an older profile. Since ECMAScript forgets a group inside a repetition,
the helper throws where a match leaves such a group without a capture, rather than give a result the
canonical form does not. The Go backend calls a helper that matches the canonical form itself (#4557,
[Go backend](../architecture/GO-BACKEND.md#regular-expressions)). The other backends refuse the operation.
