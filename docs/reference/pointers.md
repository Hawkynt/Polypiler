# Pointers

A pointer of the IR is a *bounded* pointer: a region of memory and a byte offset in it. Pre-`Span` C# walks
memory with `byte*`, `fixed` and `*(uint*)(p + i)`; a pointer that stays inside the array it was taken from is
exactly a typed array and an index, which JavaScript has. The IR has such pointers (`IrTypeKind.Pointer`, #1331),
the C# frontend imports the unsafe subset of C#, the C# backend keeps it unsafe code in every profile, the
JavaScript backend lowers it to a region and an offset in every profile and the Go backend to a slice and a position.
Whatever means a machine address is refused.
Related: [repository README](../../README.md) · [views](views.md) · [exceptions](exceptions.md) ·
[IR and analysis](../architecture/IR.md).

## Semantics

- **Type.** `T*` over a number type, from `i8` to `f64`, or `void*` (`IrType.Pointer`). A pointer is a local or a
  parameter, never a result, a field, a global, a constant, an element of an array or a variable of a lambda: the
  verifier reports "a pointer is stored outside the stack".
- **Region.** The array a pin names (the whole of it, also for a pin of one element), the view a pin names (only the
  view), the memory of a `stackalloc`, or the one element a local whose address is taken lives in from then on.
  Forming a pointer is never checked - one past the end, or before the start, as C does. A load or a store checks
  that all its bytes lie in the region and traps with `IndexOutOfRange` otherwise; through the null pointer it
  traps with `NullReference`.
- **Arithmetic** scales by the size of the element: `p + 1` on `i32*` moves 4 bytes; `q - p` is the number of
  elements between them as an `i64` (5 for the elements 2 and 7 of one array, -5 the other way round). Nothing is
  counted, read or written through `void*`.
- **Reinterpretation.** `(U*)p` reads and writes the same bytes as another type, the lowest byte first on every
  host, with no alignment: `*(uint*)(p + 1)` of the bytes 0 to 15 is 67305985.
- **Null.** `fixed` over `null` or an empty array or view gives the null pointer (`EmptyIsNull()` is true in .NET
  too); `fixed` of `&a[i]` traps with `NullReference` for a null array and `IndexOutOfRange` for an element that is
  not there.
- **Comparison** of pointers into two regions: equality is false; an ordering and a difference trap with
  `InvalidOperation` - C# compares the addresses, whose order is no value any target reproduces.
- **stackalloc** into a pointer gives zeros and is valid until the function returns; a negative length traps with
  `IntegerOverflow`.
- **Lifetime.** A pointer never outlives the block of its pin or of the local it points into: a pointer variable of
  an outer block is assigned no pointer into an inner one ("a pointer outlives the block of its region"). The
  pinned variable itself is never assigned, as C# makes a `fixed` variable read-only. An iterator function
  ([lazy sequences](sequences.md)) holds no pointer at all - no parameter, local or value - since its locals
  live across a `yield`, where the region of a pin or of a local is no longer held ("a pointer in an iterator
  function").
- **Undefined in C#.** Out-of-bounds access is undefined behaviour in C#; the IR defines it as a trap (a
  refinement), JavaScript reproduces the trap, and the C# backend writes raw pointers without a check. The
  differential tests compare .NET only on calls in bounds.

## Operations

| IR | Arguments | Result | Trap |
| --- | --- | --- | --- |
| `Pin` | `(array or view)`, `(array or view, i)`; only the initializer of a declaration | `T*` | `NullReference`, `IndexOutOfRange` for `(…, i)` |
| `AddressOf` | `(x)` of a local of a number type no lambda captures | `T*` | — |
| `StackAlloc` | `(n)`; only the initializer of a declaration | `T*` | `IntegerOverflow` when negative |
| `PointerAdd` | `(T*, i32)` | `T*` | — |
| `PointerDifference` | `(T*, T*)` | `i64` | `InvalidOperation` across regions |
| `PointerEqual`, `PointerNotEqual` | `(T*, T*)` | `bool` | — |
| `PointerLess`, `PointerLessOrEqual`, `PointerGreater`, `PointerGreaterOrEqual` | `(T*, T*)` | `bool` | `InvalidOperation` across regions |
| `PointerLoad` | `(T*)` | `T` | `NullReference`, `IndexOutOfRange` |
| `PointerStore` | `(T*, T)`, the value evaluated first | — | `NullReference`, `IndexOutOfRange` |
| `PointerCast` | `(T*)` | `U*` | — |
| `IrNull` of `T*` | — | the null pointer | — |

`sizeof` of a number type is the constant C# folds it to. The traps are thrown as their classes of
[exceptions](exceptions.md): `IndexOutOfRangeException`, `NullReferenceException` and `ArithmeticException`.

## C# frontend

`CSharpPointerApi` is the construct table the tests check against the fixtures (`tests/fixtures/prototype/pointers`):

| C# | IR |
| --- | --- |
| `unsafe` classes, methods, constructors, properties, fields and blocks, static or of an object | the context of the pointers |
| `byte*` … `double*`, `void*` | the pointer types |
| `fixed (T* p = a)`, `fixed (T* p = &a[i])`, `fixed (T* p = span)`, several declarators, `fixed (void* v = a)` | a block that declares `p` with `Pin` and holds the body |
| `&x` of a local or a parameter | `AddressOf` |
| `&p[i]`, `&*p` of a pointer | `PointerAdd`, and `p` itself: nothing is read |
| `*p`, `p[i]` as a value and as the target of `=`, `+=`, … | `PointerLoad`, `PointerStore` of `PointerAdd` |
| `p + n`, `n + p`, `p - n`, `p++`, `p--`, `p += n`, `p -= n` as statements | `PointerAdd` |
| `*p++ = v`, `x = *p++`, `f(*p++, *q++)`: a step whose value is used | the access through `p`, then the step as a statement; in front of the statement, the old pointer in a variable where it is needed, when the expression names `p` again or is a condition or returned |
| `p - q` | `PointerDifference` |
| `==`, `!=`, `<`, `<=`, `>`, `>=`, `p == null` | the comparisons; the compiler's `void*` conversion of both sides is left out |
| `(U*)p`, the conversion to `void*` | `PointerCast` |
| `sizeof(long)` | the constant 8 |
| `T* p = stackalloc T[n]` | `StackAlloc` into a pointer |

Refused with `PLY1002`, naming the construct: a cast between a pointer and an integer, `(byte*)0x1000`, `(long)p`,
`(ulong)p` - the value is a machine address, which no target reproduces; `nint`/`IntPtr` (and so their arithmetic
with pointers); `delegate*`; `char*`, `bool*` and a pointer to a struct; a pointer in a field, an array, a lambda
or a local function, returned, or as a parameter of a member another module can call - a public or protected method
or constructor - or of a primary constructor; a pointer kept after its `fixed` block or the
local it points into; a pointer in an iterator method, even in an `unsafe` block between two `yield`s; a step of a
pointer whose value is used where C# takes it only sometimes (`c && *p++ == 0`), in the condition of a `for`, in the
length of an array, behind something that reads the same pointer (`p[0] + *p++`) or, in a `try`, behind something
that may trap; a conditional of pointers;
`[SkipLocalsInit]`, which would leave `stackalloc` unspecified; `Unsafe`, `GCHandle` and `Marshal` members as
members of the library. `->` and `fixed` buffers wait for layouts (#1332), `fixed (char* p = s)` for strings as
memory (#123).

## C# backend

Unsafe code exists since C# 1 in every framework, so every profile from `net2.0` to `net10.0` writes one form:

| IR | C# |
| --- | --- |
| the pointer types | `T*`, `void*` |
| `Pin` of an array, an element | `fixed (T* p = a)`, `fixed (T* p = &a[i])` around the rest of the block |
| `Pin` of a view | `fixed (T* p = span)` from `netstandard2.1` on; below, `fixed (T* pPinned = segment.Array) { T* p = segment.Count == 0 ? null : pPinned + segment.Offset; … }` |
| `StackAlloc` into a pointer | `T* p = stackalloc T[n];` for a constant length from 1 to fewer than 1024 bytes outside every loop; `fixed (T* p = new T[n == 0 ? 1 : n])` around the rest of the block otherwise, the length held in a local of its own when it is no local |
| `AddressOf`, `PointerLoad`, `PointerStore`, `PointerAdd`, `PointerDifference`, comparisons, `PointerCast` | `&x`, `*p` or `p[i]`, `*p = v`, `p + n`, `p - q`, `==` …, `(U*)p`; to `void*` without a cast |

A pinned variable the IR assigns is a copy of the `fixed` one, which C# makes read-only. Every method and
constructor that holds pointer code is declared `unsafe` - no class, and no other member, so a property whose
accessor holds some does not compile yet (#3720) - and the header says that the project compiling the file must set
`AllowUnsafeBlocks`. No bounds check is written. Two rows of the capability table, `CSharpFeature.UnsafeCode` and
`CSharpFeature.StackAllocPointer` from C# 1, let a profile without unsafe code refuse a module with pointers with
`PLY1053` and one without `stackalloc` into a pointer pin an array instead; no profile of today lacks either.

## JavaScript backend

JavaScript has no pointers (capability row `*p, a pointer`, never written, replaced by "view and index" at every level). A pointer is a
region and a byte offset:

| IR | every profile |
| --- | --- |
| a pointer in its function | two variables, `p` (the region) and `p$o` (the offset in bytes) |
| a pointer passed to a function | the array `[region, offset]`, which the function takes apart first |
| region | `{ a, o, n, s, k }`: the array - a typed array, or a plain one where the profile keeps the type so (ES5 without `--typed-arrays`; 64-bit integers below ES2020, as halves) - the first element, the number of elements, their size and their kind as a `DataView` names it; the null pointer is `null` |
| `Pin` | `$pin`, `$pinat` of an array or a typed view; `$pinv`, `$pinatv` of a view over a plain array |
| `AddressOf(x)` | `x` lives in `[x]`, or in a one-element typed array, from its declaration on |
| `StackAlloc` | the region of a new array of zeros, `$len` checking the length |
| `PointerLoad`, `PointerStore` | `$pget`, `$pset`: checked; the element directly where the kind is the region's and the offset aligned, the bytes otherwise |
| `PointerLoad` through a cast, every region typed (ES2020, ES2022) | `$pdv(p, p$o + at, 4).getUint32(0, true)`: a `DataView`, little-endian, unaligned - never `new Uint32Array(buffer, offset)` |
| reinterpretation in a plain array | the bytes of the elements, lowest first (`$bits32`, `$bits64`, `$float32`, `$float64` for floating-point elements) |
| `PointerDifference`, comparisons | `$pcmp`, `$peq`: the byte in the array's memory, across two regions an `ArithmeticError` |

A trap is the error of its class: `IndexOutOfRangeError` ("index out of range"), a `TypeError` ("null reference") -
JavaScript's own class of a null reference - for the null pointer, `ArithmeticError` ("invalid operation") for an
ordering across regions. No profile refuses a pointer operation (`PLY1152`).

## Go backend

Go has pointers, but none that is moved. Before anything else of the backend runs, the pointers of a module become the
arrays and views they point into and a position in them, counted in elements (#3696); no package uses `unsafe`:

| IR | Go |
| --- | --- |
| a pointer that is never moved | the slice it points into, `a[i]` |
| one that is moved, in one region | that slice and an `int32`, `a[p]`, `p++` |
| one that moves between regions, or may be null and something else | a slice and a position of its own, `q`, `qAt` |
| a pointer parameter | `p []int16, pAt int32`; no position where every call passes the start of a region. The function is not exported, except one that takes a pointer from outside, which has both |
| `Pin` of an array or a view; of an element | nothing, or a variable where the source is no variable or is assigned; `_ = a[i]` where nothing reads the element |
| `StackAlloc` | `make([]T, n)` |
| `AddressOf(x)` | `x` itself where the pointer is only read and written through; `x` lives in a slice of one element, `xCell`, where it is passed on, kept or moved |
| `PointerLoad`, `PointerStore` of a wider number in bytes | `binary.LittleEndian.Uint32(d[p:])`, `binary.LittleEndian.PutUint32(d[p:], v)` |
| of another number of the same width | the bits converted, `math.Float32frombits(uint32(a[p]))` |
| `PointerDifference`, comparisons | of the positions; of two arrays, first whether they are one |
| `p == null` | `len(p) == 0`, with the position where there is one; `false` for the address of a variable and memory nothing else goes into |

An access outside panics with Go's own `index out of range`; an ordering or a difference across two arrays with
`invalid operation`. Refused with `PLY2151`, naming the function: a pointer of a narrower or wider type into an array
that is not of bytes, one pointer into arrays of two element types, or into a view and an array that may be `null`; a
comparison across two views, which have no identity; a store into a read-only view; a pointer parameter of a virtual
method, of a function used as a value or of a foreign function; volatile memory.

## Known differences

- In Go an access through the null pointer of an empty array panics with `index out of range`, as an element of a
  `null` array does; a module with a clause that tells the two exceptions apart is `PLY2160` where the array of a `fixed` may be `null`
  or empty. A wide access past the end of a view panics with `argument out of range`. A position is an `int32`: one moved by 2^31 elements or more wraps. A variable
  that may be null and is given a `stackalloc` of no elements equals `null`, as it does in .NET.

- `stackalloc` of no elements is a pointer to no elements, not `null`, in the IR, in JavaScript and in C#: C# gives
  `null` both for `stackalloc T[0]` and for `fixed` of an empty array, so the C# backend pins an array of one
  element instead. Only an access out of bounds - undefined in C# - can tell the spare element.
- A pin of an element of a view keeps the pointer in the view in the IR and in JavaScript; in C# it reaches the
  whole array, which only an access out of bounds - undefined in C# - can tell.
