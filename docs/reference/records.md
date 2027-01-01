# Value records

The first aggregate of the IR: a record of named fields that is copied by value, as a C# `struct` or
`record struct` and a JavaScript object literal of fixed shape are. The IR states the semantics once
(`IrStructNew` in `Polypiler.Core.IR`), the interpreter enforces them, and both backends reproduce
them in every target profile.
Related: [repository README](../../README.md) · [IR and analysis](../architecture/IR.md) ·
[integer and bit operations](integer-operations.md).

## Semantics

- **Declarations.** A module lists its declared types in `IrModule.Types`. An `IrStructType` has a
  name and `IrField`s (name, type, read-only flag) in declaration order. Types are nominal: two
  structs with the same fields are two types, and a field belongs to the one declaration that lists
  it. A field is a truth value, a number, a struct, or an array of numbers; a struct never contains
  itself.
- **Value semantics.** Every read of a struct value yields a copy: assignment, argument passing,
  return, a store into an array and a load from one each copy. A field store through a place changes
  that place alone; `a[i].X = 3` writes the element itself. An array field is held by reference, as
  every array is.
- **Default.** Every number zero, every truth value false, every struct field its own default. A
  struct with an array field has no default; it cannot be the element of `new T[n]`.
- **Equality.** `IrStructEquals` compares field by field in declaration order: integers and truth
  values by value, floating-point numbers as `double.Equals` does (NaN equals NaN, `+0.0` equals
  `-0.0`), a struct field recursively, an array field by identity. That is what a C# `record struct`
  does: `new P2(double.NaN, 0.0) == new P2(double.NaN, -0.0)` is `True`.
- **Evaluation order.** The arguments of `IrStructNew` are evaluated in field order. A field store
  evaluates its place (array, index, which is checked) first, then the value.

