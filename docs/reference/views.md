# Views

A view is a window onto the elements of an array: the array, the first element and a number of them.
C# writes it as `Span<T>` and `ReadOnlySpan<T>`, JavaScript as the `subarray` of a typed array. The IR
has one family of views (`IrTypeKind.Span`, `IrTypeKind.ReadOnlySpan`, #1325), and every operation on
it has one stated trap. Both frontends import views, and both backends write them in the form each
profile has.
Related: [repository README](../../README.md) · [IR and analysis](../architecture/IR.md) ·
[integer and bit operations](integer-operations.md) · [value records](records.md).

`Memory<T>` and `ReadOnlyMemory<T>` are the views a [class](classes.md) can keep in a field: the IR has them
as `IrTypeKind.Memory` and `IrTypeKind.ReadOnlyMemory`.

## Semantics

- **Types.** `span<T>` and `readonly span<T>` of a number type `T`, from `i8` to `f64`. A view is a
  local, a parameter or a result. It is never stored in an array, a field or a constant: the verifier
  reports "a span is stored outside the stack". Nothing is written through a read-only view: the
  verifier reports "an element of a read-only span is written".
- **Memory.** `memory<T>` and `readonly memory<T>` are the same window, but storable: besides a local,
  a parameter and a result, a memory is a field of a class that is no record. It is no global, no
  constant, no element of an array and no field of a struct or a record, which would compare it. A
  memory is made of an array or of another memory, never of a span; `ViewOf` of a memory is its span,
  through which its elements are read and written. A memory field nothing was stored into is empty, as
  `default(Memory<T>)` is.
- **Bounds.** A view or slice outside its source traps with `ArgumentOutOfRange`, which is new in
  `IrTrap`, as do a negative start or length, `AsSpan(-1, 2)` included. An element outside a view
  traps with `IndexOutOfRange`, and a copy into a shorter view with `ArgumentOutOfRange`.
- **Copy.** `ViewCopy` behaves like memmove. Copying elements 0..7 of `0, 1, …, 9` to index 2 gives
  `0, 1, 0, 1, 2, 3, 4, 5, 6, 7`.
- **Equality.** `ViewEqual` compares elements as `IEquatable<T>.Equals` does, so `[NaN, 0.0]` equals
  `[NaN, -0.0]`. JavaScript's `===` would say false.
- **stackalloc.** `StackAlloc` gives zeros. A negative length traps with `IntegerOverflow`, as a new
  array's does.
- **Reinterpretation.** `Reinterpret` reads the bytes of a view as elements of another number type,
  lowest byte first on every host. The length becomes the number of whole elements: 7 bytes give one
  `uint`, 3 give none. In the IR and in C# from .NET Standard 2.1 on, the result shares the memory of
  its source. Below that, and in JavaScript, it is a copy taken when it is made. The C# frontend
  therefore accepts `MemoryMarshal.Cast`/`AsBytes` only into a read-only span. A copy behaves
  differently only when the source changes while the result is still read.
- **Views that are only read.** Frontends write the source of a copy as a writable view: `a.AsSpan().CopyTo(r)`,
  `r.set(a)`. C++ makes it a read-only one, `std::span<const T>`, where the operation it stands in reads it and
  keeps nothing of it: the source of `ViewCopy` and `ViewTryCopy`, both sides of `ViewEqual`, the operand of
  `ViewToArray`, `ViewLength`, `LoadLittle` and `LoadBig`, with the slices and reinterpretations between (#3563).
  Its container counts as read: a parameter is `const std::vector<T>&`, which takes a temporary, and an array
  nothing else writes is a `constexpr std::array`. A view kept in a variable and a volatile one stay as they are.
- **What keeps the elements.** In .NET a view keeps its array alive. A `std::span` of C++ owns nothing, so an
  array that nothing else keeps while a view of it is in scope - a new one, what a call returns, a variable of an
  inner block or one written later - stands in a variable declared beside the view, `p_array` for `p` (#3870). A
  view given another view takes over its array as a second `std::shared_ptr`; `stackalloc` that is one side of a
  choice is a new array. A read-only view of constants written down in the source is made of a `static constexpr
  std::array`, which a function may return a view of. A returned view of any other array the function made, a view
  assigned inside an expression that would take over another one's array, and a view a call may make of either of
  two such arrays are refused with `PLY1450`. What a called function writes counts as written there (#3884): a
  virtual call runs any override, a call through an interface any implementation, a function value any function the
  module makes a value of, a step of a sequence any function; a constructor that fills its own object replaces
  nothing. The array of a view that is an argument is held for the call, `lent_array`, where the call itself replaces
  it. A view a call returns of a field, a global or an element that is replaced while the view is in scope is refused
  with `PLY1450`, as the caller does not know which array it is.
- **Memories in C++.** A memory may outlive what its array was in, so it is no `std::span` but `PlyMemory<T>`, or
  `PlyMemory<const T>`: the first element, the length and a `std::shared_ptr` to the array (#3894). An array a memory
  is made of is held by a `std::shared_ptr`; a slice and a memory of a memory share the same one, and a function may
  return a memory of an array it made. A span of a memory is a `std::span`, for which the memory is what an array is
  for any other view. A memory that ends where it is made, `a.AsMemory(1).ToArray()`, is a `std::span` as well, and one
  of a constant table shares nothing. A caller gives a memory a `std::shared_ptr` of a vector, which it then shares,
  or a vector or a `std::span`, which the caller has to keep.
- **Endian access.** `LoadLittle`, `LoadBig`, `StoreLittle` and `StoreBig` take a view of bytes
  wherever they take a `u8[]`. On a view, a value outside it traps with `ArgumentOutOfRange`, as
  `BinaryPrimitives` on a span throws.

- **Volatile views.** `volatile span<T>` and `volatile readonly span<T>` (#146), like `volatile T*`
  in C: every load and store through one is a volatile access of its elements. The optimizer never
  removes, merges, duplicates or moves one across another access of the same elements or across another
  volatile access, and the effect summary records it as a read and a write
  ([ADR 0012](../adr/0012-ir-effect-model.md)). A plain view passes where a volatile one is expected;
  `ViewOf` and `Slice` may add the qualifier, never drop it. The verifier refuses what would break single
  accesses at the source's width: a bulk operation (`ViewCopy`, `ViewTryCopy`, `ViewFill`, `ViewEqual`,
  `ViewToArray`) on a volatile view and a view or pointer made from one without the qualifier are
  `PLY4024`; a `Reinterpret`, `PointerCast` or endian load or store that reads the elements at another
  width is `PLY4023`. A pointer is volatile the same way (`volatile i32*`). C# writes each access with
  `Volatile.Read`/`Volatile.Write` (below), C++ a span of volatile elements (`std::span<volatile T>`,
  `PlySpan<volatile T>` on C++17). Rust calls `ply_volatile_get`/`ply_volatile_set`, which check the index
  and then call `core::ptr::read_volatile`/`write_volatile` in the crate's only unsafe blocks, each use a line
  of the unsafe ledger; like a mutable overlay it needs `--allow-unsafe` and is `PLY1567` without (#2048).
  The JVM calls `getVolatile`/`setVolatile` of the view, which call those of a static final `VarHandle` per array type, from Java 9 on
  (`PLY3151` on `jvm/8`, #2049); there every access to a view is a call of
  [a short method of its class](../architecture/BACKENDS.md#views-in-the-jvm-backend) (#3279), an endian one
  of a method that reads or writes [the whole word](integer-operations.md#jvm) of its array (#3062). MSIL reaches the element by `ldelema` and reads or writes it with
  `volatile. ldind`/`volatile. stind` (#2050). JavaScript calls `Atomics.load`/`Atomics.store` on an integer
  typed array from ES2017 (64-bit elements from ES2020); a floating-point element and an older profile stay
  `PLY1152` (#2051). Every one of them checks the index as a plain access does. Python, Perl, Batch and
  VBScript have no volatile access and refuse each volatile type by name, rather than write plain accesses
  their runtimes may merge or hoist. C++'s `p[i]++` through a volatile pointer, on its own as a statement,
  is one volatile read and one volatile write; one whose value is used is a block value that reads once into
  a temporary, writes the stepped value once and yields the old or the new value, the index evaluated once
  (#2047).

## Operations

| IR | Arguments | Trap |
| --- | --- | --- |
| `ViewOf` | `(source)`, `(source, start)`, `(source, start, length)` of an array, a view or a memory: a view, or a memory of an array or a memory | `ArgumentOutOfRange` outside the source |
| `Slice` | `(view, start)`, `(view, start, length)`, of a memory too | `ArgumentOutOfRange` outside the view |
| `ViewLength` | `(view)`, of a memory too | — |
| element load and store | `IrArrayLoad`, `IrStore`, `IrStep` on a view | `IndexOutOfRange` |
| `StackAlloc` | `(length)` | `IntegerOverflow` when negative |
| `ViewCopy` | `(source, target)` | `ArgumentOutOfRange` for a shorter target, before anything is copied |
| `ViewTryCopy` | `(source, target)` | none: false, and nothing is copied |
| `ViewFill` | `(view, value)` | — |
| `ViewEqual` | `(a, b)` | — |
| `ViewToArray` | `(view)`, of a memory too | — |
| `Reinterpret` | `(view)` | — |

## C# frontend

`CSharpViewApi` is the table the lowering reads and the tests check:

| C# | IR |
| --- | --- |
| `Span<T>`, `ReadOnlySpan<T>` of `sbyte` … `double` | the view types (`char` waits for strings, #1314) |
| an array converted to a span, a span to a read-only span | `ViewOf` |
| a cast to a span or a memory, `(ReadOnlySpan<T>)array`, `(ReadOnlySpan<T>)[a, b]`, `(ReadOnlySpan<T>)Table` (#3403) | what the conversion without the cast is |
| a `static readonly` table of constants converted to a read-only span or memory, `Table.AsSpan(…)` where one is expected, `Table.CopyTo(span)`, `Table.ToArray()`, `BinaryPrimitives.Read…(Table)` (#3080) | `ViewOf` of the constant table: it stays a constant, and no array is made for it |
| `default`, `default(T)`, `null`, `new()`, `T.Empty` as a span or a memory (#3128) | `ViewOf` of an array of no elements, as `[]` |
| `"RIFF"u8`, also joined with `+`, as a value (#3128) | `ViewOf` of a constant table, one per text: `Utf8_RIFF`, or `Utf8_2`, the number of the table, for more than 16 bytes, for other characters than ASCII letters and digits and for a text that differs from another in case alone |
| `"RIFF"u8.ToArray()` | `ArrayOf` of the bytes; the value of a `static readonly byte[]` is a constant table |
| `array.AsSpan()`, `AsSpan(start)`, `AsSpan(start, length)`, `new Span<T>(array[, start, length])` | `ViewOf` |
| `.Slice(a)`, `.Slice(a, n)`, `v[a..b]`, `v[..b]`, `v[a..]`, `v[^n..]`, `v[a..^n]` | `Slice` (an end from the end needs a view in a variable; a start that is more than a variable is evaluated once into a temporary, #4526) |
| `array[a..b]` | `ViewToArray` of the slice: C# copies |
| `v[i]`, `v[^n]`, `.Length`, `.IsEmpty`, `foreach` | element load and store, `ViewLength` |
| `stackalloc T[n]` into a span | `StackAlloc` |
| `stackalloc T[] { … }`, `stackalloc T[n] { … }`, `stackalloc[] { … }` into a span (#3895) | `ViewOf` of an `ArrayOf` of the values, as `[ … ]` |
| `CopyTo`, `TryCopyTo`, `Fill`, `Clear`, `SequenceEqual`, `ToArray` | `ViewCopy`, `ViewTryCopy`, `ViewFill`, `ViewEqual`, `ViewToArray` |
| `v.StartsWith(p)`, `v.EndsWith(p)` of two views or arrays (#3454) | `ViewLength(v) >= ViewLength(p)`, then `ViewEqual` of that part of `v` and `p`; the length of a table and of an array of constants is a constant; an operand that is not the same when read again is held in a temporary. The overloads of one value and of a comparer are refused |
| `IndexOf(value)`, `IndexOf(span)`, `LastIndexOf(value)`, `IndexOfAny(a, b)`, `IndexOfAnyExcept(value)`, `Contains(value)`, `CommonPrefixLength(span)` of integers (#3933) | a call of a private function of the module, one per member and element type, `IndexOfByte(span, value)`: a loop from the front or from the back. An empty run is found at 0. Floating-point numbers, a comparer and the overloads that take a set of values are refused |
| `v.Reverse()` as a statement (#3932) | a loop that swaps the two ends, as for an array and a list; refused on a part in an `async` method or an iterator |
| `MemoryMarshal.Cast<TFrom, TTo>`, `AsBytes` into a read-only span | `Reinterpret` |
| `MemoryMarshal.Read<T>`, `Write<T>` of a number of more than one byte; `BinaryPrimitives.Read…`/`Write…` on any span of bytes | `LoadLittle`, `StoreLittle`, … |
| `Memory<T>`, `ReadOnlyMemory<T>` of the same number types as locals, parameters, results and fields of a class or a record class | the memory types |
| an array that may be `null`, made a span or a memory in one of these ways (#4427) | the empty view of .NET, `a == null ? ViewOf([]) : ViewOf(a)`, so that a view that is returned is of no array made for it; `a.AsSpan(1)` of it lies outside. Where no `null` can arrive nothing is added |
| `array.AsMemory()`, `AsMemory(start)`, `AsMemory(start, length)`, `new Memory<T>(array[, start, length])`, an array converted to a memory, a memory to a read-only one | `ViewOf` |
| `m.Span`, `m.Slice(a)`, `m.Slice(a, n)`, `m.Length`, `m.IsEmpty`, `m.ToArray()` | `ViewOf` as a span, `Slice`, `ViewLength`, `ViewToArray` |

The frontend refuses each of these with `PLY1002`, naming it: `MemoryMarshal.GetReference`,
`CreateSpan` and `CreateReadOnlySpan`; a `ref` local; `==` and `!=` of two spans, which compare addresses; a span of anything but a number; `stackalloc`
with an initializer into a pointer; `MemoryMarshal.Cast` and `AsBytes` into a writable span; a cast to a span by an operator the source declares; and any member of the span types the table does not
list, such as `MemoryExtensions.Sort`; a member of the memory types the table does not list, such as
`Memory<T>.CopyTo`; a memory field of a generic record and a static memory field. A `[SkipLocalsInit]` method needs unsafe code, which the
compiler refuses (`PLY1000`).

## JavaScript frontend

| JavaScript | IR |
| --- | --- |
| `typed.subarray(begin[, end])` | `Slice` or `ViewOf` at positions clamped as ECMA-262 §23.2.3.29 clamps them |
| `typed.slice(begin[, end])` | `ViewToArray` of that slice: a copy |
| `target.set(source[, offset])` | `ViewCopy` into the slice from `offset`, the `RangeError` of a source that does not fit; a source Array of the element type is copied through its view, a list through a copy of it (#2653) |
| `typed.fill(value[, start[, end]])` | `ViewFill` of the clamped part |
| `.length`, element access of a view | `ViewLength`, element load and store |
| `new DataView(v.buffer, v.byteOffset, v.byteLength)` of a view | the endian loads and stores on the view |
| `for (const x of v)` over a typed array or a view | a loop over the elements by index |
| a view stored into a field of a class | a memory |

A position is clamped by explicit arithmetic: `p < 0 ? Max(length + p, 0) : Min(p, length)`, and an
end before the begin leaves nothing. The exact slice of the IR then never traps where JavaScript does
not, so `subarray(13, 17)` of 16 bytes has length 3 in C# as well. A position that is no proven
integer is truncated as a double, and a NaN becomes 0. `subarray` and `slice` read their array and
positions more than once, so each has to be a variable, a constant or arithmetic of them.

The frontend refuses each of these with `PLY1102`: `new Uint32Array(b.buffer, …)`, which reads in the
host's byte order and needs an aligned offset; `b.buffer` used other than in the `DataView` form;
`new DataView(v.buffer)` of a view, which would see the whole buffer; and a view of a plain `Array`.
A view escapes when it is stored into a field of a class: the field is a memory, and so is the variable the
stored view is read from, and every view that reaches the same place. A view that stays in its function is
a span. A view kept in a field has to be made of a typed array or of a memory where it is stored - a
conditional between two views is refused with `PLY1102`.
A variable that holds a view and passes it to a constructor, a method or a function that keeps the
parameter in a field is that memory from where the view is made (#2851), so a write through the field is
seen by the array. A constructor or a function the module exports takes the memory of what it is given, a
typed array as the memory of all of it. A second name of the view (`const t = s`), a view of a view, and
a parameter an exported constructor hands on to `super` or to a local first are still refused with
`PLY1102`, and the Rust backend, which has no memory type, refuses the field with `PLY1550`.
A typed array and a view of the same elements that reach one place - a parameter, a variable, the arms of
a conditional - make it a view, and the typed array goes in as the view of all of it (#2757): a write
through the parameter is seen by the array, as it is in node, and no copy is made. A parameter JSDoc
states as `uint8[]` and its kin is a view where a view of the stated elements reaches it. Two views that
reach one place join what they view, whichever comes first. An array or a view that may be `null`
where a view is expected makes the place an optional memory, which traps on a read where it holds none, as
node throws there (#2848, [ADR 0305](../adr/0305-optional-memory.md)); `Array.from`, a spread, `slice`, `subarray`
and `fill` of it work on the memory it holds and trap the same way (#3842), and so do `set` of it and a `set` from
it (#4792); a method traps before its arguments run. A whole typed array that may be `null` is measured first where
nothing else of the method measures it, so `set`, `fill` and `slice` trap on `null` before their arguments run, also in
a target whose view of `null` is empty (#4897). An array that may be `undefined`
there is refused with `PLY1102`, and so is a view that genuinely shares a buffer with another, as two
views over one `ArrayBuffer` do. A view passed where the function only reads an array of its elements is
the `ViewToArray` copy of them at the call (#2839), unless the copy could be told from the view (#2675): something
the call runs - the function, what it calls, an argument evaluated later - may write the array the view is of, or
the function keeps the parameter past the call, as a closure that may run later, a generator or an async function
does. The import follows which arrays each function writes and returns through its parameters, the fields by their
key, the variables of the module and the arrays other arrays hold, and through the calls of the file. Typed arrays
and a `DataView` over one made `ArrayBuffer` are one memory there, whatever their elements (#2926), and `o[key]` is the field the key names, or any field of the
class where the key is known only at run time (#2955). A function of
the module then takes the view itself, in a copy of it for views. A member of a class, and a function that keeps the
parameter, has no such copy, and the call is refused with `PLY1102`. Two arrays a caller from outside passes, or
stores into two fields, are taken as two, as for an Array copied at the boundary (#2431).
The other copies of a call - a typed array into a list (#2431), a list into an array (#2453), rows (#2759), an array of
narrower numbers into one of wider ones (#2519) - are not taken either where the function keeps the parameter past the
call (#3787), as a closure that runs later would miss what the caller writes into its array by then, or where something
the call runs may write the array (#4845): the call is refused with `PLY1102`. A parameter or a local of the closure's own of that name captures nothing.
A view that escapes into a variable of the module or a closure is not imported yet. `for…of` over
a plain `Array` is refused.

Views in an array literal passed where JSDoc states an array of typed arrays (`uint8[][]`) are `ViewToArray` copies as
well where the function only reads the rows, in place or handed on (#3131); among rows that are lists, a typed array is
the list of its elements. Each view is copied under the rule for a view passed alone (#2675): where something the call
runs may write the array it is of, the call is refused with `PLY1102`, and so is one of a function that reads the rows in
a function of its own. Rows have no copy of the function for views.

## C# backend

| IR | `net2.0` … `netstandard2.0` | `netstandard2.1` and later |
| --- | --- | --- |
| the view types | `global::System.ArraySegment<T>` | `Span<T>`, `ReadOnlySpan<T>` |
| the memory types | `global::System.ArraySegment<T>`; a field starts as the segment of an empty array | `Memory<T>`, `ReadOnlyMemory<T>` |
| `ViewOf`, `Slice` | `new ArraySegment<T>(a)`, helpers `ViewOf`, `ViewFrom`, `Slice`, `SliceFrom` throwing `ArgumentOutOfRangeException`; the span of a memory is the segment | `MemoryExtensions.AsSpan(a, s, n)`, `MemoryExtensions.AsMemory(a, s, n)`, `v.Slice(s, n)`, `m.Span` |
| `ViewLength` | `v.Count` | `v.Length` |
| element load, store, step | helpers `ViewGet`, `ViewSet<T>`, `v.Array[ViewIndex(v, i)]`, throwing `IndexOutOfRangeException` | the indexer |
| `StackAlloc` | `new ArraySegment<T>(new T[n])` | `stackalloc T[n]` for a constant length below 1024 bytes outside every loop, `new T[n]` otherwise |
| `ViewCopy`, `ViewTryCopy`, `ViewFill`, `ViewEqual`, `ViewToArray` | helpers (`Array.Copy` handles the overlap, `EqualityComparer<T>.Default` compares) | `CopyTo`, `TryCopyTo`, `Fill`, `MemoryExtensions.SequenceEqual`, `ToArray` |
| `Reinterpret` | helper `ViewCast<TFrom, TTo>`: a copy through `Buffer.BlockCopy` | `MemoryMarshal.Cast<TFrom, TTo>` |
| endian loads and stores on a view | helpers `LoadView`, `StoreView` | `BinaryPrimitives.Read…(v.Slice(i))`; a store through helper `StoreSpan`, which evaluates the value before it checks |
| element load and store on a volatile view | `Thread.VolatileRead(ref v.Array[ViewIndex(v, i)])` and `Thread.VolatileWrite` up to `net3.5`, `Volatile.Read` and `Volatile.Write` from `net4.6` on | `Volatile.Read(ref v[i])`, `Volatile.Write(ref v[i], x)`; a read-only span through `MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(v), v.Length)[i]` |

`Span<T>`, `MemoryExtensions`, `MemoryMarshal` and `BinaryPrimitives` are part of .NET Standard 2.1
and absent from its 2.0 (the reference assemblies, checked on 2026-11-14). Every C# profile from C# 8
on has `stackalloc` inside an expression. No form leaves `stackalloc` with a length it cannot prove
non-negative: .NET 10 ends the process on `stackalloc int[-1]` instead of throwing.

## JavaScript backend

| IR | Element type in a plain array (ES5 without `--typed-arrays`; 64-bit integers below ES2020) | Element type in a typed array |
| --- | --- | --- |
| the view types, the memory types | an object `{ a, o, n }`: the array, the first element, the length; a field starts as `$vobj([])` | the `subarray` of the typed array; a field starts as an empty typed array |
| `ViewOf`, `Slice` | `$vobj`, `$vsub` | `$slice`, which checks the range first: `subarray` would clamp silently |
| element load and store | `$vget`, `$vset`, `$vix` | `$get`, `$set` |
| `StackAlloc` | `$vobj($new($len(n), 0))` | `new Int32Array($len(n))` and its kin |
| `ViewCopy`, `ViewTryCopy` | `$vcopyo`, `$vtrycopyo`: the direction chosen for an overlap | `$vcopy`, `$vtrycopy`: `target.set(source)`, which clones an overlapping source |
| `ViewFill` | `$vfillo` | `.fill`, or `$fill` |
| `ViewEqual` | `$vequalo`, also on `{ hi, lo }` | `$vequal`: `x === y \|\| (x !== x && y !== y)` |
| `ViewToArray` | `$vtoarrayo` | `$vtoarray`: `slice()` of an `Array` a caller passed for a JSDoc `T[]` nothing in the file decides (#1404), `new a.constructor(a)` of a typed array |
| `Reinterpret` | `$vcasto` between integers of up to 32 bits; anything else is `PLY1152` | `$vcast`, through a `DataView` with little-endian `get`/`set`: never `new Uint32Array(buffer, offset)` |
| endian loads and stores on a view | the byte helpers of the arrays at the place `$vat` checked | `$vdv(v, i, size).getUint32(0, little)`, `$vstore(…, "setUint32")` |

A trap is the `RangeError` of its message: `argument out of range`, `index out of range`,
`integer overflow`.

## Known differences

- Below .NET Standard 2.1 a memory is the same `ArraySegment<T>` as a span; nothing in the IR can tell
  them apart. An auto-property of a memory type that no constructor writes is `default(ArraySegment<T>)`
  at `net3.5`, whose array is `null`: slicing it throws `ArgumentNullException` where .NET slices an empty
  memory. A field is given an empty segment and has no such difference.
