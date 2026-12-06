# References to storage

C#'s `ref`, `out` and `in`, `ref` locals, Visual Basic's `ByRef`, the MSIL byrefs and Perl's aliasing
of `@_` and `foreach`: a name for a place that another function or a later statement reads and writes.
The IR has them as a mode of a variable, second-class: a reference is bound to a place once and is
never a value ([ADR 0013](../adr/0013-storage-references.md)).
Related: [repository README](../../README.md) · [functions and closures](functions-and-closures.md) ·
[pointers](pointers.md) · [IR and analysis](../architecture/IR.md).

## The model

- **Mode.** `IrLocal.Mode` is `Value`, `Ref`, `Out` or `In`. A parameter with a mode other than
  `Value` is passed by reference; a local with one is a reference local.
- **Binding.** `IrRef(place)` turns a place into a reference. It stands only as the argument for a
  parameter passed by reference and as the initializer of a reference local. A place is a variable
  that is no reference, a global, an element of an array, a field of an object or of a place, an
  element of a list, or `IrRefLoad` of another reference, which passes that one on. The array, the
  index and the object are evaluated once, when the reference is bound, and checked there: `null`
  traps with `NullReference`, an index outside the array with `IndexOutOfRange`, as `ldelema` and
  `ldflda` do. An element of a list is checked again at every access, with the list's own
  `ArgumentOutOfRange`, because the list may have shrunk in between.
- **Access.** `IrRefLoad(r)` reads the place, `IrRefStore(r, value)` writes it. A field of a struct in
  the place is written with `IrFieldStore(IrRefLoad(r), field, value)`.
- **Aliasing.** Two references to one place see each other's writes. A value passed `in` is a
  variable of the call's own; a place passed `in` is a reference, and a write of the place by another
  path during the call is seen through it.

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrRef(place)` | the reference to a place | an argument for a `Ref`/`Out`/`In` parameter or the initializer of a reference local; the place is a place |
| `IrRefLoad(r)` | the value of the place `r` names | `r` is a reference |
| `IrRefStore(r, v)` | writes `v` to the place | `r` is `Ref` or `Out`, or a reference local that is not `In` |

## What the verifier refuses

A reference is never a value: it is not assigned, returned, stored, compared or captured, and it is
no parameter of a lambda or a method, of a function used as a value, an iterator or an async
function. A reference local is bound once and never rebound. An `In` reference is never written and
never passed on as `Ref` or `Out`. An `Out` parameter is written on every path before it is read and
before the function returns, by the rule of C#'s definite assignment.

## Effects and passes

A function reads and writes the place of its reference parameter as a `Referent`, which may be any
place of the program; a call puts the places of its arguments in its stead, so the effect query
reports the write to the caller's variable, element, field or global. Every pass that keeps a fact
about a variable - its constant, a copy of it, its range, its last read - leaves alone a variable a
reference is bound to (`IrReferences.Bound`). Inlining copies no function that uses references.

## Lowerings

- **The place form** (`ReferenceLegalization.PlaceForm`) replaces every reference local by its place:
  the parts of the place go into temporaries where the reference was declared, the place is checked
  there, and every read and write through the reference reads and writes the place.
- **The accessor box** (`ReferenceLegalization.Accessors`) turns a `Ref` or `Out` parameter into an
  object of two closures, `get` and `set`, and an `In` parameter into the `get` closure. A call binds
  its argument in a function it calls at once, which evaluates and checks the parts of the place where
  the argument stands; the caller's variable is captured and so shared.

Both are checked against the interpreter on the same modules, results and traps alike.

## Frontends and backends

No frontend produces references yet: the C# frontend takes `ref`, `out` and `in` in step 2 of
[#1997](https://github.com/Hawkynt/Polypiler/issues/1997), Perl its aliasing in step 3, Visual Basic
`ByRef` in [#2053](https://github.com/Hawkynt/Polypiler/issues/2053) and the MSIL byrefs in
[#2054](https://github.com/Hawkynt/Polypiler/issues/2054). Until then every backend refuses each
function that uses a reference, by name, rather than write a reference parameter as a value.