## Nodes and verifier rules

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrStructNew(Type, Arguments)` | a value from one argument per field, in declaration order | struct type of the module; one argument per field, of the field's type |
| `IrStructDefault(Type)` | the default value | struct type of the module that has a default |
| `IrFieldLoad(Target, Field)` | the value of a field | the field is one of the target type's own |
| `IrFieldStore(Target, Field, Value)` | a statement: a write through a place | the target is a place (variable, array element, field of a place); the field is not read-only; the value has its type |
| `IrStructEquals(Left, Right)` | field-wise equality | both operands of one struct type |

`IrNewArray` of a struct fills every element with the default; `ArrayOf` lists structs. `ArrayCopy`,
`ArrayFill` and `ArrayClear` stay on arrays of numbers. A module constant is never a struct.

**Extending the declarations.** `IrStructType` derives from `IrTypeDeclaration`, which owns the name,
the fields and their deferred definition (`Define`, so that declarations can refer to each other in
any order). A class with reference semantics is another subclass with the same fields and the same
`IrFieldLoad`/`IrFieldStore`, and its own `IrType` kind; a generic declaration adds its type
parameters to the declaration and its type arguments to `IrType`, which already compares a declared
type by the declaration it names.

## C# frontend

| Construct | IR | Status |
| --- | --- | --- |
| `struct` / `readonly struct` with fields, at the top of the file or nested in a class | `IrStructType` | supported |
| `P p; p.X = v;`, a struct declared without a value and filled field by field (#3668) | the declaration has the default value, `IrStructDefault`; a struct with a field of an array type has none and is refused by name | supported |
| `record struct R(T a, …)` positional, `readonly record struct` | `IrStructType` with `IsEquatable` | supported |
| constructor that gives every field a parameter or a constant; `new T()`, `new()`; `default(T)`, `default` | `IrStructNew`, `IrStructDefault` | supported |
| constructor that computes, loops, throws, reads its fields, calls a method or another constructor and does more; initializers of fields and properties that compute; a primary constructor of a plain struct (#3953) | a function of the module with a variable per field, `BoolDecoder_Create` ([below](#constructors-that-compute)) | supported |
| binary and unary operators, `==`, `<` and their kin, `implicit` and `explicit` conversions, `x op= v` by an operator that takes and gives the struct (#3954) | a private function of the module, `Rgb_op_Addition0`, and calls of it, also where the compiler inserts the conversion | supported |
| `this[…]` whose accessors do not write the struct (#3955) | functions that take the struct first, `Kernel_GetItem` and `Kernel_SetItem` | supported |
| `{ get; }`, `{ get; init; }`, `{ get; set; }`, `{ get; private set; }`, also in place of a positional parameter, with a parameter or a constant as its value | a field of the struct | supported |
| default values and named arguments of a constructor; a constructor that only calls another, `: this(r, g, b, 255)` | `IrStructNew` with every field given | supported |
| methods, `ToString()` among them, and computed properties that do not write the struct | a function of the module that takes the struct first, `Rect_Right` | supported |
| constants, static fields, static methods and static properties of a struct | members of the module named after the struct, `Rect_Size`; a static property that computes is a function, and so is a `static readonly` field or a get-only property of a struct type, `Ratio_One()` (#4362, [module state](module-state.md#c-frontend)) | supported |
| object initializer `new T { F = v }` | in a declaration, an assignment to a variable or a `return`: `IrStructDefault` then `IrFieldStore`s on the variable or a temporary; inside an expression, or where it gives a read-only field its value: one `IrStructNew`; so too where the struct is converted, `T? x = new T { F = v }` (#4231), but for entries in another order than the fields have, which go through a temporary | supported |
| `s with { F = v }` (#4525) | `IrStructNew` of `v` and the other fields of `s`; of a class made for a record, `IrNew` of its primary constructor, which has to take every field. `s` is evaluated first and once and the entries follow in the order of the source: where the order of the fields would tell, in temporaries in front of the statement. Refused where the statement cannot evaluate it first, and for a record with other fields or a copy constructor of its own | supported |
| field read / write on a local, a parameter, an array element, a nested field; compound assignment and `++` as a statement | `IrFieldLoad`, `IrFieldStore` | supported |
| `==`, `!=`, `Equals(T)` of a record struct | `IrStructEquals` | supported |
| User-defined static binary `+` on a struct or record struct | Private `IrFunction` and `IrCall`, with operands evaluated once in source order | supported |
| Lifted user-defined addition, compound assignment through the overload, checked or other user-defined operators, user-defined conversions | — | `PLY1002` |
| a method or a getter that writes its struct, where the struct is no cursor (#3988), one a struct declares by the name `Equals`, `GetHashCode` or `GetEnumerator`, an instance method that is generic or `async`, a method of a struct as a delegate, an indexer, a setter with a body | — | `PLY1002` naming it |
| `Equals(object)`, `GetHashCode`, a `ToString` the struct does not override, `with`, `ref`/`in`/`out` | — | `PLY1002` naming it |
| `==` on a plain struct, `ValueType.Equals` | — | `PLY1000` from Roslyn / `PLY1002` |
| in a constructor: `this` assigned as a whole or handed on, a local function, a parameter with a modifier, an array field that may stay without a value; a constructor that computes of a struct with a layout; a static constructor | — | `PLY1002` naming it |
| `++`, `--`, `true` and `false` of a struct, `checked` and lifted operators, a compound assignment operator, `x op= v` by an operator of other types | — | `PLY1002` naming it |
| an indexer that writes the struct, one of a `ref struct`, and what [classes](classes.md) refuse of one | — | `PLY1002`: "the indexer of a struct, which writes the struct", "an indexer of a ref struct" |
| a struct that implements interfaces of the file | the struct alone; its members are reached directly and as a [type argument](generics.md#strategies) | supported |
| a struct converted to an interface, an explicit implementation, an interface that is generic or that the file does not declare (`IComparable<T>`) | — | `PLY1002` naming it |
| `ref struct` that stays in the variable it is made in, `var bits = new BitReader(data)`, its primary constructor included, or is handed to functions by `ref` or `in` | a variable per field; its methods, its computed properties and those functions are functions that take the fields they use ([below](#cursors-on-the-stack)) | supported |
| a `struct` nothing outside the module sees that writes itself in a method or a getter, or that a function takes by `ref`, `in` or `ref readonly`, and that is only used as a `ref struct` could be (#3988) | the same as a `ref struct` ([below](#cursors-on-the-stack)) | supported |
| a `readonly struct` or `readonly record struct` with a `string`, a `Memory<T>`, an object, a collection, an array of anything but numbers, a delegate or another such struct in it (#4417), in one part and without type parameters, operators, indexers, attributes and types of its own | a class of the module: nothing writes its fields, so a copy of the reference is a copy of the value; a record struct compares as such a [record](classes.md) does (#4406) | supported |
| of such a struct: `default`, `new S()` beside a constructor of its own, `new S[n]`, a field nothing gives a value, a missing dictionary value that is read, `S?`, `ReferenceEquals`; `IndexOf`, `Contains` and a key of one that is no record | — | `PLY1002`: "the default value of the struct S, whose text or collection is null", "IndexOf of the struct S, which .NET compares by its fields" |
| in any other struct, a field, property or positional parameter of another type than a truth value, a number, either of them with `?`, a struct or an array of numbers: `string`, `ReadOnlyMemory<T>`, an optional struct or tuple, `bool[]` (#3669) | — | `PLY1002`: "a field of the type string of a struct" |
| `partial`, generic structs, attributes other than `StructLayout`, types nested in a struct | — | `PLY1002` |

A constructor that only gives fields parameters or constants is inlined into the value it builds. Where it takes its parameters in another order
than the fields, or does not use one, the arguments must be free of effects; an object initializer
inside an expression likewise. `new T()` is the default value, also where every parameter of a constructor
has a default.

C# hands a method the struct by reference, and the function of the IR takes its value (#3217). The two agree
as long as the place the struct is in keeps it, so a call on a variable, a field or an element is refused
where an argument may change that place, `c.Plus(c.N = 9)`, or where the method may reach it by another
name: it, or something of the source it calls, writes a struct outside its own variables, calls a delegate
or a method another class may override, or makes an object of a class of the source.

### Constructors that compute

Any other constructor is a function (#3953). It has a variable per field and returns the struct made of them:

```csharp
public readonly struct Range {                     // the source
  public readonly int Low, High;
  public Range(int a, int b) { Low = Math.Min(a, b); High = Low + Math.Abs(a - b); }
}

