# ADR 0011 — Logical types survive lowering as a tag on the IR type

Area: foundation

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-05 |
| Issue | [#1996](https://github.com/Hawkynt/Polypiler/issues/1996) |
| Requirements | [ADR 0300](0300-static-types-first.md) (the join keeps kinds a program can tell apart) |

## Question

`IrType` says how a value is stored and computed: its kind and width. Several source types share a
representation and differ in what a program can observe:

- Visual Basic's `Currency` is an `i64` of ten-thousandths and `Date` an `f64` of days since
  1899-12-30 (`VbaLowerer.CurrencyDate.cs`). `VarType` is 6 and 7, `TypeName` says `Currency` and
  `Date`, `CStr` writes four decimals at most and a date.
- C#'s `char` is a `u16` that C# writes as a character and overloads apart from `ushort`.
- Python's `bool` is an `int`, JavaScript's Number is every numeric type, C#'s `decimal` has its own
  scale rules.

Once lowered, nothing tells a `Currency` from a `Long` of the same bits. Every frontend and backend
re-derives it, and the ADR 0300 fixed point joins a `Currency` and an `i64` into one `i64`, after
which `VarType` is wrong. How does the IR keep the type a program observes?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. A logical tag on `IrType`, part of its identity | `IrType` gains `Logical` (none by default). `i64` and `i64 as Currency` are different types with one representation. Operations compute on the representation; a change of logical type is an explicit `IrConvert`. | Equality still means "the same type", so joins, the verifier and backends see the difference for free. Every place that compares a type to `IrType.I64` treats a tagged one as another type: those places use `Representation` where only the bits matter. |
| B. A tag beside `IrType`, outside its identity | An annotation on locals, fields and results. | Cheap, but `==` ignores it: the join, the verifier and the backends must each remember to look, which is the defect we have now. |
| C. A new IR kind per logical type | `IrTypeKind.Currency`, `Date`, `Char`. | Every switch over the kinds needs new arms in ~500 files; the arithmetic of the representation has to be restated per kind. |
| D. Adopt `RepresentationBinding` of `Polypiler.Core.Types` | Its five layers (semantic, minimum bits, storage, execution, ABI) per `TypeId`. | `Polypiler.Core.IR` does not reference `Polypiler.Core.Types`; nothing outside the module uses the binding; the IR would carry four layers it has no use for. |

## Decision

Option A.

1. `IrType` gains `Logical`, an `IrLogicalType?` (a closed enum: `Currency`, `Date`, `Char` to start),
   `null` meaning the representation is the logical type. It is part of equality and of the text the
   IR writes (`i64'Currency`), and `IrModuleFormat` stores it.
2. `IrType.Representation` is the type without its tag. Operators, intrinsics and the interpreter
   work on the representation; their result has no tag unless the operation says otherwise.
3. The verifier accepts a value of one logical type where another is expected only through an
   explicit `IrConvert` (a retag, which changes no bits) or a conversion the frontend writes.
4. The ADR 0300 join keeps two logical types apart: `Currency` and `i64` reach a union (or a
   variant), never one `i64`. A variant's tag (`IrVariantTag.Currency`, `.Date`) is the logical type
   the value carried.
5. Backends emit the target type of the representation unless their profile has a type of the
   logical one (C#'s `char`); no golden translation changes by this decision alone.
6. `RepresentationBinding` is removed with its tests and the `TypeRegistrySteps` acceptance steps:
   nothing uses it, and this decision covers what it was for. `TypeDescriptor` stays the frontends'
   vocabulary.

7. **Two steps, never one.** About 880 comparisons `== IrType.X` outside the tests would silently
   fail for a tagged type and fall into their else-branch. The first change adds `Logical` and
   `Representation` and switches every comparison that only cares about the bits, outside the
   frontends, to the representation (`type.Representation == IrType.I64`, or one helper), with no
   change of behaviour, before any producer writes a tag. The producers come in a second change.
8. **Where the tag is honoured, not stripped:**
   - the element identity of a variant and a union: `IrVariantOf` and `IrUnionOf` keep the logical
     type as the element (`IrVariantTag.Currency`, `.Date`), so `VarType`, `TypeName` and `typeof`
     read it; a `Currency` in a variant never comes back as a `Long` or a `Double`;
   - printing and formatting, in the interpreter as in every backend's runtime;
   - conversions: a change of logical type is a conversion the frontend writes or a retag;
   - emitted declarations, where the profile has a type of the logical one.
9. **Every backend.** The Visual Basic `Currency` and `Date` oracle rows run through every backend,
   not C# alone. A backend that cannot keep the tag emits a helper that formats by it, or refuses the
   module; it never prints the plain number.
10. **The interpreter** computes on the representation and formats a tagged value by its tag.

## Consequences

- First users: VBA/VBScript `Currency` and `Date` (variables, arrays, fields, returns, variants),
  then C# `char`. Python's `bool` and C#'s `decimal` follow under their own issues.
- The comparisons of the representation move in one mechanical change ahead of every producer
  (decision 7); a later producer only has to honour the tag where decision 8 says so.
- The acceptance rows are the Excel/VBA oracle's: `VarType` 6 and 7 and the printed text of a
  `Currency` and a `Date` after a variant, an array element and a function return.
