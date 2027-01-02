# Closed tagged unions

A value proven to be one of a few types, such as a result that is a number or a string, has a type
better than `variant`: a closed tagged union (#1582, ADR 0300 decision 2, level 5). The set of members
is fixed, so every backend can write its own sum type (a C# tagged struct, a Rust `enum`, a TypeScript
`A | B`) instead of `object`. Memory overlays in the style of a C `union` are another thing (#375). For a
target without a sum type, O0236 (#471) lowers the union.
Related: [repository README](../../README.md) · [ADR 0300, static types first](../adr/0300-static-types-first.md) · [variants](variants.md) ·
[optional values](optional-values.md) · [IR and analysis](../architecture/IR.md).

## The model

- **Type.** `IrType.Union(members)`, written `union<i32, str>`, `IrTypeKind.Union`, with the members in
  `IrType.UnionType` (`IrUnionType`).
  - **Canonical order.** The members are sorted by their names as the IR writes them, ordinally. So
    `union<str, i32>` and `union<i32, str>` are one type, and a member index means the same in every
    module.
  - **Equality.** Two union types are equal when their members are.
  - **Where a union may appear.** A union is a local, a parameter, a result or a global, and the
    element of an array or a list (#3015). The verifier checks a union a type holds, as an element, a
    key or the value of an optional, as it checks one declared directly. No search looks for a union in
    a list: the verifier refuses `ListContains`, `ListIncludesSameValueZero`, `ListIndexOfEquals` and
    `ListIndexOfStrict` with the reason `<op> of a <l>, whose elements no search compares`, as the targets'
    own searches disagree (Python finds the BigInt 5 as the float 5.0, .NET finds a NaN).
  - **A new array of a union** holds in every element its first member holding that member's zero
    (`IrUnions.Fresh`), so the first member is a number, `bool` or a BigInt; the verifier refuses any
    other with the reason `a new array of <u>, whose first member <m> has no zero`. The elements may
    share one value, as no node changes a union value in place.
- **Members.**
  - **Count.** A union has two to four distinct members (`IrUnions.MinMembers`, `IrUnions.MaxMembers`).
  - **Allowed kinds.** A member is a scalar (a number or `bool`), a BigInt (#3015), a string, a struct,
    an object reference or an optional value.
  - **Refused.** A `variant`, a union, `void`, any other kind, and a member given twice.
  - **Diagnostics.** The verifier reports `PLY0100` with the reason `union of <n> members` or
    `union member <t> not allowed`, wherever the type is declared.
- **Operations.**
  - **`IrUnionOf(union, member, value)`** makes a value. `value` is exactly of the member's type.
  - **`IrUnionTagOf(value)`** is the member index the value holds, as an `i32`.
  - **`IrUnionValue(value, member)`** is the payload.
    - It traps with `InvalidCast` when the value holds another member.
    - `IsTested` says the frontend tested the tag first, so a backend may read the payload without the
      test.
  - **`==` and `!=`** compare two values of one union type. They are equal when both hold the same
    member and the payloads are equal as `==` compares that member's type:
    - a float as IEEE 754 does, so a NaN equals nothing;
    - a string by its code units;
    - an object by its identity;
    - a struct field by field;
    - an optional when both are none or both hold equal values.
  - **Nothing else.** No other operator, conversion or constant takes a union.
- **Interpreter boundary.** A union value crosses as `IrUnion(member, value)`, the payload as the
  member's .NET value.
- **Module format.** It appends the type kind `Union`, followed by its members, and the node tags
  `UnionOf`, `UnionTagOf` and `UnionValue` after the last existing tag. Modules written before this
  read unchanged.

## Where the framework makes them

With `DeDynamicizeOptions.Unions` on (#1589) the de-dynamicization makes unions of places proven to hold
two to four exact types that are distinct types of the IR, each with a tag of the variant:

- **A local**, every read of which sees such a set and every value assigned it one of the members or a
  union of some of them.
- **A parameter of a clone** (#1587) whose calls pass such a union: the clone is named after its members,
  `H_IntegerOrString`.
- **The result of a clone, or of a function only the module calls directly** - no public function, no
  method, no function a reference, a global's initializer or the module's initializer reaches. Such a
  result is also narrowed to the one exact type it is proven of.

An assignment makes the member, or takes the union as it is; a value of the dynamic type proven of a few
of the members is made the union by its tag, evaluated once through a temporary (`union1`, declared at
the start of the body); a read where a variant is expected boxes the member the tag names. The command
line turns the option on for the backends that write unions: C#, JavaScript and Python. A BigInt is one of
those exact types (#3015), so a place of the Python frontend that an `int` and a `float` reach is
`union<bigint, f64>`, no longer a variant.

## Where the JavaScript frontend makes them

The JavaScript frontend makes one union itself (#3015): a place that BigInts and Numbers both reach, as
an Array of BigInts holds once a helper has cleared it with the Number 0 (`OpCodes.ClearArray` on the
state of `hash/whirlpool.js`), is the union of the BigInt and the Number each kind joins to,
`union<bigint, i32>` for that state. An Array or a list passed to such a helper becomes one of the union
at the caller as well, since it is one array.

- **Into the union.** A value goes in as the member of its kind.
- **An operator** on such a value and one of either kind takes the member of the other operand's kind.
  Where the value holds the other member, it throws node's `TypeError` (`Cannot mix BigInt and other
  types, use explicit conversions`), as JavaScript throws it on a BigInt beside a Number, after the
  effects of its right operand. A compound assignment reads and stores the element the same way. A place
  of a stated type takes its member the same way.
- **The tag is asked** by `typeof`, `String`, `Number`, a test of truth and `===` or `!==` against a
  value of either kind. A member of the other kind is never strictly equal.
- **A branch per member** (#4394) computes what JavaScript defines on either kind. `==`, `!=`, `<`, `<=`, `>`
  and `>=` go by the mathematical values: a NaN is unordered, an infinity is beyond every BigInt, and a
  string is the BigInt or the Number it spells. `++` and `--` add a one of the kind the place holds.
  `indexOf` compares by `===` and `includes` by SameValueZero, in a function of the module.
  An operator on two such values computes where both hold one kind and throws the `TypeError` where they
  do not; `>>>` computes on two Numbers only.
- **Refused by name:** `===` of one such value against a plain value that is computed, the unary `-`, `~`
  and `+`, `switch`, a comparison with a value that may be absent, a step of an accessor whose union holds
  machine integers, and a property of an object literal that both reach.

The union is also the type of a field of a class that both reach and of a `?:` of a BigInt and a Number.

A new `Array(n)` of the union holds the zero of its first member, as a new array of the union does.

## Backends

| Target | A value | The tag | A tested payload | An untested payload | `==` |
| --- | --- | --- | --- | --- | --- |
| C# (#1596) | a generated struct `Int32OrString` beside the class: a `byte` field `Tag`, one field `Value<i>` per member, made by `Of<i>(v)`; `readonly struct` from C# 7.2 | `(int)u.Tag` | `u.Value<i>` | `u.As<i>()`, which throws `InvalidCastException` | `operator ==` of the struct, declared where the module compares the union |
| JavaScript (#1598) | the member's own value where `typeof` tells every member apart (`number`, `bigint`, `string`, `boolean`, `object`), else the pair `[tag, payload]` | `$unionTag(u, kinds)`, or `u[0]` | `u`, or `u[1]` | `$union(u, kinds, i)`, or `$variant(u, i)`, which throw the `InvalidCastError` | `===`, or `$unionEq` of two pairs |
| Python (#1599) | the member's own value, hinted `A \| B`, where `type(value)` tells every member apart (`bool`, `int`, `float`, `str`, and one struct or object as what is none of them), else the tuple `(tag, payload)`, hinted `tuple` | `_ply_union_tag(u, kinds)`, or `u[0]` | `u`, or `u[1]` | `_ply_union(u, kinds, i)`, or `_ply_variant(u, i)`, which raise the `InvalidCastError` | `_ply_union_eq`, or `_ply_union_pair_eq` of two tuples |
| C++ (#1603) | `std::variant<A, B>` of the members in the union's order, made by `std::in_place_index<i>`, so that two members of one C++ type stay apart | `static_cast<std::int32_t>(u.index())` | `std::get<i>(u)` | `ply_union_as<i>(u)`, which throws `std::bad_cast` | `==` of `std::variant` |
| Go (#1601) | of numbers and truth values a struct `Float64OrInt32{Tag: 1, Value1: v}`; otherwise an interface `Int32OrString` with the unexported method `int32OrStringTag()` and a struct per member, `Int32OrStringString{Value: v}` | `int32(u.Tag)`, or `u.int32OrStringTag()` | `u.Value1`, or `u.(Int32OrStringString).Value` | `u.As1()`, which panics with `invalid cast`, or the type assertion, which panics with Go's `interface conversion` error | Go's `==`, or `plyEqual<U>` where an optional member is held through a pointer |
| JVM (#1602) | from class file 61 (`jvm/17`, `jvm/21`) a sealed interface `Unions$Int32OrString` whose `PermittedSubclasses` are one record per member, `Unions$Int32OrString$String`, with the component `value`; for `jvm/8` an abstract class with one final subclass per member; made `new Unions$Int32OrString$String(v)` | `u.tag()` | `((Unions$Int32OrString$String) u).value()` | the same `checkcast`, which throws `ClassCastException` | a static helper `$eq$Int32OrString` of the module's class: the tags, then the payloads as the member's `==` compares them |
| Perl (#3337) | the pair `[tag, payload]`, also where the members are a number and a string: a scalar of perl does not tell a BigInt that fits 64 bits from the Number of that value | `$u->[0]` | `$u->[1]` | `_ply_union($u, i)`, which dies with the `InvalidCast` trap | `_ply_union_eq($u, $v, …)` with the tags of the string members, which it compares by `eq` |

A BigInt member (#3015) is a `BigInteger` field in C#, from .NET Framework 4.6, the first profile with
one; in JavaScript the member's own value, which `typeof` answers as `bigint`; in Python an `int`, told
from a `float` by `type`; in Go and the JVM their BigInt; in C++ the module's `PlyBigInt`; in Perl the backend's BigInt, a plain integer up to 64 bits and a `Math::BigInt` beyond, under `perl/5` alone. A new array of a union is a plain `Array` in JavaScript, filled by
`$new`, `[value] * n` in Python, `plyFilled` in Go, `([0, 0]) x $n` in Perl and `Arrays.fill` in the JVM; a C# array's default
struct is already the first member's zero, and so is the first alternative of a C++ `std::variant`. The JVM refuses `==` of
such a union; Visual Basic .NET writes the member as its `BigInteger` (#3276) and fills a new array of
a union by its `PlyFilled` helper with the zero, and VB6, which has no BigInt, refuses the union. VB6 refuses a
new array of any union by name, as its Variant elements start `Empty`, no member's zero. The cases of
`Polypiler.Tests/Backends/Support/BigNumberUnionCases.cs`, a `union<bigint, f64>`, a list and an array
of them of which one element is set to the Number 0, and a new array read before any store, run on .NET (C# and Visual Basic), node (ES2022), CPython, perl, g++ (C++17 to C++23), go and the
JDK against the interpreter, and so do those of `FreshUnionCases.cs`, a new array of a union whose first
member is an integer, a double or a truth value.

An optional member always makes the pair or the tuple, as its missing value cannot be told from a
member's by `typeof` or `type`. Every profile writes the same form: the C# struct compiles from
.NET Framework 2.0 (C# 2) to .NET 10, the JavaScript helpers are ES5, the Python helpers every version,
the Go forms every Go from 1.18.
`==` of a union with a struct member, which would have to compare it field by field, is refused by all
seven (`PLY1052` in C#, the profile's `Inexpressible` in JavaScript and Python, `PLY1450` in C++,
`PLY2151` in Go, `PLY3150` in the JVM, `PLY1751` in Perl), as is in Go `==` of a union with an optional slice or function value, which Go cannot compare,
in the JVM `==` of a union with an optional `f32` or `f64` member, whose box `Double.equals` would find a NaN
equal to a NaN, and in JavaScript `==`
of a union with a 64-bit integer written as its halves, where the profile has no `BigInt`.
The cases of `Polypiler.Tests/Backends/Support/UnionCases.cs` run on .NET, node (ES5 and ES2022), g++ (C++17 to C++23),
go (every listed profile, after `gofmt -l` and `go vet`), the JDK (`jvm/8`, `jvm/17` and `jvm/21`, compiled against by
`javac` and run with `-Xverify:all`), CPython and perl (every profile and byte storage) against the interpreter.

The other backends, Rust among them (#1600), have no lowering yet. Each refuses a module that uses a union where
it refuses any type it does not know.
