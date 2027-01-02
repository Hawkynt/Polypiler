# ADR 0305 — An optional memory: a view a variable or a field keeps, or null

Area: de-dynamicization

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-24 |
| Issue | [#2848](https://github.com/Hawkynt/Polypiler/issues/2848) |
| Builds on | [ADR 0300](0300-static-types-first.md) (static types first) |

## Question

JavaScript code declares a typed array as `null` and assigns a view to it later:

```js
/** @type {Uint8Array} */
let message = null;
if (sm.length >= n) message = sm.subarray(0, sm.length - n);
```

The place holds a view of a typed array, or null. The IR's optional type took values (truth values,
numbers, structs) and references (arrays, objects, strings, collections, functions). A view is neither,
so the frontend refused the null. What type does the place get, and how does each target spell it?

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. Refuse | keep the refusal | `asymmetric/faest.js` and `asymmetric/cross.js` stay refused on this alone |
| B. A dynamic value | the place becomes a variant that holds a view or null | ADR 0300 puts the dynamic type last. Every read would test a tag that the program decides statically anyway |
| C. A copy | the view becomes an array of its own, which may be null | A write through the view, or into the array it views, would no longer reach the other: wrong wherever either is written |
| D. An optional memory | the optional type takes a memory as a value-like underlying type. A span stays out | It is static, keeps the aliasing, and every target has an absent value for it |

## Decision

Option D. `IrType.Memory` (and `ReadOnlyMemory`) is an `IsOptionalValue`, so `memory<T>?` is a
storable type: a local, a parameter, a field. A span is not, because it may be of the stack, and an
optional span would outlive what it views in C#. An optional span is no storable type, and the
verifier refuses it as it refuses any type it cannot store.

The JavaScript frontend gives a view that may be null the IR type `memory<T>?`, never `span<T>?`. A view
assigned there is made as a memory (`Memoried`), as for a field, and a null is `IrNone`. Every read,
`.length`, an element, a spread or a method of the view, unwraps with `IrUnwrap` and views the memory.
That traps with `IrTrap.MissingValue` where it holds none, where node throws a TypeError. A test
`=== null` or `== undefined` is `IrIsNone`. An empty view is a value, not none.

## Representation per target

| Target | `memory<T>?` | none | a read |
| --- | --- | --- | --- |
| C# | `global::System.Memory<T>?`, a nullable struct | `null` | `x.Value.Span`, which throws `InvalidOperationException` where null |
| Python | `_PlyView \| None` | `None` | `_ply_unwrap(x)`, then the view; raises where None |
| Perl | the view's triple `[buffer, offset, length]`, or `undef` | `undef` | `die` where undef, then the triple itself. `ViewOf` of a memory is that memory: the triple it already is |
| JavaScript | the typed array view, or `null` | `null` | the view; a TypeError where null, as the source does |
| Rust | `Option<Vec<T>>` where nothing writes a memory of the module or its array afterwards (#4920); otherwise refused by name, `'the type memory<u8>?' cannot be expressed` | `None` | the vector, a panic where none. A written memory needs a shared buffer with a range (#3181); the optional is then `Option<...>` of it |

The interpreter holds none as it does for any optional value, and the memory as the view it keeps.

## Consequences

- faest's `message` and cross's `root`/`merkle` locals import. What stops either file now is something else.
- A backend that takes memory takes its optional form through the paths it has for optional values. The
  Perl backend needed one fix: `ViewOf` over a memory is the memory, not a view of an array.
- Rust keeps refusing a written memory until it has a memory of its own. That limit belongs to the Rust backend and is
  reported by name.