private static Range Range_Create(int a, int b)    // what C# output has
```

- The initializers run first, in the order they are written, then the body; `: this(…)` takes the struct the other
  constructor makes apart into the variables, and runs no initializer again.
- `return` ends it with the values the fields have there. A method of the struct called in it gets the struct as it is then.
- A field nothing gives a value is zero, as in C#; an array field has no such value and is refused where it may stay without one.
- `new T()` and `default` run no constructor that the source does not declare, so they stay the default value.

### Cursors on the stack

A `ref struct` never leaves the stack, and one the import takes never leaves the variable it is made in
(#3552); a function gets it by reference (#3914). So it is no type of the IR: `var bits = new BitReader(data)` declares a variable per field,
`bits_data` and `bits_position`, and a method is a function of the module that takes the fields that it and
the methods it calls use, those they write by [reference](storage-references.md):

```csharp
private ref struct BitReader(ReadOnlySpan<byte> data) {          // the source
  private readonly ReadOnlySpan<byte> _data = data;
  private int _position;
  public int Bit() { var bit = this._data[this._position >> 3] >> (this._position & 7) & 1; ++this._position; return bit; }
}

private static int BitReader_Bit(ReadOnlySpan<byte> data, ref int position)   // what C# output has
```

- The fields stand after the arguments of the method, `BitReader_Peek(BitReader_Read(3, …), …)`: C# hands
  the cursor over by reference, so the method sees what its arguments did to it.
- The arguments of the constructor run first, then the initializers in the order they are written, then the
  assignments of its body. A parameter of the primary constructor that a member uses is a field. A field
  nothing gives a value is zero, an empty view or `null`; `new T()` without a constructor of its own runs no
  initializer, as in C#. A field nothing but a constructor names makes no variable where it is given a constant or
  nothing (#4448); what else it is given still runs.
- Two fields of a cursor are never one place, so `held |= data[position++] << left` takes its step in front of
  the statement also in a method that has both by reference.
- `static int Code(ref BitReader bits, int width)` takes the fields it uses, itself or in what it calls and hands
  the cursor to, behind its other parameters: `Code(width, bits_data, ref bits_position)`. So do methods of a class or a
  struct that become functions, local functions, generic methods and members of another cursor; `in` and `ref readonly`
  work alike where nothing writes. A public method stays public and takes the fields; it has no default parameters.
- Refused with `PLY1002`: a cursor that is an argument by value or `out`, a result, copied, assigned again or in no variable at
  all; one handed to a constructor, or twice in a call or beside one of its fields; an `in` parameter on which a method that writes is called,
  which C# calls on a copy; one that is generic, implements an interface, has a `ref` field, or whose constructor does more than
  assign fields or calls another; a method or function that writes a field of a view or a struct type; a `readonly` method
  that calls one that writes, which C# lets write a copy; a field handed by reference to a method of its own
  cursor.
- A plain `struct` that writes itself, `public int Next() => this._data[this._pos++];`, or that a function takes by reference
  is a cursor too (#3988), as no function writes a struct of the IR. The C# compiler does not keep it in its variable, so every use
  in the source is looked at: it is made by `new T(…)` where its variable is declared, and then only reached through that
  variable or handed on by reference. One that is copied, assigned, returned, kept in a field or an array, captured by a lambda
  or a local function, or used in an `async` method or an iterator is a struct of the IR, whose methods may not write it; so
  is one that is public, a record, generic, `partial` or implements an interface.
- A target without references to storage (Rust, C++, Perl, Visual Basic) refuses the functions that take one.

### Value tuples of C#

The names of its elements are no part of a tuple type, so all tuple types with one list of element types
are one struct of the module (#3105), `Tuple_i32_u8` for `(int, byte)`. Its fields take the element names
where every tuple type of that list the sources write with names gives the same ones, and are `Item1`,
`Item2`, … elsewhere. They are read-only unless the sources write an element of any tuple.

A tuple with an element no struct holds - a `string`, an object, a collection, a `Memory<T>`, an array of
anything but numbers and structs - is an object of one sealed class per list of element types (#4108),
`Tuple_str_i32`, with read-only fields and one constructor. As no source with such a tuple writes an element,
a copy cannot be told from the original; a comparison and a default value could tell and are refused.

| Construct | IR | Status |
| --- | --- | --- |
| `(int A, byte B)` as a parameter, a result, a variable, a field, an element of an array or a list | `IrStructType` | supported |
| `(x, y)`, `default`, `t.A`, `t.Item1`, `t.A = v` | `IrStructNew`, `IrStructDefault`, `IrFieldLoad`, `IrFieldStore` | supported |
| `var (a, b) = t`, `(a[i], _) = F()`, `(a, b) = (b, a)`, `foreach (var (a, b) in …)` over an array or a list | a store per element | supported |
| a tuple converted to one of other element types | `IrStructNew` of the converted fields | supported |
| `(string Name, byte[] Data)` as a parameter, a result, a variable, a field given by every constructor, a static field with an initializer, an element of a tuple, a list or an array that lists its elements, a value of a dictionary (#4108) | `IrClassType`, `IrNew`, `IrFieldLoad` | supported |
| of such a tuple: `default`, `new T[n]`, `Array.Clear`, a missing dictionary value that is read, `==`, `Contains`, `IndexOf`, a key, `?`; one beside a tuple an element of which is written | — | `PLY1002` |
| `==`, `!=` of tuples whose elements compare exactly | `IrStructEquals`, `IsEquatable` | supported |
| `==` with a floating-point or array element, or where the sources pass an element by reference | — | `PLY1002` |
| an element that may be absent, such as `int?`; a nested deconstruction; `Deconstruct` methods; `Equals`, `GetHashCode`, `ToString`; a dictionary or set of tuples; a static field of tuples other than a [constant table](module-state.md#c-frontend) that is only read | — | `PLY1002` |

### Times and durations of C#

No target has `System.DateTime`: a `Date` of JavaScript counts milliseconds, `datetime` of Python
microseconds, and each has another range. A C# source that names `DateTime` or `TimeSpan` is imported with
both as structs of the module (#4206): `Ticks`, tenths of a microsecond since the year 1, and the `Kind` of a
time. The members, functions of the module like those of any struct, are

- the constructors of ticks and of year to millisecond, with and without a `DateTimeKind`;
- `Date`, `TimeOfDay`, `Year` to `Millisecond`, `DayOfWeek`, `DayOfYear`; `MinValue`, `MaxValue`, `UnixEpoch`;
- `AddTicks` to `AddYears`, `Add`, `Subtract`, `+`, `-`, the comparisons, `CompareTo`, `Compare`, `Equals` of a time;
- `IsLeapYear`, `DaysInMonth`, `SpecifyKind`, `FromFileTimeUtc`;
- of `TimeSpan` the constructors, `Days` to `Milliseconds`, `TotalDays` to `TotalMilliseconds`, `FromTicks` to
  `FromDays`, `Duration`, `Negate`, `+`, `-` and the comparisons.

The module holds those its source uses. The caveat `cs-date-time` says that a caller converts between them and the
type of its language. `Now`, `UtcNow`, `Today`, `ToLocalTime`, `ToUniversalTime`, `ToFileTimeUtc` (which converts a
local time), `Parse`, `ToString` and `DateTimeOffset` need a clock, a time zone or a text and are refused.

## JavaScript frontend

An object literal is a value record when the program cannot tell a copy from a reference: it is never
written after it is built, never given a new property, never compared by identity, and handed only to
functions of the file. Each refused construct is named, so nothing is imported that would compute
differently.

| Construct | IR | Status |
| --- | --- | --- |
| `{ x: e1, y: e2 }`, `{ x, y }` with number, Boolean or record values | `IrStructNew` | supported |
| `p.x`; `const { x, y } = p`, `const { x: other } = p` | `IrFieldLoad` | supported |
| a record as a parameter, a result, a `const`/`let` value, an element of an array literal | struct values | supported |
| `p.x = v`, `p.x++` after construction | — | `PLY1102`: an object literal written after it is built |
| `p.z = v` | — | `PLY1102`: a new property of an object literal |
| `delete p.x`, `p === q`, `p != q`, computed keys, spread, methods, getters, setters, string keys | — | `PLY1102` naming it |
| one place reached by literals of different keys, `{ a: 1 }` and `{ a: 2, b: 3 }` (#2385) | one struct of the keys of all of them, the first literal's in its order, then those it lacks; a key a literal lacks holds `undefined` there, so `p.b === undefined` tells them apart | supported |
| `Object.keys(p)` of such a record, whose keys differ between its values | — | `PLY1102` |
| one variable reached by two shapes whose common key holds values of two kinds | — | `PLY1105` |
| a literal whose shape reaches a place that objects of a class reach (#1388) | an object of a class made for the shape - see below | supported |
| a literal whose shape `null` reaches, as `let cache = null` later set to one (#2793) | an object of a class `Literal` made for the keys, of no base class: its fields are the keys, read-only, and the place may be null as a struct may not. A copy shares the object, as in JavaScript, so `===` compares identity. C# writes a class compared with null, Rust `Option<Rc<Literal>>`, Python `None`, Perl `undef` | supported; a shape only `undefined` reaches, a partial shape, and one that also meets objects of a class stay refused |

Each distinct shape - the keys in source order and the IR type of each value - is one struct, named
after the first variable or parameter in source order that holds it, in PascalCase (`point` becomes
`Point`); a shape held only in arrays is named after the first array, a nested one after its key, and
a name already taken gets a number (`P2`). Every field is read-only. A literal whose values have
narrower types than the place it goes to (`{ x: 1 }` where `{ x: number }` is held) is converted key
by key.

### Records where objects of a class are kept (#1388)

The Cipher framework keeps its test vectors as `TestCase` objects, and most algorithms write them as
literals (`this.tests = [{ text, uri, key, input, expected }]`) that `RegisterAlgorithm` turns into
`TestCase` objects, copying the keys the class lacks onto them. A place such literals and objects of a
class both reach is no record: the literals of that shape are objects of a class made for it.

| Construct | IR | Status |
| --- | --- | --- |
| a shape that meets objects of `C` at one place | a class `CLiteral` derived from the nearest class of the file every class of the place derives from; its own fields are the keys that class lacks, in the literal's order; the keys it has are its inherited fields, their types joined | supported |
| the literal | `IrNew` of a constructor that `SkipsBase`: it runs no constructor of the lineage, as a literal runs none, and stores the values in the literal's order, then `undefined` into each field the literal lacks | supported |
| `x instanceof C` where `x` may be such a literal | `IrTypeTest` of `C` and not of any class made for literals below it: false for a literal | supported for a variable |
| `Object.keys(o)` of a value that may be such a literal | the keys of the class `o` is of: the literal's in its order, otherwise the fields base first; a loop over them is written once per class | supported for a variable |
| `r[key] = o[key]` in a loop over `Object.keys(o)`, of keys `C` lacks, where `r` is a `const` of one `new C(…)` | the `new` makes an object of a class `CExtended` derived from `C`, with the keys copied as fields - one per list of keys, chosen by the class of `o`: a genuine `C` | supported where `o` is a `const` or a parameter never assigned and every key is copied on every pass |
| literals of different keys at one place that meets objects of `C`, as vectors a few of which add `rounds` or `seed` (#2406) | each literal an object of the class made for its own keys, as it would be alone, not one class of all the keys; the place holds objects of the nearest class they derive from | supported |
| a new list or Array of such objects where one of `C` is expected: `map` of literals, an Array literal joined by `concat` (#2791) | a module function `$upcastN` copies the elements, in order, into a list of `C`; nothing else holds the new list, so the copy shares nothing. The Array literal `concat` takes is typed by the list it joins | supported for a literal, `new`, `slice`, `concat`, `map`, `filter` and `Array.from` |
| a list a variable states as one of a class derived from `C`, stored where one of `C` is expected | — | `PLY1102`: the two places would share it |
| one shape whose key holds values of two kinds | — | `PLY1105` |
| a literal meeting a class of the library (`Error`) or of a frozen object, or whose keys met objects of an unrelated class at another place | — | `PLY1105` |
| `instanceof` or `Object.keys` of an expression that may be such a literal and is no variable; keys copied from a variable assigned again, or only under a condition | — | `PLY1102` naming it |

C++ calls the default constructor of a base class nobody names. A class such a constructor skips
therefore ends with a protected one that runs nothing (#3228): `C() = default;` where the source has only
constructors with parameters, `explicit C(ply_unmade) {}` where the default one would run statements of it.

### JSDoc typedef records (#1409)

A `@typedef {Object} Name` with `@property {T} key` tags, as the Cipher framework's
`MerkleDamgardOptions`, is a type JSDoc can name wherever it names a class: `@param {Name} options`.
It is a class of read-only fields, one per `@property` in source order, not a struct: an optional key,
`[key]` or `[key=default]`, may be missing, and a struct has no field that may be absent. An optional
key is its stated type or `undefined` (`int?` in C#, `null` in the JavaScript written back); the
default JSDoc writes down documents what the function does, it is not stored. An integer stays one: an
operator that reads it unchecked sees a NaN where it is undefined.

| Construct | IR | Status |
| --- | --- | --- |
| `f({ blockSize: 64, lengthBytes: 8 })` where `@param {Name}` | `IrNew` of the typedef's class, none for each optional key left out | supported |
| `/** @type {Name} */ const k = { … }; this._k = k;` into a field of `@type {Name\|null}` (block/3des.js `TripleDESSubKeys`) | the local an object of the typedef's class from its literal on, as the field it is stored into | supported |
| `options \|\| {}` of an object that is never absent | `options`: an object counts as true, `{}` is never evaluated | supported |
| `options \|\| {}` of `@param {Name\|null}` | the object, or one of every key `undefined` | supported |
| `s.key === undefined ? d : s.key`, `!==`, `==`, `!=`, `null` | the branch reads the value present (`IrUnwrap`) | supported |
| `s.flag === true`, `s.flag !== false` | `undefined` equals no truth value | supported |
| a literal that leaves out a required key, or has a key the typedef lacks | — | `PLY1105` naming the key |
| keys in another order than the `@property` tags with values that have an effect | — | `PLY1102` |
| `s.key = v` | — | `PLY1102`: a write into the field of the typedef |
| `@typedef {Array}`, unions, a property of no supported type or of the typedef itself | — | `PLY1101`: no supported JSDoc type |

## C# backend

Struct declarations are written in front of the static class, in the namespace.

| IR | net2.0 (C# 2) · net3.5 (C# 3) · net4.6 (C# 6) | net4.8 · netstandard2.0 (C# 7.3) · netstandard2.1 · netcoreapp3.1 (C# 8) | net8.0 (C# 12) · net10.0 (C# 14) |
| --- | --- | --- | --- |
| struct whose fields are all read-only | `public struct` with `public readonly` fields and a constructor | `public readonly struct` | `public readonly struct` |
| other struct | `public struct` with public fields and a constructor | same | same |
| struct with equality (a source `record struct`, compared, or a field of one) | `public struct T : System.IEquatable<T>` with `Equals(T)`, `Equals(object)`, `GetHashCode()`, `==`, `!=`; fields compared with `EqualityComparer<F>.Default` | same | `public record struct T(…)`; a struct-typed component is a field |
| `IrStructNew` | `new T(a, b)` | same | same |
| `IrStructDefault` | `new T()` | `default` where the type is given, `default(T)` elsewhere | same |
| `IrStructEquals` | `a == b` (`a.Equals(a)` for one variable) | same | same |
| hash code | `unchecked` `h = h * -1521134295 + EqualityComparer<F>.Default.GetHashCode(f)` | same; `System.HashCode.Combine` (more than eight fields: `HashCode.Add`) from netstandard2.1 | the compiler's |

The rows are `CSharpCapabilities` rows: `ReadOnlyStruct` (C# 7.2), `RecordStruct` (C# 10),
`DefaultLiteral` (C# 7.1), `ObjectInitializer` (C# 3, recorded; constructors are written instead), and
the APIs `IEquatable<T>`, `EqualityComparer<T>.Default` (.NET Framework 2.0), `HashCode.Combine`
(.NET Standard 2.1) and `IsExternalInit` (.NET 5): a `readonly record struct` needs its init accessors,
so with `--langversion 10` on an older framework a read-only struct with equality is written out. No
helper is needed and no row is `PLY1053` in any profile.

## JavaScript backend

| IR | every level (es5 with and without `--typed-arrays`, es2015 to es2022) |
| --- | --- |
| `IrStructNew` | `{ x: a, y: b }`; a key whose value is the variable of its name is `{ x }` from ES2015 (capability `shorthand property`, replaced by `key: key`) |
| copy where the place it is read from stays live | `{ x: p.x, y: p.y }`; through `$copy_T(p)` where `T` has a struct field or the place is an array element |
| a fresh value, a call result, a variable that is dead afterwards | no copy |
| `IrStructDefault` | `{ x: 0, y: 0 }`: `false` for a truth value, `0n` or `{ hi: 0, lo: 0 }` for a 64-bit integer as the profile holds one |
| `IrNewArray` of structs | `$newArray_T(n)`: a plain `Array` of `n` distinct default literals |
| `IrStructEquals` | `$equals_T(a, b)`: per floating-point field `a.x === b.x \|\| (a.x !== a.x && b.x !== b.x)`, per 64-bit field of halves `$eq64`, per struct field `$equals_U`, otherwise `===` |
| field read / write | `p.x`, `p.x = v`; an element through the bounds-checked `$get(a, i).x` |

**Liveness.** A read of a variable is copied when the variable is read, written through or passed
again later in the function (in evaluation order, both branches of an `if` counted), or when the read
stands in a loop the variable is declared outside of. An array element is always copied. A public
function is called from outside: a struct parameter it writes through is copied on entry, and every
other read of a struct parameter as a value is copied, so a caller's object is never changed or
handed back. The analysis does not follow paths: a later read keeps a variable live even where an
assignment in between replaces it, which costs a copy and never a wrong result.

## Records of structural shapes (#1588)

A map of a dynamic source built with constant keys and used only through them is a record in all but
name ([ADR 0300](../adr/0300-static-types-first.md) decision 5); the de-dynamicization makes it one
(`Polypiler.Core.Optimize.Specialize.ShapeRecords`, run after the typing of the variants and followed
by another typing of the fields it reads).

- **What is a shape.** A local of the dynamic type - or of the map type the typing gave it - whose
  every value is a map of the variant tag `Map` made at an allocation site, or a copy of another such
  local. An allocation site is a new map followed at once by puts of constant string keys, as a
  frontend lowers `{x: 1, y: 2}`, `{x => 1, y => 2}` or `{"x": 1, "y": 2}`. The locals a copy connects
  reach one place and are one shape.
- **Its record.** A class of the module with `IrClassType.IsShape`, sealed, a field per key in the
  order the first site puts them, each of the payload type of the one tag every value put in it has.
  It is a reference type, as the maps of JavaScript, Perl and Python are: a copy shares the object.
  Two shapes of the same fields and types are one class. A record is named after its first place,
  `<Function><Variable>Shape` (`FPShape`), the next free name where it is taken.
- **The rewrite.** A site is the record's new object and a field store per key; a put of a known key
  a field store; a get the field, boxed with its tag again where a variant is expected; a copy a copy
  of the reference.
- **Disqualifiers** (`ShapeDisqualifier`, the reason `ShapeResult.Refusals` names): a computed key; a
  key removed or put that the sites did not build; an operation that sees the keys (a count, a
  `containsKey`, an enumeration); an escape into a call, a result, a field, an element, a closure, a tag
  test or any other use; two places built with different keys; a field assigned values of two tags,
  or a missing value. A disqualified map stays the map it was. A field the program reads where two
  kinds of a number would join to a wider one (a JavaScript `1` and `1.5`) is refused as two tags
  until the frontends hand the framework their semantics tables.
- **The module format** writes a shape's class as the declaration kind `Shape`, after the older ones.

| Backend | A record of a shape |
| --- | --- |
| C# (#1596) | a `public sealed class` with a public field per key, made by `new FPShape()` |
| JavaScript (#1598) | a plain object of every key at its default, made by a factory `function FPShape() { return { x: 0, y: 0 }; }`, at every level |
| Python (#1599) | `@dataclass(slots=True, eq=False)` from Python 3.10, a class with `__slots__` and an `__init__` before; both compare by identity, as the dict does |
| C++ (#1603) | a class with a public field per key at its default, held by `std::shared_ptr` and made by `std::make_shared<FPShape>()`, so that two variables share one record |
| Go (#1601) | a struct with an exported field per key at its zero value, held through a pointer `*FPShape` and made by `&FPShape{}`, so that two variables share one record |
| JVM (#1602) | a public final class with a public field per key at its default, made by `new FPShape()`; an object, so two variables share one record |
