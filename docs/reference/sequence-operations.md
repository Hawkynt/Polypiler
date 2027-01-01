# Sequence operations

LINQ to Objects and JavaScript's array callbacks look alike and are not. LINQ is **deferred**: nothing
runs until the sequence is enumerated, the elements flow through the whole chain one at a time, and
every enumeration runs the lambdas again. JavaScript's `map`, `filter` and `reduce` are **eager**:
each method runs over the whole array before the next one starts. A translator that wrote `Select` as
`map` would change which lambdas run, how often and in which order; a lambda with an effect or a trap
makes that observable. The IR keeps both families apart and translates each with its own order
(#1329). Related: [sequences](sequences.md) · [functions and closures](functions-and-closures.md) ·
[collections](collections.md) · [exceptions](exceptions.md).

## LINQ in the IR

`IrSequence(Op, Type, Arguments)` is one operation on a lazy sequence (`IrSequenceOp`);
`IrSequenceOps.Signature` is the typing rule the verifier checks and the frontends build with.

| Operation | Shape | Laziness and the calls of its functions | Traps |
| --- | --- | --- | --- |
| `FromArray` | `T[] → seq<T>` | every element read when it is reached | |
| `FromList` | `list<T> → seq<T>` | as .NET enumerates a `List<T>` | `InvalidOperationException` at the next step after a change of the list |
| `Range` | `(i32, i32) → seq<i32>` | | `ArgumentOutOfRangeException` for a negative count or a last number above `int.MaxValue`, **when it is evaluated** |
| `Select`, `SelectIndexed` | `(seq<T>, fn(T[, i32]) → U)` | lazy, one call per element pulled; the index counts the elements this operation pulled | |
| `Where`, `WhereIndexed` | `(seq<T>, fn(T[, i32]) → bool)` | lazy | |
| `SelectMany`, `SelectManyResult` | `(seq<T>, fn(T) → seq<U>[, fn(T, U) → V])` | lazy; the inner sequence is enumerated completely before the next outer element | |
| `Take`, `Skip` | `(seq<T>, i32)` | lazy; `Take` pulls nothing after the n-th element, and nothing at all for n ≤ 0; a negative `Skip` acts as 0 | |
| `Zip` | `(seq<T>, array or list of U, fn(T, U) → V)` | lazy; pulls the first, then the second; stops at the shorter | |
| `OrderBy`, `OrderByDescending`, `ThenBy`, `ThenByDescending` | `(seq<T>, fn(T) → K)` | deferred; on enumeration every element is pulled, then the keys of the first level are computed once per element in the order pulled, then those of the next level; the sort is **stable**; keys compare as .NET's default comparer (NaN below every number, NaN = NaN, −0 = +0), a string key by code unit | |
| `ToArray`, `ToList`, `Count`, `CountWhere`, `Any`, `AnyWhere`, `All`, `Contains`, `IndexOf`, `FindIndex` | `seq<T> → …` | eager; `Any`, `All`, `Contains` and the searches stop at the element that decides them | `Count` traps with `OverflowException` beyond `int.MaxValue` |
| `First`, `FirstWhere`, `FirstOrDefault`, `FirstOrDefaultWhere` | `seq<T> → T` | eager, stops at the first match | `First` of nothing: `InvalidOperationException` |
| `Sum` | `seq<i32 / i64 / f32 / f64> → T` | eager | integers: a **checked** left fold from 0, `OverflowException` at the first partial sum outside the type; `f32` accumulated in `f64` and rounded once; `f64` a left fold from +0.0 |
| `Min`, `Max` | `seq<number> → T` | eager; of floating-point numbers a NaN is the smallest - `Min` returns the first NaN at once, `Max` returns NaN only when every element is one | of nothing: `InvalidOperationException` |
| `Aggregate`, `AggregateSeed` | `(seq<T>[, A], fn(A, T) → A)` | eager left fold | `Aggregate` of nothing: `InvalidOperationException` |

`Contains` and `IndexOf` compare by `Equals`: a NaN is found.

The interpreter computes every operation without `System.Linq`, so that it stays an independent oracle
of the generated code: each lazy operation is an iterator of its own over the cursors of the
[sequences](sequences.md), which closes its sources however it ends.

## One loop per chain

`SequenceFusion.Run` lowers every operation before a backend writes the module - both emitters run it
in `Legalize`, `Check` and `Build`. A chain - a source, its lazy operations and a terminal or nothing -
becomes the call of **one function** the pass adds to the module (`<function>$<operation>`; C# writes
the `$` as `_`). Its arguments are the values the chain was given, in the order the chain evaluates
them; its body is one loop that pulls an element and takes it through every operation in turn, calling
the lambdas in exactly the order the lazy enumeration calls them:

```csharp
// Deferred(): a.Select(f).Where(p) stored in q, then q.First()
var q = Deferred_Where(a, f, p);   // an iterator: nothing runs here
var first = Deferred_First(q);     // one loop over q

private static IEnumerable<int> Deferred_Where(int[] source, Func<int, int> select, Func<int, bool> where) {
  int i = 0;
  while (i < source.Length) {
    var x = source[i];
    i = i + 1;
    var y = select(x);
    if (where(y)) {
      yield return y;
    }
  }
}
```

- A chain that ends in a **terminal** is a function returning its value; `First`, `Any` and the
  searches return from inside the loop, so nothing after the deciding element is pulled.
- A chain that ends in a **sequence** - stored, passed or returned - is an iterator function: every
  enumeration runs the loop again, and a captured variable is read then.
- `Take` sets a flag after the element has passed every later operation; the flag is tested at the end
  of the pass, before the next element is pulled, in every loop of the segment - so an inner sequence of
  `SelectMany` stops too. A `Take` of nothing anywhere in the chain pulls nothing and calls nothing.
- An **ordering** splits the loop: the elements are pulled into a list, the keys computed level by
  level, the indices sorted by `StableSort`, and the operations after the ordering loop over the sorted
  list.
- `Range` is checked where it is evaluated by `RangeCount`, which returns the count or throws; a start
  that is no constant is kept in a temporary the check reads.

The loop above is what fusion makes. What the optimiser emits is the **specialised** form: where the
lambdas never leave the call - a chain with a terminal, whose function is no iterator -
[O0463](../optimizations/O0463-lambda-specialisation.md) lifts them, copies the fused function with them
bound and lets inlining copy both into the caller, so that `a.Select(x => x).Where(x => x > 3).Sum()`
is one loop in `F` with no delegate and no call. An iterator - the stored `q` above - keeps its lambdas,
and so does every output of `--opt none` or `--disable-opt O0463`.

The sort and the check are operations of the IR, `StableSort` (`(i32[], fn(i32, i32) → i32) → void`) and
`RangeCount` (`(i32, i32) → i32`), which the interpreter computes itself. No target has them natively, so
legalization binds both, in every backend (`SequenceLegalization`), to the helpers of the same names in
the [helper library](../architecture/BACKENDS.md#helpers-one-library-in-the-ir),
`Polypiler.Core.IR/Helpers/Operations/Sequences.cs`; no helper source of a backend changed. `StableSort` is the
bottom-up merge sort of Sedgewick and Wayne, *Algorithms*, 4th ed., §2.2 - the published algorithm,
written as code of this repository; no code was copied, so no notice is needed.

## C# frontend

`CSharpSequenceApi` is the table the tests check. The compilation references `System.Linq`; the members
are called as extension methods or as static methods on arrays, `List<T>` and sequences.

| Construct | IR |
| --- | --- |
| `Select`, `Where` (with and without the index), `SelectMany` (with and without a result selector), `Take(int)`, `Skip(int)`, `Range` | the operation of the same name |
| `Zip(second, (x, y) => …)` with an array or a `List<T>` as the second sequence | `Zip` |
| `OrderBy`, `OrderByDescending`, `ThenBy`, `ThenByDescending` of a number or truth value key, or of a string key with `StringComparer.Ordinal` | the ordering |
| `ToArray`, `ToList`, `Count`, `Any`, `All`, `First`, `FirstOrDefault`, `Sum`, `Min`, `Max`, `Aggregate`, `Contains` | the terminal; a predicate overload is the `…Where` form; a selector of `Sum`, `Min` and `Max` a `Select` before them; the result selector of `Aggregate` a call of it on the fold |
| `array.Contains(v)`, which C# 14 binds to `MemoryExtensions` | `Contains` |
| query syntax: `from`, `where`, `orderby [descending]`, `select`, `let`, a second `from` | the operations as ECMA-334 §12.20.3 defines them; `let` and a second `from` are a `SelectMany` of the rest of the query with both range variables in scope - a `let` over the one-element array of its value - which calls the lambdas in the order the query does |
| `Array.IndexOf`, `Array.Find`, `Array.FindIndex`, `Array.Exists`, `Array.TrueForAll` | `IndexOf`, `FirstOrDefaultWhere`, `FindIndex`, `AnyWhere`, `All` on the elements of the array |
| `OrderBy` of a string key without `StringComparer.Ordinal` | `PLY1002` "culture-sensitive comparison" |
| `ThenBy` of an ordered sequence held in a variable, `Zip` with any other second sequence | `PLY1002` |
| `join`, `group`, `into`, an `orderby` after a `let` or a second `from`, a typed range variable | `PLY1002` |
| `AsParallel`, `AsQueryable` and the members of `ParallelEnumerable` and `Queryable` | `PLY1002` naming the member |
| `GroupBy`, `Join`, `Distinct`, `ToDictionary`, `Last`, `Single`, `Average` and every other member | `PLY1002` naming the member or the type it yields |

A `List<T>` passed where an `IEnumerable<T>` is expected is the sequence of its elements, and a lambda
may return a sequence.

## JavaScript frontend

`JavaScriptArrayApi` is the table the tests check. A call of one of these methods on an array is the
call of a function of the module that runs the method as the loop of ECMA-262 §23.1.3 - eager, over the
whole array:

| Method | Loop |
| --- | --- |
| `map`, `filter`, `forEach`, `flatMap` | the length read once before the first call; every element read when it is reached; an index a list no longer has skipped, as `HasProperty` skips it |
| `reduce`, `reduceRight` | from the initial value, or from the first element present; of an empty array without one a `TypeError` |
| `some`, `every`, `find`, `findIndex` | stop at the element that decides them |
| `sort(comparator)` | the elements copied, their indices sorted by `StableSort` by the sign of the comparator - a NaN counts as 0 - and written back; stable, as ECMAScript 2019 and later require |
| `indexOf`, `includes` | `ListIndexOfStrict` (`[NaN].indexOf(NaN)` is −1) and `ListIncludesSameValueZero` (`[NaN].includes(NaN)` is true), of [collections](collections.md) |

The callback is an arrow, a function expression or a function of the file; it takes `(element, index,
array)` - the accumulator first for `reduce` - as far as its parameters reach, and its result counts by
`ToBoolean` where the method tests it. The inference gives the callback what its method passes and the
call the type it yields; the new array of `map`, `filter` and `flatMap` is a list where the variable it
goes to grows.

An `Array` whose length never changes is an array of the IR as a typed array is (#1385): `slice`
copies a part of it and `fill` stores into it, as of a [view](views.md); `fill(v)` as a value yields
the array - `new Array(n).fill(0)` is an array of the type of the place it goes to - and
`a.concat(b, …)` of such Arrays is a new Array of all their elements in order, through a function of
the module per element type. A list, a typed array or a single value given to `concat`, `subarray` and
`set` of an Array and `fill` of a part as a value are refused by name.

An array literal with spread elements (#1405) is a new Array, distinct from every source:
`[...a]` copies the elements of an Array, a list, a typed array or a view, and `[x, ...a, ...b]` joins
its parts in order through the `concat` function of the module. The copy of a typed array is an Array,
whose element type is the join of everything the literal holds and the program stores into it, so that
a store into the copy no longer wraps (`[...new Uint8Array([200])]` then `c[0] + 100` holds 300); a
source of other elements is widened by a function of the module per pair of element types. A hole
(`[1, , 2]`) is refused as 'an array literal with a hole', a spread of a string, a `Map`, a `Set`, a
generator or a number as 'a spread of X', a spread into the elements of a `Map` or a `Set`, and into a
literal of a list of objects, arrays or collections, by name.

A typed array of a literal with spread elements (#2756), `new Uint8Array([...a, ...b, x])`, joins the
parts in order as the literal does and converts each element as the constructor converts it, so
`new Uint8Array([...[255, 256], -1])` holds 255, 0, 255. `new Uint8Array(v)` of an array that is `null`
or `undefined` there is empty, as `ToIndex(undefined)` and a `null` length are 0; a spread of `null`
throws the `TypeError` node throws.

`Array.from(a)` of an Array, a list or a typed array (#2343) is the copy `[...a]` makes, in the type of
the place it goes to; of a list in its own type it is the slice of the whole list.
`Array.from({ length: n }, f)` (#2392) is a new array of `n` elements - none for a negative `n`, as
`ToLength` makes it - whose element at `i` is `f(undefined, i)`, called in index order before anything
after it, by a function of the module; the index is a `uint8` below a length of at most 256, a `uint16`
below one of at most 65536 and an `int32` otherwise, a callback of literals only gives elements of the
place's type, and where a list is expected it is a list. A length that is no 32-bit integer, a callback
that reads its first parameter (the `undefined` element), one of more than two parameters, one that is no
function and a result the place does not hold are refused by name. With a mapping function over an
array, of any other array-like object or of anything but an array it is refused ('Array.from with 2
arguments', 'Array.from of number'). `Object.freeze(a)` of an Array is `a`, and as a statement
nothing; what a later write to the frozen Array does is below. `Object.freeze(o)` of an object of a class of the file is `o`, as a
value and as a statement, where nothing writes a field of it once it is frozen (#2879): no field of the
class, its bases or its derived classes is stored or stepped outside a constructor, no constructor stores
through anything but `this`, and a freeze of `this` has no store behind it and no derived class. This is
no deviation, so no caveat. Of a typed array (JavaScript throws unless it is empty), of an object that may
be written once frozen, where JavaScript throws a `TypeError`, or with another number of arguments it is
refused ('Object.freeze of uint8[]', 'Object.freeze of P').

A write to an Array that `Object.freeze` may have frozen (#3477) - a store of an element or of `length`, a
step, a `delete`, `push`, `pop`, `shift`, `unshift`, `splice`, `fill`, `sort`, `reverse`, `copyWithin` -
is decided by which Arrays a place may hold. Inside a function, places a value goes between are joined
in both directions, their elements with them (Steensgaard's unification, POPL 1996). Across a call, an
element and the file's edge, a value flows one way and joins nothing (Andersen's inclusion, 1994): an
argument into its parameter, an element into the elements of its Array, a result into the value of its
call, what goes where the file does not follow (a function it does not know, a function value, a thrown
value) into one place that every read of such a place takes from. A yielded value is an element of
what the generator gives, `a.push.apply(a, b)` a push onto `a`, `Base.call(this, …)`, `C.prototype.m.call(o, …)`
and `super` calls of the member they run, and `o[key]` the field the key names: the one of a copy by key, the
same one on both sides of `a[key] = b[key]`, else any field of the object. The elements of an Array flow on
through a function that only hands it on. A freeze reaches every class its
Array flows into, and back into every class that flows into the one it stands in, except a freeze of
an Array the file has just made (a literal, a new Array, the fresh result of a helper that builds one
on each call, or fills and returns what such a helper built, a constant of one), which no argument can be. So an internal buffer handed to the same
helper as a frozen table stays writable. Where a frozen Array may leave the file (a variable it
exports, the result of a function or a member outside code may call, a field of a class outside code
may hold an object of: one the file exports or hands on as a value, one whose methods hand on `this`, one
an object of which flows to the outside, and the classes those derive from), it flows into what outside code holds and from there into the parameters of
those functions. Where none may leave, a caller from outside passes none. In the target language that
caller only gets a frozen Array through what the module exports (#3753). So the module marks every field,
global, constant and function result a frozen Array may leave by (`IrModule.FrozenBoundary`, the note
`js-frozen-boundary`), and analyses once more without those routes. A write that may meet a frozen Array
only through them is lowered as written, as main lowered it, and listed. A backend that gives every
marked value a read-only type at the boundary (`HonoursFrozenBoundary`) makes the write; C# does on
every profile that has the form of each marked place (#3754): a public property or method of
`IReadOnlyList<T>`, at every level from .NET Framework 4.5 on, or of `ReadOnlyCollection<T>` around one
level before it, in front of the writable member named `<name>Mutable` that the class's own code uses.
Nested rows before 4.5 have no read-only form without a copy, so there the boundary stays untyped. Every other
backend makes it too and warns, `PLY1109` "a store into an element of 's', into which outside code may
pass a frozen Array: the frozen case is not enforced on this target", naming the Array written. A frozen
Array the translation itself passes there - `t(Object.freeze([0, 0]))` in the same files - is no
boundary write: JavaScript throws there in strict code, so the write stays refused by name. A marked
place the IR cannot type refuses all the writes listed. A
variable leaves only by an export of its own top-level declaration, or as what a script exports - a
property of `module.exports` or `exports`, one the global object or the wrapper's root is given, the
result of its UMD factory - and what reaches a place the file does not follow leaves with it. What a
script declares at its top level and does not export stays in the translation, as the locals of an UMD
factory stay in node. An export computed with `Object.freeze` of anything but an object literal is refused
by name. A write to an
Array the expression itself makes, as `Object.freeze(bytes(hex).reverse())` does, comes before every freeze of it. A write to a
local that an earlier statement of its block has just assigned a new Array, with nothing between that
names it, writes that Array. Where no Array a write may reach is
ever frozen, or where the write reads a fresh local of its own before the only freezes of it, in a block
no loop repeats, the write is made as before. Where the variable it reads holds a frozen Array on every
path - a `const` whose declaration freezes it, or one an earlier statement `Object.freeze(v)` of an
enclosing block freezes - the write evaluates its operands in order and throws node's `TypeError` with
node's message: `Cannot assign to read only property 'i' of object '[object Array]'` for an element that
exists or for `length`, `Cannot add property i, object is not extensible` past the end and for `push` and
`unshift`, `Cannot delete property 'i' of [object Array]` for the last element `pop` or `shift` removes.
A `splice`, `fill`, `sort`, `reverse` or `copyWithin`, whose throw depends on the length and the range, a
`delete`, a logical assignment, and a store outside strict code, which JavaScript ignores, are refused by
name ('splice of a frozen Array', 'a store into an element of a frozen Array outside strict code'). Where
the Array is only possibly frozen - on one path, through an alias, in another function, in a loop - the
write is refused by name ('push of an Array that may be frozen').

A place that an Array and a typed array of one array type of the IR reach (#2344) - a getter that returns
`Array.from(this._key)` over one that returns the `Uint8Array` itself - holds the Array: reads and stores
of values its elements hold are the same for both, and a store of a value they do not hold widens the
Array's element type, which makes the place a conflict (`PLY1105`) rather than wrap. `slice` of such a
place copies either into a new one of its kind, so the copy is such a place as well: the shared secret of
hqc.js and bike.js comes out of its getter as `this._sharedSecret.slice()`. A store into the copy that a
typed array would wrap - 300 into the copy of a `Uint8Array` - and a change of its length are refused by
name, as on the place itself (#2688). `map`, `flatMap` and `sort()` without a comparator tell the two
apart - a typed array's `map` wraps what the callback returns, its `sort()` orders by number - and are
refused by name.

A field of both that `Array.isArray` asks of (#2792), as the Cipher framework's `_processTestVector` asks of
`TestCase.input`, carries the kind of its value: beside the field, a Boolean field `F$isArray` says whether
the value stored was an Array, and `Array.isArray(o.F)` reads it. Every store sets it - a value of one kind
its kind, the value of another such field that field's kind, `null` and `undefined` false. A constructor
that stores a parameter it never assigns into the field, as a statement of its body (`this.input = input`),
leaves it to each `new` of its class, which sets it from the argument once the object is made; a literal of
a class made for its keys (#1388) sets it from its value. The value itself is the list it is without the
tag, so every other read of the field is unchanged; a field that no `Array.isArray` asks of carries no tag.
Refused by name: `Array.isArray` of a variable that holds such a value, or of the field in a constructor
(which the `new` has not tagged yet); a store of a value that may be either kind and is no such field, or
that may be absent; a call of the base class's constructor that passes the field's value other than as a
parameter.

`new Array(n)` is an Array of elements no value has reached yet, which take the element type of the
place it is stored into (#1406): a field JSDoc states `T[]` of (`/** @type {uint32[]} */ this.state =
new Array(16)`) is an array of `T` - a list where it grows - and a local the join of what the program
stores into it (`const W = new Array(64); W[t] = …` of 32-bit words is a `uint32[64]`). An element
never stored reads 0 where JavaScript reads undefined, which the `js-oob-read` caveat states. A local
the program stores values of two kinds into is refused with `PLY1105` ('the elements of 'a' hold both
string and number').

Its length may be any Number (#2341): a proven 32-bit integer is the length as it is, any other is
checked as ECMA-262 §23.1.1.1 checks it - a whole double that is never a NaN converts with the overflow
check, any other Number passes `PlyJsInteger` first. A fraction or a NaN raises the `RangeError` node
raises (the IR's `ArithmeticException`), a negative length or one of 2^32 or more traps with 'integer
overflow', an `ArithmeticException` too. Where a list is expected, `new Array(n)` is a list of `n`
elements: of the value a new array of the element type holds, or for elements no array holds - arrays,
objects, lists - of the null reference, which one function of the module per list type makes. A
length that is no Number is refused as 'new Array of a length that is no number', a list of other
elements as 'new Array of a length where a list of T is expected'.

An Array the program fills with computed numbers is an array of the integers JSDoc states `T[]` of
where every value it stores is proven one of them (#1413): `x & 0xFF`, a value of a narrower stated
type, and `parseInt(t, r)` of a text `t` of at most `n` digits of the literal radix `r`, which is a NaN
or an integer from 0 to `r^n - 1`. The text is a string literal, or `s.substr(i, n)` of a string `s`
- a parameter nothing assigns to, or a constant - that a statement of the function's body before the
read proves of digits only: `if (!/^[class]*$/.test(s)) throw …` (or `return`), the class a list of
characters and ranges without an escape or a flag. `OpCodes.Hex8ToBytes` is such a function: its
`@returns {uint8[]}` list of `parseInt(hexString.substr(i, 2), 16)` is a list of bytes. `Math.trunc`,
`floor`, `ceil` and `round` of a number are whole doubles of no bound, which `x % d` by an integer
literal bounds below `|d|` with the sign of `x`, `+` and `-` of an integer shift, and the branches of
`r < c ? … : …` (also `<=`, `>`, `>=`) of a constant `r` read as the part the test leaves them: the
framework's `_byte(v)`, `const reduced = Math.trunc(v) % 256; return reduced < 0 ? reduced + 256 :
reduced;`, is a NaN or an integer from 0 to 255. Two integers no 32-bit type holds both of - a field
stated `int32` that holds the `u32` of `n >>> 3` - join to the whole doubles of both ranges, never a NaN
(#3643): `Math.ceil(p.nBytes / 4)` of such a field is an integer from -2^29 to 2^30, and a loop up to
it counts in 32 bits. A new Array a field of stated integers is given -
`new Array(n).fill(0)`, a literal - holds the stated elements where its own fit them. The places are
a result, a parameter, a field and the result of an override of a method that states it; a local that
takes the value of a call of a method whose every implementation only throws is of the type the method
states. A store of such a value converts it with a check: where the text is empty, `parseInt` is a NaN,
which the Array JavaScript fills keeps and the translation traps on with 'integer overflow' - the caveat
**`js-nan-store`**. A value of no proven range - `x / 3`, three hexadecimal digits for a byte, a text
no guard proves - stays a double, which the stated place refuses with `PLY1102` ('float64 list where
uint8 list is expected').

A parameter JSDoc states `T[]` of numbers that nothing in the file decides - of a method only callers outside reach, as
ml-kem's `ntt(poly)` that nothing calls - passed where JSDoc states elements that do not hold its own, `OpCodes.CopyArray(poly)` of `uint8[]`,
is an Array: its stated elements are the hint, and the parameter holds the elements of both, as it does for a decided Array
of wider numbers (#2428, #3540). So an exported function still takes what its JSDoc states. An argument whose elements the
stated ones hold changes nothing.

A function that only reads a parameter - its elements, its length, a test for null, a copy by `new Uint8Array(a)`,
`Array.from(a)` or `a.slice(…)` (ECMA-262 §23.1.3.28, #3542) - takes an Array of narrower numbers where it reads one of
wider numbers as a copy, each element converted (#2519): nobody writes the copy, so nobody sees it is one. A slice of an
Array of rows holds the rows themselves, so views passed as such rows are refused there (PLY1102), never copied.
The slice of a typed array is a typed array (§23.2.3.27), which wraps what is stored and does not grow: a method that slices
its parameter takes no typed array as a list or as an Array of wider numbers (PLY1102).

`sort()` of a typed array without a comparator orders by number, as TypedArraySortCompare (ECMA-262
23.2.4.7) does: -0 before +0 and every NaN after every number, by the same stable sort with that
comparator; an integer narrower than 32 bits compares as an `int32` (#2760).

Refused with `PLY1102`: `sort()` of an Array without a comparator (it orders by the text of the elements), a
comparator with effects - one that writes anything but its own locals, or calls a function other than
`localeCompare` (#3007), whose call order ECMA-262 leaves to the engine - and one that is no function expression, `findLast`,
`findLastIndex`, `copyWithin`, a library function as the callback (`["1", "2"].map(parseInt)`), a
callback with more parameters than its method passes, a `thisArg`, `map` and `flatMap` of a typed array
of anything but doubles, and `find` of an array of strings. A comparator that returns a double is
announced with the caveat **`js-sort-order`**: for inputs that make it inconsistent, such as a NaN,
ECMA-262 fixes no order, the translation fixes that of its merge sort.

## Backends

Both backends write the functions `SequenceFusion` and the JavaScript frontend add as any function of
the module, in every profile: a fused pipeline is a loop everywhere; an escaping sequence is an iterator
- `yield return` in C# from `net2.0` on, `function*` from ES2015 and the state machine of
[sequences](sequences.md) in ES5; the sort is the helper `StableSort` in every profile, since
`Array.Sort` and `List.Sort` are unstable and ECMA-262 2015 and 2017 do not require a stable `sort`.
No operation needs a row of a capability table, and no profile refuses one (`PLY1053`, `PLY1152`).
Where a target library has the same operation natively - `Enumerable.*` from .NET 3.5, `Enumerable.Zip`
from .NET 4.0, a stable `Array.prototype.sort` from ES2019 - a row of the backend's library table (#1353) is where a
native replacement belongs.

## Known differences

- .NET 10 has fast paths for an `IList<T>` source that skip calls a plain lazy enumeration makes:
  `Select(f).Skip(n)` of an array does not call `f` for the skipped elements, `OrderBy(k).Count()` calls
  no key function, and `OrderBy(k).First()` computes the key while it pulls each element. The
  translation makes the calls of the plain enumeration in all of them; the fixtures stay off these paths.
- A `map` over a list that a callback shrinks leaves the default value where JavaScript leaves a hole.
