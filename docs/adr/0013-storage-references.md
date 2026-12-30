# ADR 0013 — References to storage: by-reference parameters and reference locals, never values

Area: foundation

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-06 |
| Issue | [#1997](https://github.com/Hawkynt/Polypiler/issues/1997) |
| Builds on | [ADR 0009](0009-structured-tree-ir.md) (the tree is the IR, no SSA), [ADR 0012](0012-ir-effect-model.md) (places and the effect summary) |

## Question

The IR has no way to give two access paths to one storage cell. Every frontend emulates it on its
own:

- C# `ref`/`out` of a native call: a one-element array (`Lowering.Interop.cs`). `ref`/`out`/`in` of
  any other method or lambda: refused.
- Perl: writing `$_[0]` (aliasing of `@_`) is refused (`PerlLowerer.Memory.cs`); `foreach` copies the
  element and stores it back after the pass (`PerlLowerer.Control.cs`).
- Visual Basic `ByRef`, the MSIL frontend's `ldloca`/`ldarga` (`MethodLifter.ByRefLocal`), Perl `\$x`.

None of these emulations is visible to the effect model, so no pass can tell that a call writes a
variable of its caller. How does the tree IR express a reference to storage?

The criteria of the issue:

1. verifiable without SSA;
2. native where the target has references (C# `ref`, C++ `&`, Rust `&mut`, Go `*T`, VB `ByRef`,
   Perl aliasing, MSIL byrefs);
3. a box where it has none (JavaScript, Python, Java);
4. a write through a reference is a write of the referenced place in the effect summary.

## Options

| Option | What it means | Consequences |
| --- | --- | --- |
| A. A first-class `ref<T>` type | `IrRefOf(place)` makes a value of type `ref<T>`, `IrDeref` reads and writes through it. It flows like any value. | The most general. But a value can be assigned again, so which place `r` names at a point depends on the flow: the verifier needs an escape analysis (or must forbid fields, results, arrays and captures, as pointers do) and the effect query needs a data-flow analysis to resolve `r`. Restricted that far, it is option B with more nodes. |
| B. Second-class references: a parameter mode and reference locals | A parameter is passed by value, `ref`, `out` or `in`. A local may be a reference local, bound once at its declaration. The call site and the binding name a **place**. A reference is never a value. | Which place a reference names is fixed where it is bound, so the verifier and the effect query read it off the tree. It matches C#, C++, VB, MSIL and Perl exactly, and Rust and Go closely. The cost is in what a reference cannot do: be stored, returned or captured. |
| C. A cell object | The referenced variable lives in a heap object of one field. Every access goes through it. | Simple, and every target can do it. But it is never native, it allocates for every `ref` argument, and the effect model sees every cell as the one field `Cell.value`, so the precision the issue asks for is lost. |

## Decision

**B**, with explicit nodes for the access through a reference. **C** stays the frontends' tool for a
reference that escapes, as an ordinary object of the IR.

### 1. The IR

- `IrLocal` gains `Mode`: `Value` (the default), `Ref`, `Out` or `In`.
  - On a parameter it is the passing mode.
  - On a local, `Ref` or `In` makes a reference local. `In` is a read-only reference.
- `IrRef(IrExpr Place)` turns a place into a reference. It is allowed in only two positions:
  - an argument for a `Ref`, `Out` or `In` parameter;
  - the initializer of the `IrDeclare` of a reference local. Like `Pin`, it is the binding, not a
    value.
- A **place** is one of:
  - `IrLocalRef` of a local or parameter that is not a reference;
  - `IrGlobalRef`;
  - `IrArrayLoad`, an element of an array or of a `Span` (#3873); one of a `ReadOnlySpan` is only read, so it is a value;
  - `IrFieldLoad`, a field of an object;
  - a `ListGet` of a list;
  - `IrRefLoad` of another reference, which forwards it.
- `IrRefLoad(IrLocal)` reads through a reference and `IrRefStore(IrLocal, IrExpr)` writes through it.
  - An `IrLocalRef` or `IrAssign` of a reference local or parameter is a verifier error.
  - Making the access explicit means that a pass that knows nothing about references cannot mistake
    a write of the caller's array element for a write of a local.
- **The binding is evaluated once.** The objects and indices of the place are evaluated when it is
  bound: at the call, before the call starts, left to right with the other arguments; for a reference
  local, at its declaration.
  - Every access then reaches the same storage: that array and that index, that object and that
    field.
  - **Checks at binding.** Binding checks what C#'s `ldelema` and `ldflda` check: a null array or
    object traps with `NullReference`, and an index outside the array with `IndexOutOfRange`. It does
    so even when the callee never touches the reference.
  - **Lists.** An element of a list is the element at that index each time. Its index is checked when
    the reference is bound and again at each access, because the list may have shrunk in between.
    Either check traps with the list's own `ArgumentOutOfRange`.
- `out` is not read before the callee writes it, and every path of the callee writes it before it
  returns: the definite-assignment rules of C# (ECMA-334, "Definite assignment"), checked on the tree.

### 2. The verifier, without SSA

A reference is never a value. Each rule below is a check of one node and the scope it stands in:

- **Never a value.** A reference is not returned, stored, captured by a lambda or held by an iterator
  or async function. There is no `ref` result, field or element. `IrRef` stands only in the two
  positions of decision 1. Each violation is a verifier error that names it.
- **Never rebound.** A reference local is bound at its declaration and never again, so the place it
  names is the place of its initializer.
- **Never outlives its storage.** Given the two rules above, a reference can only outlive its storage
  if it is bound to a local of an inner block while it stands in an outer one. Binding at the
  declaration rules that out: the root of the place is in scope where the reference is declared.
  That gives the test of the issue, "a reference that outlives its storage is a verifier error", its
  cases: a returned, captured, stored or re-bound reference. Each is reported as such.
- **Of the right type.** The place has exactly the referenced type. An `In` parameter takes a place
  or any value: a value is copied into a temporary the call owns.
- **`In` is read-only.** An `IrRefStore` through an `In` parameter or an `In` reference local is a
  verifier error, and so is passing it on to a `Ref` or `Out` parameter. An `In` argument that is a
  place is still a reference, not a copy: when the call writes that place by another path, a read
  through the `In` reference sees the new value.

### 3. Effects (ADR 0012)

- **In the callee.**
  - A read or a write through a parameter `x` is an access of a new place kind, `Referent(x)`.
  - Inside the function, `Referent` places overlap each other and every other place of their type,
    because two `ref` arguments may name one place, which is the aliasing case of the issue's test
    table.
  - The summary keeps `Referent(x)` as it is.
- **At a call.** The summary is instantiated: `Referent(x)` becomes the place of the argument:
  - the caller's `Local`;
  - `Global`, `Field` or `Elements`;
  - or the caller's own `Referent` when it forwards.
- **What the caller now sees.** A call that writes the caller's local through a reference is a write
  of that local at the call. This is new: until now no call wrote a variable of its caller. Every pass
  that keeps facts about locals across a call must read the `IrRef` arguments of the call.
- **The audit.** The audit of those passes (constant and copy propagation, O0002, O0005, O0463, the
  loop passes, the range analyses) is part of the change that lands the nodes, before any frontend
  produces them. It is a commit of its own. It starts with an IR test in which a call writes a local
  of its caller through `Ref` while a pass holds a fact about that local: the test is red without the
  audit and green with it.
- **Reference locals.** A reference local is its place: `IrRefStore(r, v)` writes the place of `r`'s
  initializer, which the tree states.

### 4. The backends

**Native references.** Every backend with references writes them directly:

| Target | Parameter | Reference local | List element |
| --- | --- | --- | --- |
| C# | `ref`, `out`, `in` (C# 7.2; `ref` below) | `ref var r = ref a[i];` from C# 7 (`net4.8` on), the place below | the place |
| C++ | `T&`, `const T&` | `T& r = a[i];` | the place (a vector element moves when it grows) |
| Go | `*T` of `&x`, `&a[i]`, `&o.f` | the pointer | the place |
| Rust | `&mut T` | `let r = &mut a[i];` | `&mut v[i]` |
| VB.NET, VBScript, VBA | `ByRef` | the place | the place |
| MSIL | byref `T&` of `ldloca`, `ldelema`, `ldflda`, `ldsflda` | a byref local | the place |
| Perl | `$_[k]` of the callee | `foreach` aliasing, or the place | the place |

**The place form.** Wherever a reference local cannot be written natively, the backend writes its
place. One IR pass does it for every backend (`ReferenceLegalization.PlaceForm`): the array, the index,
the object and the list of the place go into temporaries where the reference was declared, the place
is checked there, and each `IrRefLoad`/`IrRefStore` becomes the load or store of the place. That is
exact, because the binding was evaluated once (decision 1). An element of a list is checked again at
every access, and a field of a struct in a list is read, changed and written back.

**The accessor box.** Where there are no references (JavaScript, Python, Java, Kotlin, Batch), a
`Ref`/`Out` parameter becomes a box: an object of a closure `get` that reads the place and a closure
`set` that writes it. An `In` parameter becomes the `get` closure alone. The box is an object of a
class `Reference`, one per type of the place, and not a struct, because a field of a struct cannot
hold a function value. One object rather than two parameters keeps one parameter per reference, so
a reference is passed on as itself. One IR pass does this too
(`ReferenceLegalization.Accessors`), by lowering to `IrLambda`; each target then uses the closure
lowering it already has. A call binds the place of its argument in a function it calls at once, so
the array, the index and the object are evaluated and checked where the argument stands, in the
order of the arguments. Spilling them into temporaries before the statement instead would move their
evaluation, and a trap of the binding, ahead of the arguments before them, which is exact only when
those have no effect; the binding function is exact always, and both closures it makes share its
parameters, so the place is evaluated once. A local whose reference is passed becomes a captured variable, which each
target already shares between the function and its closures. The box is exact under aliasing: two
accessors of one place see each other's writes.

The JVM backend writes the box only where it has to (#3104, #4277): a reference to a number, a truth value, an array or an object that
every call binds to an element of an array, a variable or a value is the array and the index themselves,
two parameters. That is the runtime pair of decision 6, exact under aliasing, without a closure or an
object per reference.

An exported function keeps its native signature for callers outside the module, by the pattern #2055
uses for optional sets: on a box target the public function of that name takes the target's native
form of the parameter and calls a private implementation `<name>Refs` that takes the box, binding the
box to the caller's value; a target without a native form of a reference parameter refuses the
exported function by name. `ReferenceLegalization.Accessors` of step 1 boxes every function alike;
the wrapper comes with the first backend that writes the box (step 2).

**Where a target's rules are narrower than the IR's.** Rust refuses two `&mut` of one place in one
call. Some classic VB targets pass a property by copy. Each backend refuses such a case by name or
falls back to the accessor form; it never silently writes a copy. Each has a test per row of the
table above.

### 5. A reference that escapes: a cell, made by the frontend

A Perl `\$x` that is stored, returned or captured, or a Python closure that rebinds a name, cannot be
a reference (decision 2). The frontend makes the variable a cell, an object of one field, by the
whole-module fixed point of [ADR 0300](0300-static-types-first.md): the variable is a cell only if one
of its references escapes. Otherwise `\$x` passed to a sub becomes a `Ref` parameter.

The IR gains nothing for cells. Their imprecision in the effect model (one `Field` place for every
cell) is limited to programs whose references really escape.

### 6. The interpreter and the module format

- **The interpreter.** A bound reference is a runtime pair: the storage, meaning a frame slot, a
  global, an array, an object or a list, and its key. The interpreter states the semantics first:
  each lowering, the place form and the accessor box alike, is checked against it on the same module,
  differentially.
- **The module format.** It writes `Mode` with every local, and `IrRef`, `IrRefLoad` and
  `IrRefStore` as nodes of their own.

## Consequences

The work lands in three steps, and nothing produces references before the first is complete:

1. **The IR.** The nodes, the verifier, the interpreter, the format, the effects and the pass audit,
   plus the place-form and accessor lowerings, with IR-level tests for the issue's table:
   - a reference to a local, an element, a field and a global;
   - the error cases of decision 2;
   - two references to one place in one call;
   - `in`, `out` and `ref`.
2. **The C# frontend.** `ref`, `out` and `in` of methods and native calls replace the one-element
   arrays. `static void Inc(ref int x) => x++;` on a local, an element and a field runs in C# as a
   real `ref`, and in JavaScript and Python through the accessor.
   - Status: landed with #1997 for static methods of the class being translated. Methods of objects
     and constructors (#2150) and native calls (#2151) follow under their own issues.
3. **Perl.**
   - `foreach` binds a reference local to each element, so `$_ *= 2 for @a` is perl's aliasing, not a
     copy and a store back.
   - A write of `$_[k]` makes the k-th parameter `Ref`.
     - Status: the `foreach` aliasing landed with #1997. `$_[k]` is still refused by name; its typing
       of the callers' places, value arguments and list calls are open in #2277.
   - Visual Basic `ByRef` (#2053) and the MSIL `ByRefLocal` (#2054) follow under their own issues,
     blocked by this one, so that neither grows another emulation in the meantime.

What it rules out: `ref` returns, `ref` fields and `scoped`/`ref struct` lifetimes (C# 11). These
need option A's escape analysis and are refused with the construct's name until an issue makes the
case for them.

The pointers of [pointers](../reference/pointers.md) remain a separate kind. A pointer is a region and
a byte offset that can be reinterpreted and moved; a reference is one typed place.
