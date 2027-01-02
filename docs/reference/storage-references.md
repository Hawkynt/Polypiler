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
  that is no reference, a global, an element of an array or of a `Span`
  ([#3873](https://github.com/Hawkynt/Polypiler/issues/3873)), a field of an object or of a place, an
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
  the argument stands; the caller's variable is captured and so shared, and so is a view, which no
  closure takes as a parameter.

Both are checked against the interpreter on the same modules, results and traps alike.

## Frontends and backends

- **C#** (#1997 step 2). A `ref`, `out`, `in` or `ref readonly` parameter of a method of the static class,
  or of a local function that uses nothing of the function around it (#3101), is a parameter of that mode; its argument is the reference to the place the caller names - a
  variable, an element of an array or of a `Span<T>`, `Mix(ref s[0], ref s[1])`, a field of an object, a static field, or a parameter passed by
  reference, which is passed on as itself. `out var x` and `out T x` declare their variable at the
  start of the function - two of one name and type are one variable, beside another variable of the name or a lambda
  each is one of its own, `c2` (#3708) -, `out _` passes a variable of its own, and a value that is no place may only
  be passed `in`, where the call reads a variable of its own. A step of such a parameter whose value is
  used (#3041), `data[pos++]`, is taken in front of the statement: `t = *pos`, `*pos = *pos + 1`, then
  `data[t]`. That needs C# to take it always and once, and after nothing but variables, constants and
  other steps; behind `&&`, `||`, `??`, in an arm of a `?:` that is not returned, in the condition of a `for`,
  or behind an element it is refused, as in `data[p++] | data[p++] << 8`. A step of a field of `this`,
  `this._data[this._pos++]`, is taken the same way (#3093). In the condition of a `while` such a step runs at
  the start of every pass, and `do … while (--n != 0)` takes its one prefix step at the end of the body and in
  front of every `continue`; `return c ? data[p++] : x` is an `if` with two returns (#3099). A `for` that steps such a parameter
  (#3056), `for (…; ++i, ++p)`, is a `while` with the step at the end of the body and in front of every
  `continue`; a `continue` out of a `try` or `using` in it is refused. A method of a `ref struct` takes the
  fields it writes by reference ([cursors on the stack](records.md#cursors-on-the-stack), #3552). A method of a
  class that takes such a parameter and that the source calls (#3702, #4471) is a function of the module that is not
  exported and takes the object first: `this.Step(ref this._ix)` of the class `Cpu` is `Cpu_Step(this, ref this._ix)`,
  and `coder.Bit(ref p)` is `Coder_Bit(coder, ref p)`. What it uses of the class is `Internal`. C# evaluates the
  arguments of such a call and then finds that the object is `null`: a function whose body reads the object before it
  does anything else traps there by itself, any other that is called on another object than `this` tests it first.
  A `public` or `protected` method that nothing in the source calls is refused, as code outside of the module could
  not reach the function. A struct, a tuple, a date or a span is passed by reference as a number is (#4475). C# lets
  a function give an `out` struct field by field, `h.Size = n; h.Kind = 3;`, and asks for no value of one without
  fields; the verifier knows a parameter as written once the whole of it is, so an `out` struct needs a value as a
  whole, `h = default;`, in front of the first write of a field, else it is refused by name. `ref` locals of other places
  than elements, `ref` returns and the
  parameters of the other methods of an object, of those of a generic class and of constructors ([#2150](https://github.com/Hawkynt/Polypiler/issues/2150))
  and of native calls ([#2151](https://github.com/Hawkynt/Polypiler/issues/2151)) are still refused by name.
- **Perl** (#1997 step 3). `foreach` aliases its variable to each element: the loop variable is a
  reference local bound to the element at the start of each pass, so `$_ *= 2 for @a` changes `@a`,
  and a write before a `next` or a `last` is not lost. A body that steps the variable where the value
  of the step is used, or a closure that captures it, keeps the copy written back at the end of the
  pass. A write of `$_[k]` is still refused
  ([#2277](https://github.com/Hawkynt/Polypiler/issues/2277)).
- **Every target** writes a reference local as its place: `translate` runs the place form before the
  backend lowers the module.
- **C#** writes a reference parameter natively: `void Inc(ref int x)`, called as `Inc(ref a[i])`,
  `Halve(v, out half)` or `Peek(in local)`. A reference to an element of a list has no C# form
  (CS0206), and `in` needs C# 7.2; both are refused by name.
- **Go** writes a reference parameter as a pointer ([#3186](https://github.com/Hawkynt/Polypiler/issues/3186)):
  `func inc(x *int32)`, called as `inc(&a[i])`. A value passed `in` gets a variable of the call's own.
  A reference to an element of a list is refused by name: `append` may move the elements.
- **C++** writes a reference parameter as a reference ([#3518](https://github.com/Hawkynt/Polypiler/issues/3518)):
  `void inc(std::int32_t& x)`, called as `inc(x)`, `inc(ply_at(a, i))` or `inc(ply_nonnull(o)->value)`, and
  `const std::int32_t&` for `in`. A value passed `in` that is read from a place is a copy, `std::int32_t(x)`.
  C++ leaves the order of arguments and operands open: a variable read beside a call that writes it is read in
  front of the statement, and a reference in front of an operand with an effect is bound there,
  `std::int32_t& held_1 = ply_at(a, i);`. An array a call may replace while it has a reference to one of its
  elements is a `std::shared_ptr`, and the call holds it, as it holds the object of a field. A reference to an
  element of a list, which a longer list moves, and to one of an array of `bool`, whose elements are bits, is
  refused by name.
- **Perl** writes a reference parameter as a reference to a scalar ([#3042](https://github.com/Hawkynt/Polypiler/issues/3042)):
  `my ($data, $pos) = @_;`, read and written as `$$pos`, called as `_next($data, \$pos)`, `_inc(\$a->[$i])` or
  `_inc(\$o->{'value'})`; the array, the index and the object are checked where the reference is made. A value passed
  `in` is a reference to a copy of it, and a caller in Perl passes `\$x` to an exported function. perl puts a variable
  on its stack as an alias, so an operand that a call behind it writes is copied first: `(do { my $_h = $x }) + _next(\$x)`
  ([functions and closures](functions-and-closures.md)).
  An element of a byte string (`--byte-storage string`) is `\vec($$b, $i, 8)`. A reference to an element of a list,
  which a shorter list no longer has, and, with `--object-model inside-out`, one to a field of another class, whose hash
  only that class sees, are refused by name.
- **JavaScript and Python** write the accessor box. An exported function keeps its native signature:
  one that takes a parameter `in` takes the value and calls a private implementation `<name>Refs`,
  which every call inside the module calls directly (`ReferenceLegalization.Exported`); one that takes
  a parameter by `ref` or `out` is refused by name, since a caller outside the module has no reference
  to pass.
- **JVM bytecode** (#3104) writes a reference to a number, a truth value, an array or an object (#4277) as two parameters, an array and
  an index: `Mix(ref ulong a, ref ulong b)` is `Mix(long[] a, int aAt, long[] b, int bAt)`,
  and `Swap(ref uint[] a, ref uint[] b)` is `Swap(int[][] a, int aAt, int[][] b, int bAt)`. An element
  is passed as its array and its index, which is checked at the call; a variable whose reference is
  passed lives in an array of one element from its declaration on, and a value passed `in` goes into one of
  its own. Nothing is boxed, no closure is made, and two references to one place see each other's
  writes. A span is an object with one field (#4476), `Next(ref ReadOnlySpan<byte> s)` is `Next(Refs$SpanReference s)`:
  the variable lives in it from its declaration on, and what it gets is the view itself, so no element is copied.
  Passed `in`, a span is the view, unless an argument beside it can give the variable another one. A span that comes
  from a `Reinterpret`, a volatile one and one that is the parameter of a method others override are refused with
  `PLY3150`. A parameter of another type, and one that some call passes a field, a static field or an element
  of a list, is the accessor box. An exported function has the same form: a caller in Java passes an
  array and an index.
- **Every other backend** refuses each function that takes or passes a reference, by name, rather
  than write a reference parameter as a value: Visual Basic `ByRef` comes with
  [#2053](https://github.com/Hawkynt/Polypiler/issues/2053), the MSIL byrefs with
  [#2054](https://github.com/Hawkynt/Polypiler/issues/2054).
