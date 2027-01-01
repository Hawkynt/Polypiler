# Optional values

Values that may be absent: C#'s `int?`, `??`, `?.` and `??=`, and JavaScript's `null` and
`undefined`. The IR has one optional type and one absent value with explicit operations; it states
no lifting rule, so C#'s lifted `null + 1` (`null`) and JavaScript's coerced `null + 1` (`1`) are both
written out by their frontend and neither direction changes a result. A reference - an object or an
array - is absent as `null`, which the IR had before.
Related: [repository README](../../README.md) · [classes](classes.md) · [value records](records.md) ·
[IR and analysis](../architecture/IR.md).

## The model

- **Type.** `IrType.Optional(T)`, written `T?`, holds a value of `T` or none. `T` is a truth value,
  a number or a struct (`IsOptionalValue`), or a reference of any kind (`IsOptionalReference`,
  #1756): a map, a list, an array, an object, a string or a function value. A map has no `null`, so
  its optional is the only way to say "a map or nothing". Some of a reference is the reference
  itself and never a copy, so aliasing is kept. An optional of an optional, of `void` or of a
  variant is refused with "an optional of the type T", because the variant's `undef` already holds
  none. A reference may also be `null` (`IrNull`, `IrIsNull`). A string is such a reference (#1370): every operation of strings but
  equality traps with `IrTrap.NullReference` on `null`, and equality is null-safe, as `string.Equals`
  and `===` are. An optional value may be a field of a class that is no record (#1386); it is no field
  of a struct or a record and no element of an array, a map or a set yet, and a new object holds none
  in it before its constructor runs. A [list](collections.md) holds optional numbers (`list<u8?>`,
  #2676): the JavaScript frontend makes one of an Array that `null` and integers reach, and of doubles
  (`list<f64?>`) where only `null` reaches, or where a store into an Array made empty, at an index no
  counter steps (a table filled through a permutation), may leave holes past the length, which read
  undefined (#2732); C#, Python and Perl write it, Rust refuses it by name. Any other store no proof
  keeps at or inside the length is checked: it throws a RangeError, 'store past the end leaves a
  hole', past the length, and the elements stay numbers.
- **Missing values (#2029).** An optional type holds a set of missing values, `IrType.Missing`:
  `Null`, JavaScript's `Undefined`, Visual Basic's `Empty`. `IrType.Optional(T)` is the set of `Null`
  alone, the optional every frontend makes, written `T?`; `IrType.Optional(T, set)` of another set is
  another type, written `f64?{null|undefined}`. `IrNone` says which missing value it is (the first of
  the set unless it names one), `IrSome(v, set)` names the set of its type, and `IrIsNone` tests for
  any missing value or, with `Missing`, for some of them. The module format writes a set only where it
  is not `Null` alone. A variable or a global declared without a value starts as the first missing
  value of its set. The VBScript and Visual Basic frontends type a `Variant` local that holds one type
  or a missing value as the optional of that type and its missing values (`i16?{empty}`,
  `f64?{empty|null}`), and the generic de-dynamicization does the same for a dynamic local; a local
  taken by reference (`ByRef`, `For`, `ReDim`, `For Each`) stays a variant. The backends write a set
  as [below](#optionals-of-several-missing-values).
- **Operations.** `IrNone(T?)`, `IrSome(v)`, `IrIsNone(x)`, `IrUnwrap(x)` - which traps with
  `IrTrap.MissingValue` when `x` holds none - and `IrCoalesce(x, fallback)`, which evaluates `x` once
  and the fallback only when `x` holds none; the fallback is of `T` (the result is a `T`) or of `T?`.
  `IrUnwrap` carries `IsTested` where the frontend has tested the value first, the operand of a
  lifted operation: the meaning is the same, a backend may leave the test out.
- **Single evaluation.** `IrBind(local, value)` is an assignment as an expression: the frontend
  evaluates an operand it reads twice - the receiver of `?.`, an operand of a lifted operator - once
  into a temporary declared at the start of the function, and reads the temporary after it.
- **Boundary.** None crosses as `null` in both directions of the interpreter. An exported function
  carries `IrFunction.Absent`: how JavaScript spells its absent result, `Null` or `Undefined`.

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrNone(T)` | no value, one of the missing values of `T` | `T` is optional and holds that missing value |
| `IrSome(v)` | the value as an optional one | `v` is a truth value, a number, a `bigint` (#2850), a struct or a reference |
| `IrIsNone(x)` | whether `x` holds none, or one of the missing values it names | `x` is optional and holds those missing values |
| `IrUnwrap(x)` | the value, a `MissingValue` trap for none | `x` is optional |
| `IrCoalesce(x, f)` | `x`'s value, or `f` for none | `x` is optional, `f` of its type or of the type it holds |
| `IrIsNull(r)` | whether a reference is `null` | `r` is an object, an array, a list (#1403), a string or a function value |
| `IrNull(T)` | `null` | `T` is a class of the module, an array, a list (#1403) or a string |
| `IrBind(l, v)` | `l = v` as a value | `l` in scope, not the receiver, `v` of its type |

## C# frontend

| Construct | IR | Status |
| --- | --- | --- |
| `T?`, `Nullable<T>` of the scalar types; `null`, `default` | `T?`, `IrNone` | supported |
| a struct that may be missing, `P?`, in a variable, a parameter, a result or a field of a class or a record; in a field of a struct refused with `PLY1002` (#4231) | `T?` over the struct | supported |
| `HasValue`, `Value`, `GetValueOrDefault()`, `GetValueOrDefault(d)`, `(T)x`, `(T?)v`, `int?` to `long?` | `IrIsNone`, `IrUnwrap`, `IrCoalesce`, `IrSome`, a conversion where it holds a value | supported |
| `a ?? b`, `x ??= v` as a statement and as the value of a variable | `IrCoalesce`; an `if` on `IrIsNone`; `IrCoalesce` with `IrBind` | supported |
| `a?.Length`, `a?[i]`, `o?.f` on arrays and objects | `IrConditional(IrIsNull(IrBind(t, a)), none, member of t)` | supported |
| `+ - * / % & \| ^ << >> >>> - ~ !` on nullable values | none if an operand is none, else the operator on the values | supported |
| `== !=` on nullable values, `x == null`, `x is null`, `x is not null` | two nones are equal, none and a value are not | supported |
| `< > <= >=` on nullable values | false if an operand is none | supported |
| `string?`, `int[]?`, the null-forgiving `!` | the type itself; no operation | supported (carried, not checked) |
| `x is { } v`, `x is int v` with the type the value holds (#4524) | `IrIsNone` on the value, which `v` names | supported |
| type patterns with another type, `&`/`\|` of `bool?` (three-valued), `++`/`--` of a nullable value, `?.` of anything but a length, an element or a field | - | `PLY1002` naming it |

### C# strings that may be null

A `null` or `default` of the type string, a `?.` that gives a string and a string field or automatic property of a
class that starts as `null` are where one comes from (#4346). The frontend follows the strings of all files before it
lowers a body: an assignment, an argument, a `return` or an initializer leads a `null` on to a field, a property, a
variable, a parameter or the result of a method. What a virtual or interface member, a function value or a `ref`
variable gives may be `null` as soon as one of them is given a `null`. Files without such an origin are not followed.

| Construct | PolyIR | Support |
| --- | --- | --- |
| `null`, `default`, `default(string)`; a parameter with the default `null` | `IrNull(str)` | supported |
| `s == null`, `s is null` and their opposites, `ThrowIfNull(s)`; `s ?? t`, `s ??= t`, `s?.Length`, `o?.Name` | as of an array or an object | supported |
| `+`, `+=`, interpolation, `string.Concat`, `string.Join` of separate strings, with an `s` that may be `null` | `s ?? ""`, as .NET joins `null` as nothing; `s` alone where no `null` arrives | supported |
| `string.IsNullOrEmpty(s)`, `IsNullOrWhiteSpace(s)` of such an `s` | `IrIsNull(s) \|\|` the test for the empty text, without the caveat `cs-null-text` | supported |
| `s.Length`, `s[i]` and the other members of an `s` that is `null` | the operation, which traps with `IrTrap.NullReference` as .NET throws | supported |
| such a string in an array, a collection, a tuple or a value of a type parameter, returned by an `async` method or an iterator, `s.Equals(t)` of one, or as an argument of any other method of .NET, most of which throw for it | - | `PLY1002`: "a string that may be null in …", "… as the argument value of string.StartsWith" |

Both operands of a lifted operator are evaluated first, left before right, as ECMA-334 §12.4.8
says; the test for none follows. `double? n = NaN; n == n` is `false`, as .NET computes it.

## JavaScript frontend

| Construct | IR | Status |
| --- | --- | --- |
| `null`, `undefined`, `void 0` joined with a number, a truth value or a `BigInt` | `T?` (a number `undefined` reaches is a double) | supported |
| a `BigInt` that may be absent, read where `x === null`, `x == null` or an early `if (x === null) return` proved it present (#2850); a strict test of the absent value that never reaches `x`, and any test of a variable a closure assigns, proves nothing | `bigint?`, unwrapped where proven present; `x === null` is a truth value, as it is of a number | supported |
| the same where both `null` and `undefined` reach (#2029) | `T?{null\|undefined}`, which says which one it holds: `===`, `typeof`, `String`, ToNumber and a variant tell them apart | supported |
| the same joined with an array or an object | `null` | supported |
| `return;`, the end of a function that returns a value elsewhere, a missing argument | `undefined` | supported |
| `x == null`, `x != null` | `IrIsNone` / `IrIsNull` - both absent values | supported |
| `x === null`, `x === undefined` | `IrIsNone`, of that one missing value where both reach `x`; false where it never reaches `x` | supported |
| `x === null \|\| x === undefined`, `x !== null && x !== undefined` of one name (#2876); of a member, which a getter may read twice, no | `x == null`, `x != null`: they take both absent values alike, so a place both reach is not refused | supported |
| `a ?? b`, `a?.length`, `o?.f`, `x ??= v` | `IrCoalesce`, the conditional of `IrIsNull`, an `if` | supported |
| `+`, `-`, `<`, a condition, an index … of a value that may be absent | ToNumber written out: `null` is 0, `undefined` a NaN, through `IrCoalesce` | supported |
| a place both absent values and values of two kinds reach (#1989) | `variant`: `null` and `undefined` are tags of their own; `typeof`, `===`, `==` through JavaScript's semantics table | supported |
| arithmetic on a `BigInt` that may still be absent beside a present one: `x + 1n` with no test, or behind a test the code assigns `null` after (#2850) | `IrUnwrap`, which traps exactly where node throws its TypeError; the count of a shift too | supported |
| `x < 1n`, a condition, of a `BigInt` that may be `null` (#2850) | `null` is 0n and false; a comparison of one that may be `undefined`, a NaN to it, is `PLY1102`, a condition is supported | supported |
| a `BigInt` both `null` and `undefined` reach (#2850) | `bigint?{null\|undefined}`; JavaScript writes it, C#, Python, Rust, C++ and Go refuse it by name (`PLY0103`), as no struct holds a `bigint` yet | import, JavaScript |
| arithmetic on two `BigInt`s that may both be absent, a unary operator on one (#2850) | - | `PLY1102`: node makes the Number 0 of `null * null` and -1 of `~null` |
| `x.toString()` or `x.toString(r)` of a number or a `BigInt` that may be absent (#2996) | `IrUnwrap` of the receiver, which traps exactly where node throws its TypeError for a method of `null` | supported |
| `!x` or `if (x)` of a `BigInt` that may be null (#2996) | false where it is `null` or `0n` | supported |
| a field of `this` read behind `if (!this.f) throw`, `if (this.f === null) return`, an `\|\|` of such tests, or inside `if (this.f && ...)`, with nothing between that may write it (#2995) | `IrUnwrap` marked tested: the value | supported |
| the same read with a store of the key, or a call, `new`, field initializer, getter, setter, generator, callback or `await` that may reach one, between or in the test itself (#2995) | the field as it is | as without the test |
| a string that `null` reaches (#1370): a field set to `null` and later to a string | `str` that holds `null`; `!s` tests `null` and `""`, `s + 'x'` writes `null`, `s \|\| 'x'` is a string | supported |
| `null` stored where JSDoc states an array without `null` (#1403): `/** @type {uint8[]} */ let r = null`, a field `this.d = null` later given a list | the array or list that may be `null`: the values, not the JSDoc, decide; `!r` and `r === null` test it, `r.length` of `null` traps with `IrTrap.NullReference`, as node throws a TypeError; a list no absent value reaches stays never `null` | supported |
| `null` passed where JSDoc states an array parameter without `null` (#2396): `/** @param {uint8[]} output */ f(output)` called `f(null)`, as `panama.js` says "null if no output needed" | a parameter of the array or list that may be `null`, whatever the order of the calls; `if (output)` tests it | supported |
| `x === undefined`, `x !== undefined` of an array, `x === null` of one only ever undefined (#2389) | `false`, `true`: an array is `null` where it is absent - JSDoc's `T[]` admits `null`, a test vector's `input: null` is no input left out - so it is undefined only where the program shows it | supported |
| a function or getter whose every `return` is `null`, `@returns {uint8[]\|null}` (#2389) | a result of the stated reference type | supported; without a stated reference type `PLY1102` |
| `typeof x` of a value of a known kind (#1372) | the constant; of a value an absent value reaches, a test of absence | supported |
| an `if` on `typeof x === 'k'` (`==`, `!==`, `!=`, under `!`) that the type of `x` decides (#2875) | the branch never taken is not lowered (#2373), and what it assigns, stores or pushes says nothing of the types | supported |
| an `if` on the truth of an array, object, Map or Set, or on `typeof x.length === 'number'` of an array or a string, alone or in `&&` and `\|\|` of such tests, that the inferred type of `x` decides (#2912) | the branch never taken is not lowered, and what it pushes says nothing of the types; a caller of the file that passes `null` or another kind keeps the branch, also for a parameter JSDoc states as a typed array (#4004) | supported |
| a string that `undefined` alone reaches besides its strings - a function that returns one or `undefined`, a property a test vector leaves out (#2505) | `string` that may be null, whose null the types read as `undefined`: written as `undefined`, `typeof` `'undefined'`, `=== undefined` and `== null` true, `=== null` false | supported |
| a parameter JSDoc states, of a function the file alone calls, that an argument may pass `null` or `undefined` (#2505) | the stated type with the absent value besides, as for a missing argument (#2407) | supported |
| the undefined of a string from a collection (`pop`, `Map.get`, `find`), `obj?.[key]`, `f?.()`, an object literal that may be absent | - | `PLY1102` naming it |
| a string both absent values reach (#2029) | `variant`: a reference has one `null`, the variant a tag for each | supported |
| `a ?? b` of a variant | `b` where its tag is `null` or `undefined` | supported |
| a `const` of `a && b` or `a \|\| b` read only as a condition - `const useHmac = salt && salt.length > 0; if (useHmac)` (#2930) | `bool`, the truth of its value, which an array or `null` beside a boolean has no other place for | supported; a `let` and a const whose value is read keep the value |

A parameter the function compares with `null` or `undefined` is one a caller may pass them as. A
test proves a variable present in its branch, its `else`, and behind `&&` and `||`, unless the
branch assigns it; a strict test of a variable both reach proves nothing, as the other one may be there. The absent result of an exported function is spelled `undefined` where nothing
but `undefined` reaches it (`if (n > 0) return n;`), `null` otherwise.

## C# backend

| IR | net2.0, net3.5 (C# 2, 3) | net4.6 (C# 6) | net4.8, netstandard2.0 (C# 7.3) | netstandard2.1 … net10.0 (C# 8+) |
| --- | --- | --- | --- | --- |
| `T?`, none, a value, `IsNone`, `Unwrap`, `??` | `int?`, `null` (`(int?)null` in a branch), `x == null`, `x.Value`, `??` | same | same | same |
| `?.` of a variable's length, element or field | `(a == null) ? (int?)null : (int?)a.Length` | `a?.Length` | same | same |
| `if (x == null) x = v;` | as it stands | same | same | `x ??= v;` |
| `IrBind` | `(t = v)` | same | same | same |
| `MissingValue` | `.Value` throws `InvalidOperationException` "Nullable object must have a value." | same | same | same |
| reference annotations | none | none | none | none (the IR carries none) |

Rows: `null-conditional operator` (C# 6), `null-coalescing assignment` (C# 8), `nullable reference
types` (C# 8, recorded only). A lifted operation is written as the IR spells it out, which every
profile compiles.

## JavaScript backend

| IR | es5 | es2015, es2017 | es2020 | es2022 |
| --- | --- | --- | --- | --- |
| none, a value | `null`, the value | same | same | same |
| `IsNone`, `IsNull` | `x == null` | same | same | same |
| `??` | `x != null ? x : y`, `($c = f()) != null ? $c : y` - never `\|\|` | same | `x ?? y` | same |
| `?.` coalesced at once | `(a == null) ? null : a.length` | same | `a?.length ?? y` | same |
| `if (x == null) x = v;` | as it stands | same | same | `x ??= v;` |
| lifted `a + 1` | `(a == null) ? null : ((a + 1) \| 0)` | same | same | same |
| lifted `a < 1` | `(a == null) ? false : (a < 1)` | same | same | same |
| `Unwrap` of none | `$unwrap(x)`, a `RangeError` "missing value" | same | same | same |
| an exported result spelled `undefined` | `void 0` for none, `$undef(x)` for a value that may be none | same | same | same |

Rows: `??` (2020, `!= null ?`), `?.` (2020, `== null ?`), `??=` (2021, `!= null ?`). The printer never
mixes `??` with `&&` or `||` without parentheses (ECMA-262 §13.13).

## Optionals of several missing values

How each backend writes an optional whose set is more than `Null` alone (#2029).

| Backend | Form |
| --- | --- |
| JavaScript | natively: `null`, `undefined` (`void 0`) and `$empty`, a frozen object of the module that stands for `Empty`. A test for any missing value is `x == null \|\| x === $empty`, for one of them `x === null`, `x === void 0` or `x === $empty`; a variable declared without a value starts as the first missing value of its set |
| C#, Python, Rust, C++, Go (#4516) | the struct `Missing_<T>` (`Missing_<T>_<set>` for a set other than all three) of two fields, `missing` - the `IrMissing` value it holds, 0 where it holds a value - and `value`, the value or the default of `T`. The struct is equatable: two are equal where both hold the same missing value or equal values. A test is `(missing & set) != 0`; unwrap and `??` read the value through an optional of `Null` alone and trap as before. A global of such a type becomes two globals, `<name>Missing` and `<name>Value`. A public function keeps the optional of `null` alone at its boundary, as a caller of the target has it: `null` in is the first missing value of the set, any missing value out is `null`; the function behind it is private, `<name>Sets`. `IrMissingSets.ToStructs` lowers the module in each backend's `Legalize` |
| every other | a variant (`IrMissingSets.ToVariants`): `Empty`, `Null` and `undefined` are tags of their own, none is the variant of its missing value, some the variant of the value, a test for none a test of the tag, unwrap the payload of the value's tag and `??` the fallback where the tag is a missing one. Visual Basic writes every optional but one of `Null` alone over a string, an array or an object this way, and VBScript every optional but one of `Null` alone, as the `Variant` it was. A set whose value has no tag of the variant, such as a struct, is refused before anything is written: `PLY0103` names the type and the backend |

The IR holds no optional as an element or a key of a collection, so a set never keys a map. A field
of a class of such a type is not lowered yet, and is refused with `PLY0103` by every backend.

## Optional references by backend

How each backend writes an optional of a reference (#1756). Some never copies the reference.

| Backend | Type | none | some `x` | is none | unwrap |
| --- | --- | --- | --- | --- | --- |
| C# | `T` | `null` | `x` | `x == null` | `x` |
| C++, a list, an array, a map or a set | `std::shared_ptr<T>` | `nullptr` | `x`, which is a `std::shared_ptr<T>` too | `x == nullptr` | `*x`, `ply_unwrap(x)` throws `std::logic_error` "missing value" |
| C++, a string, a function value or an object | `std::optional<T>` | `std::optional<T>{}` | `std::optional<T>(x)` | `!x.has_value()` | `*x`, `ply_unwrap(x)` |
| Go, an array or a function value | `[]T`, `func(…) T` | `nil` | `x` | `x == nil` | `x`; untested, a panic `missing value` for `nil` |
| Go, a number, a truth value or a struct (#4209) | `*int32`, `*P` | `nil` | `new(x)`, `&P{X: 1}` of a struct made there | `x == nil` | `*x`, a field `x.X`; untested, a panic `missing value` for `nil` |
| Go, a `bigint` (#4228) | `*big.Int` | `nil` | `x` | `x == nil` | `x`; untested, a panic `missing value` for `nil` |
| Go, a string | `*string` | `nil` | `new(x)`, up to go1.25 `&[]string{x}[0]` | `x == nil` | `*x`; untested, a panic `missing value` for `nil` |
| Kotlin, an array or a string | `IntArray?`, `String?` | `null` | `x` | `x == null` | `x!!`; untested, `x ?: throw IllegalStateException("missing value")` |
| Rust, a list | `Option<Rc<RefCell<Vec<T>>>>` | `None` | `Some(x)`, the `Rc` cloned | `x.is_none()` | the `Rc` cloned, `MissingValue` for `None` |
| Rust, an array, a string or a function value | the nullable reference, `Option<…>` | `None` | `x` | `x.is_none()` | `x` |
| Visual Basic .NET, an array, a string or an object | `T` | `Nothing` | `x` | `x Is Nothing` | `x`; `??` is `If(x, fallback)` |
| Visual Basic 6 / VBA, a string or an array | `Variant` | `Empty` | `x` | `IsEmpty(x)` | `x` |
| VBScript, an object, a collection or a function value | a `Set` reference | `Nothing` | `x` | `x Is Nothing` | `x`; untested, `ply_unwrap_o` traps for `Nothing` |
| VBScript, a string or an array | a value | `Null` | `x` | `IsNull(x)` | `x`; untested, `ply_unwrap` traps for `Null` |
| JavaScript | the reference | `null` | `x` | `x == null` | `x`; untested, `$unwrap` |
| Perl | the reference | `undef` | `x` | `!defined(x)` | `x` |
| MSIL | the reference type | `ldnull` | `x` | `x == null` | `x`; untested, `InvalidOperationException` for `null` |
| JVM | the reference type | `aconst_null` | `x` | `x == null` | `x`; untested, `IllegalStateException` for `null` |
| Batch | the handle | the none token | the handle | a test for the token | the handle; untested, the `MissingValue` trap |

**C++.** The backend decides for each list, array, map and set which of two forms C++ holds it in
(#3206, #3209). It is a value, `std::vector<T>`, `PlyMap` or `PlySet`, where nobody can tell a value from
a reference: it is never `null`, and nothing writes to it while a second name for it exists. A parameter
of that form is passed by `const&`, or by `&` where the function writes to it. Anywhere else it is a
`std::shared_ptr` to the container:

- where it may be `null`: it is given `null`, a constructor leaves the field unset, or a function a
  caller outside the module can reach tests its parameter for `null`;
- where an optional holds it, or two references are compared;
- where it has two names and is written through one of them;
- where a field, a global, an element or a variable a closure captures is passed to a function and can be
  given another container, or the function may let go the object that holds it.

Places a container flows between have one form, and so have an overriding method and the one it
overrides. Reading an element or the length of `null` throws `std::runtime_error` "null reference".

A string is a `std::optional<std::string>` where it may be `null`, and a `std::string` elsewhere. A
string and a function value cannot be changed, and an object or an array that is shared is a
`std::shared_ptr`, so a copy of theirs cannot be told apart from the reference. A parameter that is one of
them is a `const std::string&`, a `const std::shared_ptr<T>&` or a `const std::function<F>&` (#3578), so that
a call counts no references and copies no closure. It is a value of its own where the function gives it
another one, and where the function is called with a field, a global, an element or a captured variable it
may replace, or with a part of an object or a list it may let go (#3226): the module gives a place on the
way to the argument another value, and the function writes it, or something it runs does. An operation of a list, a map or a set
writes the elements of containers with its element type, and a virtual call what every method of its slot writes (#3751).

A method runs on the object its place held at the call. Where the method may give that place another object,
by the same rule, the call holds the object in a `std::shared_ptr` of its own until the method returns:
`ply_nonnull(std::shared_ptr<Tree>(this->tree))->drop(…)`. A function value called through a place the module
gives another value is held alike, as it may do anything (#3297).

A reference is tested once (#3471). Behind a test for `null`, behind a use that threw if it was, and behind an
assignment of something new, the place - a variable, a field of the object a variable holds, or a global - is
written `p->m` or `*p`, without `ply_nonnull` or `ply_deref`:

```cpp
ply_nonnull(cell)->value = 1;
return cell->value;
```

It is tested again behind an assignment, behind a store into that field of any object, and behind a call whose
effect summary names the field or the global. A loop starts without what its passes write. C++ leaves the
order of operands open, so both sides of `a->x + a->y` are tested; the next statement is not. A variable that a
closure shares and something assigns is tested at every use.

**The Perl frontend.** A sub without a result contract whose every return gives one reference
type, beside a bare `return`, returns that reference. A map has no `null`, so a hash reference and
`undef` make the result an optional map: `sub f { return if $n < 0; return \%m; }` is `f(n: i32) ->
map<str, i32, insertion>?`. A contract's `nullable(T)` and `optional<T>` of a map give the same
optional; of a reference that may be `null`, the reference itself.

**Go.** An optional list is the pointer to its slice or `nil`. Go has no map type and no exception
classes yet: an optional of one is refused by that type (`PLY2150`), not by the optional. Optional values (`int32?`) are not written yet.

**Kotlin.** A tested unwrap is `x!!`; an untested one throws the `IllegalStateException` the
`MissingValue` trap is in Kotlin. Kotlin has no list, map, object or function value type yet: their
optional is refused by that type.

**Rust.** An array, a string and a function value already have a nullable form, `Option<…>`, so their
optional is written as that reference (`IrOptionalReferences.ToNullable` before the emitter), and
`x ?? f` tests for `null` with `x` evaluated once. Two cases differ from the IR:

- An array has one owner in Rust. Some of an array variable that is used afterwards is refused as
  `one array shared by the variables …`, as an array assigned to a second variable is.
- An untested unwrap of none is the reference itself, so the use of it traps with `NullReference`
  where the IR traps with `MissingValue`.

A list is shared already (`Rc<RefCell<Vec<T>>>`), and its optional holds the same `Rc`. An
insertion-ordered map and an exception object are refused by their type.

**VBScript.** VBScript copies an array when it is assigned. The optional of an array is the array
itself, so wrapping it, unwrapping it and `??` are checked by the copy rules of a plain array (#1772,
#1798). A move, a copy that is only read and the return of an owned local are written. An array a run
could tell from its copy is shared through a holder, which holds `Null` for none (#1785, #3434). A
place that cannot hold one, such as a lambda's parameter, is refused (`PLY2650`), naming the
copy, for example `the array a assigned to o`. An array made by an expression, a string and every
`Set` reference are written.

**MSIL and the JVM.** The CLR has no `Nullable<T>` of a reference type, and the JVM no box of one:
both write an optional reference as the reference itself, as the C# backend does. The JVM backend
writes an optional `bigint` (#2850) the same way, as a `BigInteger` that is `null` for none; the MSIL
backend refuses it.

**Visual Basic.** Visual Basic .NET writes an optional reference as C# does. Visual Basic 6 and VBA
have no `Nothing` for a string or an array, so their optional is a `Variant` that starts `Empty`.
Putting an array variable into a `Variant` copies it, so some of an array variable is refused, as
the assignment of one array variable to another is. A list, a map and a function value are refused
by their type.

## Known differences

- C# has one absent value. A JavaScript module read through C# and back returns `null` where the
  original returned `undefined`: the C# frontend records `Null`, as the C# backend writes no spelling.
- `MissingValue` is a `RangeError` in JavaScript, as every other trap of the IR, until
  12-exceptions-and-traps gives the traps classes of their own.
- `a?.length` is a double in JavaScript's types: `undefined` reaches it, and ToNumber of `undefined`
  is a NaN.
- Nullable reference annotations are accepted and dropped; `#nullable enable` is written nowhere.
