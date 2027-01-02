# Collections

Lists, maps and sets: C#'s `List<T>`, `Dictionary<TKey, TValue>` and `HashSet<T>`, and JavaScript's
arrays that change their length, `Map` and `Set`. They look interchangeable and are not. Three
differences change results: the order a map enumerates in, which keys are equal and which key a
map keeps, and what a change does to a loop that walks the collection. The IR states all three, so
a translation is never "correct up to ordering": the generated program prints what the source
program prints.
Related: [repository README](../../README.md) · [optional values](optional-values.md) ·
[exceptions](exceptions.md) · [classes](classes.md) · [value records](records.md).

## The model

- **Types.** `IrType.List(T)` (`list<T>`), `IrType.Map(K, V, order)` (`map<K, V, order>`) and
  `IrType.Set(T, order)` (`set<T, order>`): references with an identity, never `null`. An element
  or a value is a scalar, a string, a class reference, a struct or a collection; a key or an element
  of a set is no struct. A key or an element of a set may be optional, except of a floating-point
  number (`map<str?, i32, insertion>`, #4345): the absent value is one key, equal to itself alone,
  with the Java hash 0. The interpreter and the C# backend keep such a map; every other backend
  refuses a module that has one. An element of a list may be an optional number (`list<u8?>`, #2676),
  which `ListRemoveLast` does not take yet; no other optional value is an element of a list yet.
- **Order** (`MapOrder`). `Insertion` is JavaScript's: the order keys were first inserted, a removed
  key gone, inserted again last (ECMA-262 §24.1, §24.2). `SlotReuse` is .NET's: entries in the order
  of their slots; a removal frees its slot, the next insertion takes the slot freed last, or else
  the next unused one; `Clear` frees every slot and forgets the freed ones.
  `JavaHash` is the JVM's `java.util.HashMap` and `HashSet` (#2777): the buckets of a table in index
  order, and in a bucket the keys in the order they arrived. `MapNew` and `SetNew` of this order take
  the initial capacity, an `i32`; the table, `tableSizeFor` of it, is allocated at the first
  insertion and doubles when the count passes three quarters of it, each bucket splitting into its
  low and high half in order; `Clear` keeps its size. A key's bucket is `h ^ (h >>> 16)` masked to
  the table, of Java's hash code: `String.hashCode`, an integer of 32 bits or fewer itself, a 64-bit
  one `(int)(v ^ (v >>> 32))`, `true` 1231 and `false` 1237, an object of a class with a value
  equality and no `Hash` of its own `31 * h + hash` folded over its `EqualityFields` from 0, as a
  Kotlin data class's `hashCode` does (#2817), every field one of these keys or a `double` or a
  `float` by the canonical bits Java's `Double.hashCode` and `Float.hashCode` take, a character by
  its code, an optional one 0 when absent (`IrCollections.HasJavaHash`, `HasJavaFieldHash`); no
  other key has this order. A ninth key
  in one bucket of a table of 64 or more would become a tree bin, whose order differs: it traps
  with `UnsupportedOperation`. A checked loop traps after any insertion, removal or clear. The
  interpreter, the C# and the Go backend keep this order; every other backend refuses a module that has it.
- **Key equality**, one rule for both orders: integers and truth values by value, strings by code
  unit, class references by identity - but an object of a class with a value equality
  (`IrClassType.Equality`, a Kotlin data class, pair or triple, #2817) by that equality, hashed by the
  class's `Hash` or its `EqualityFields`, also where the key type is a base class or an interface of it - floating-point numbers by `Equals` - every NaN equals every
  NaN, `+0` equals `-0`. A map or a set keyed by value is written by the C# backend, whose `Dictionary`
  and `HashSet` call the class's `Equals` and `GetHashCode`, and by the Go backend (#4665); every other backend refuses
  it, as it refuses `JavaHash` (`IrCollections.CSharpOnlyKeyed`). Inserting a key equal to a present one keeps the **present key** and
  replaces the value. The JavaScript frontend inserts a floating-point key as `k + 0`, which is how
  a `Map` stores `-0` as `+0`.
- **Enumeration** (`IrForEachCollection(collection, mode, element, value, body)`; the element of a
  map is its key). `Checked` is .NET's: a list traps with `CollectionModified` at the next step
  after any change - also after the last pass; a map or a set after the insertion of a new key, not
  after a removal, a clear or the replacement of a value (.NET Core 3.0 and later). `Live` is
  JavaScript's: a list is walked by index up to its current length; a map or a set visits what is
  inserted during the walk and skips what is removed before it is reached.

The example of the order: insert 1, 2, 3, remove 1 and 3, insert 4, 5, 6.

| Step | .NET slots | enumerated | JavaScript | enumerated |
| --- | --- | --- | --- | --- |
| insert 1, 2, 3 | `[1, 2, 3]` | 123 | `1, 2, 3` | 123 |
| remove 1, 3 | `[_, 2, _]`, freed 2 then 0 | 2 | `2` | 2 |
| insert 4, 5, 6 | `[5, 2, 4, 6]` | **5246** | `2, 4, 5, 6` | **2456** |

The slot order is the behaviour measured on .NET 10, and the free list of the .NET Framework 4.8
reference source (`Dictionary.Remove` links the freed entry as the new head of the free list).

## Operations

`IrCollection(op, type, arguments)`, the collection first; `IrCollectionOp`:

| Kind | Operation | Value | Traps |
| --- | --- | --- | --- |
| list | `ListNew` (with the number of elements to make room for as an operand where O0648 gives it one; no program sees it), `ListFromArray`, `ListOf` (a list of the operands, for elements no array holds: objects, arrays; #1365), `ListCount`, `ListCopyToArray` | the list, its count, a new array | - |
| list | `ListGet`, `ListSet`, `ListRemoveAt`; `ListInsert` (0 … count) | the element; nothing | `ArgumentOutOfRange` outside |
| list | `ListAdd`, `ListClear` | nothing | - |
| list | `ListRemoveLast` (`pop`) | an optional element, `null` for references, none when empty | - |
| list | `ListContains`, `ListIndexOfEquals` | by `Equals`: a NaN is found | - |
| list | `ListIndexOfStrict` | by `==`: no NaN, `-0` found as `0` | - |
| list | `ListIncludesSameValueZero` | SameValueZero: a NaN is found, references by identity | - |
| map | `MapNew`, `MapCount`, `MapContainsKey`, `MapPut`, `MapRemove` (was present), `MapClear` | | - |
| map | `MapGet` | the value | `KeyNotFound` |
| map | `MapTryGet` | an optional value, `null` for references | - |
| map | `MapAdd` / `MapTryAdd` | nothing / whether it inserted | `DuplicateKey` / - |
| set | `SetNew`, `SetCount`, `SetAdd` (was absent), `SetRemove` (was present), `SetContains`, `SetClear` | | - |

`KeyNotFound` throws `KeyNotFoundException`, `DuplicateKey` an `ArgumentException`,
`CollectionModified` an `InvalidOperationException` ([exceptions](exceptions.md)).

## C# frontend

| Construct | IR | Status |
| --- | --- | --- |
| `List<T>`: `new()`, `new(array)`, initializers, collection expressions, `Add`, `Insert`, `RemoveAt`, `Clear`, `Count`, the indexer (also `l[i] op= v`), `Contains`, `IndexOf`, `ToArray` | `List` | supported |
| `Dictionary<K, V>`: `new()`, `{ k, v }` (`Add`) and `[k] = v` initializers, the indexer (`Get`, `Put`, `d[k] op= v`), `Add`, `TryAdd`, `ContainsKey`, `Remove`, `Clear`, `Count` | `Map(SlotReuse)` | supported |
| `d.TryGetValue(k, out var v)` inside an expression (#4533): behind `&&` or `\|\|`, in `?:`, the condition of a loop, a returned value | of a value type `not IsNone(v := MapTryGet)`, one lookup; `v` is read as the value it holds where the key was found, as that or the default value elsewhere. Of an object `not IsNull(v := MapTryGet)`, or a `null` of its own where `v` may be read for a missing key. Of an array, a string or a collection `ContainsKey` and `v := MapGet` | supported; `if (d.TryGetValue(k, out var v) && c) S` is the row below with `if (c) S` in it, `out _` and a `v` nothing names are `ContainsKey`; an array, a string or a collection that may be read for a missing key, a value type in a variable that exists already or is written again, and a `v` of a loop a function in it keeps are `PLY1002` |
| `d.TryGetValue(k, out var v);` as a statement (#4533) | `v = MapTryGet ?? default`, of an object `ContainsKey ? MapGet : null` | supported, also into an existing variable; an array, a string or a collection is `PLY1002` |
| `d.GetValueOrDefault(k)`, `d.GetValueOrDefault(k, v)` (#4534) | of a value type `MapTryGet ?? v`; of an object `ContainsKey ? MapGet : null`; of a reference with a default value, and `d.GetValueOrDefault(k) ?? v` of an array, a string or a list, `ContainsKey ? MapGet : v` | supported; a default value that may do something or trap, and an array, a string or a collection that may be `null`, are `PLY1002` |
| `if (d.TryGetValue(k, out var v)) … else …`, also negated | `ContainsKey`, `Get`; the default value where the key is missing. An array, a string or a collection gets no value there (#3745) | supported; an array, a string or a collection that is read where the key is missing, which .NET sets to `null`, is `PLY1002` |
| `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IList<T>` of a list or a new array, `l.AsReadOnly()` as one of them (#4049) | the `List` itself, `ListFromArray` of a new array; the caveat `cs-list-interface` | supported; an array something else holds, a set and a list of another element type are refused |
| a field or an automatic property of a class that holds a collection of objects, structs, strings, arrays or collections (#4050) | a field of the collection | supported; a record with one of anything but numbers compares by a [function of its own](classes.md) (#4406) |
| `HashSet<T>`: `new()`, initializers, `Add`, `Remove`, `Contains`, `Clear`, `Count` | `Set(SlotReuse)` | supported |
| a record class as a key of a dictionary or an element of a set (#4484), which .NET compares by its fields and the IR by identity | — | `PLY1002` |
| a capacity, `new List<T>(n)`, as the only argument of any of the three (#3045) | the creation without it; `if (n < 0) throw new ArgumentOutOfRangeException()` in front of the statement unless its form shows it is not negative: a constant, a `Length` or `Count`, a `byte`, `ushort` or `char`, and `/`, `%`, `>>`, `&` on such | supported; a check that C# takes only sometimes, again, or behind something that could trap or change is refused |
| `l.AddRange(s)` of an array, a span or a list, also `l` itself, as a statement (#3051) | a counted loop of `Add`, up to the count `s` has before it; `s.ToArray()` and `a[i..j]` without the copy, except in an `async` method and an iterator; elements written out, `[a, b]` or `new T[] { a, b }`, are one `Add` each, all evaluated before the first | supported; any other sequence, an array of a derived class and a spread are refused |
| `new List<T>(s)` of a list, a set, `d.Keys`, `d.Values` or a sequence of LINQ, `new HashSet<T>(s)` of an array, a list, `d.Keys`, `d.Values` or a sequence (#3290), also with an initializer behind | of a list `ListFromArray(ListCopyToArray(s))`, of a sequence `ToList`; any other the empty collection, then a loop over `s` that adds each element, in front of the statement | supported; a table of numbers that is only copied stays a constant of the module; a copy made by a loop only where C# always evaluates it, and after nothing that could change or trap; `new HashSet<T>(set)`, which copies the free slots too, `new Dictionary<K, V>(d)` and a source of another element type are `PLY1002` |
| `[.. s]`, a collection expression that is one spread (#3064), of an array, a table, a span, a list or a sequence of LINQ | as an array `ToArray` of the list, the view or the sequence, one copy also where `s` is a copy itself; as a span that array, viewed; as a list `ListFromArray` or `ToList`, of a list, a span or a table the loop of `AddRange` | supported; a list made of a list, a span or a table only as the value of a variable, an assignment or a `return`; one of elements of another type, of a `string`, a set or a dictionary, and the copy of an array of anything but numbers are refused |
| `[.. a, x, .. b]`, spreads and elements in any order (#3071) | made in front of the statement: of numbers one array of the length of all parts, `ArrayCopy` or `ViewCopy` for each array or span, a counted loop for each list, a store for each element; as a list, `ListNew` and the parts appended; anything else as an array is that list, copied. Up to three parts that end with the last spread are evaluated before the first is copied; of more, where one changes a part in front of it, each is appended before the next is evaluated, as the C# compiler does. `return c ? x : [.. a, y]` is an `if` with two returns | supported where C# makes it always, once and behind nothing that may trap or change, in the condition of a `while` in every pass (#3099); in the condition of a `for` or `do`, an arm of any other `?:`, a `switch` expression or `AddRange`, and with a sequence of LINQ among the parts, it is refused |
| a `System.IO.MemoryStream` that only collects output (#3055, #3948), in a variable, a parameter, a field, a property or a result, created empty or with a capacity; `WriteByte`, `Write` of an array, a part of one, a span or elements written out, `WriteTo` another one, `ToArray`, `Length` and `Position` read, `Flush`, `Dispose`, `Close` | `List` of `u8`; `Flush`, `Dispose` and the end of a `using` are nothing, and the caveat `cs-disposed-stream` says where something may still write to a stream that is disposed, which .NET refuses | supported; a stream over an array, `null` for one, `Position` set and a member that reads make it a [class of the module](streams.md#streams-of-a-c-source) (#3950); an object initializer and `GetBuffer` are refused; an array that is `null` traps, where .NET writes nothing |
| `new T[n][]` in a variable, a field or an auto-property, or as a row, `a[i] = new T[m][]`, whose rows the statements behind it give on every path before one can be read (#3122, #4343): a `for` over the rows, upwards or downwards, `a[0] = …; a[1] = …`, `var r = a[i] = …`, a store in both branches of an `if`, for a member in its constructors | `IrNewArray` of the array of rows, then the stores as they are. Until the last row is given the array is only measured or read at a row that has its value; the loop has no `break` and no `continue` in front of the store; nothing writes its counter or what its count names, a variable or a member that keeps the value of its constructor; no other name reaches the array | supported; any other, `list.Count` as the count and rows another method gives among them, is refused |
| `foreach` over a list, a set, a dictionary (`kv.Key`, `kv.Value`, `var (k, v)`), `d.Keys`, `d.Values` | `Checked` | supported |
| a comparer, `SortedDictionary`, `SortedSet`, `Queue`, `Stack`, `LinkedList`, any other member | - | `PLY1002` naming it |

## JavaScript frontend

An `Array` that changes its length - `push` (of one or more values), `pop`, `splice(i, 1)`,
`splice(i, 0, x)`, `a.length = 0`, `a[a.length] = x` - or that is searched with `indexOf` or
`includes` is a list; one that never changes its length stays an array. One array is one list
wherever it is held: a variable assigned to such a list, an argument passed for one, a returned
variable and the result of a function of the file become lists as well. A list and a typed array
in one place are `PLY1105`.

| Construct | IR | Status |
| --- | --- | --- |
| `a[i]`, `a[i] = v`, `a[i] op= v`, `a[i]++`, `a.length` | `Get`, `Set`, `Count`; a read or write outside traps (caveat `js-oob-read`) | supported |
| `a[i]` and `a[i] = v` of a list of objects outside it, as a cache `const hit = CACHE[m]; if (hit) return hit; CACHE[m] = made` (#3372) | the read is `i` in range `? Get : null`, unguarded at the variable of a loop the length bounds; a store past the end first `Add`s null references up to the index, so the holes read null, and a store far past the end grows the list | supported where the module never tells `null` from `undefined` at the value; a read whose value, or the variable it is declared or assigned to, meets `=== null`, `!== null`, `typeof`, or `=== undefined` where it may be null, stays the element itself, which traps outside the list as before, and a store into such a list keeps the trap past the end |
| `kHat[(r + 3) % 4] = ByteCombineBits(…)`: a store past the end of an Array of arrays - typed arrays, Arrays of numbers - built by index (#3952) | a store past the end first `Add`s null references up to the index; the element type takes `undefined`, as the holes of a list of numbers do (#2732) | supported: indexing a hole traps, as JavaScript throws a TypeError on an element of undefined; a strict or loose comparison, a test for truth, a variable or a parameter, a stated one as well, sees the hole as `undefined`, never as `null`. `forEach`, `map`, `filter`, `flatMap`, `some`, `every`, `reduce`, `reduceRight` and `sort` of an Array of arrays or numbers that may have holes are `PLY1102`: JavaScript does not run the callback on a hole, and the list cannot tell one from a stored `undefined`; `find` and `findIndex` visit it |
| `push`, `pop`, `splice(i, 1)`, `splice(i, 0, x)`, `a.length = 0`, `a[a.length] = x` | `Add`, `RemoveLast`, `RemoveAt`, `Insert`, `Clear`, `Add` | supported |
| `a.length = n`, `this.q.length = k + 1` (#2738, #2806) | the list, then the length; one that is no integer from 0 to 2^32 - 1 throws the RangeError `Invalid array length` (ECMA-262 §10.4.2.4), which a `catch` catches; `RemoveAt` of the last element while the list is longer, then the `Add` of the elements `new Array(n)` of the list holds - the value a new array holds, the null reference for objects - where JavaScript has holes; a list of records, for which there is no such value, throws the RangeError of a store past the end of a list (#2732) | supported; `a.length += 1` is refused |
| `push(...a)`, `push(x, ...a, ...b)`, `a.push.apply(a, b)` (#2342) | the arguments into one array, left to right, as an array literal spreads them; then `Add` of each element | supported |
| `a.splice(s, d, x, y)`, `a.splice(s, d, ...b, x)` of a list (#2737, #2808) | the receiver, the start, the count, then the values gathered into a list of their own, left to right, a spread one element by element, so a spread of the list itself sees it before the change; then the start clamped as ECMA-262 §23.1.3.31 clamps it, at most `d` elements from there removed and the values inserted there in order | supported; a spread start or count is refused |
| `[...rows, x, ...more]` of a list of arrays, objects or collections (#2737) | a new list, each value and each element of a list or array of the same element type added left to right | supported; a spread of elements of another type is refused |
| Rows that are arrays where a parameter takes rows that are lists, or lists where it takes arrays: `this._s2v([...this.aad, this.inputBuffer])`, `this.findPosition(this.square1, c)` (#2759) | a new list or array of copies of the rows, each copied into the kind the parameter takes, its numbers widened where the parameter takes wider ones, null kept null; a literal that spreads such rows spreads the copies | supported where the function reads the parameter and its rows only: an element or the length nobody writes, a null test, `slice` and the other methods that write nothing, a spread or a `for…of` of a row, a local or a parameter of a function of the file read the same way; a function that writes a row, itself or through one it hands it to, or a method a class below replaces, is refused |
| A fresh copy of rows that are arrays a variable of rows that are lists takes, as a list is added to it: `const s2vInput = aadArray.slice(); s2vInput.push(plaintext);` (#2810) | a new list of copies of the rows, each copied into the kind the variable takes, its numbers widened where it takes wider ones | supported for a `slice` or a `concat` of variables that a declaration takes, where every other use of the variable reads its rows only or adds, stores or shortens the list, every other use of what it copies reads its rows only, and nothing between the copy and its last use writes a member or calls a function that does not take the copy; a row written through the copy, the original or another name while the copy is in use, or handed to a function that writes it, a second `slice` or an `indexOf` of the copy, a copy of a field, and a copy an assignment takes are refused |
| A literal of arrays another place may hold - a parameter, one that may be null, a field, a call result - where a parameter takes rows that are lists: `Shake([seed, Le32(attempt), pub], n)` (#3827) | a new list of copies of the rows, null kept null; a method the rows are handed to is found on its receiver as the function that calls it types it | supported where the function, and every function or method it hands a row to, reads the rows only, as for #2759; one that writes, steps or fills a row stays `PLY1102` |
| `indexOf`, `includes`, `[]`, `new Array()`, `[...a]`, `for…of` | `IndexOfStrict`, `IncludesSameValueZero`, a new list, a copy, `Live` | supported |
| a new array nothing else holds where a list is expected (#2387): a literal, `new Array(n)`, one filled, a copy (`slice`, `concat`, `map`, `filter`, `Array.from`), `null`, a choice between such, or the result of a function, of a method of `this` or of a function called where it is written whose every `return` is one or a local such an expression starts that the function only indexes, measures, grows, copies, loops over and returns | `ListFromArray` of it, `null` staying `null`; no one else sees the copy | supported |
| such a new array of integers of another element type where an array or list of integers is expected, every element of a known range the expected element holds (#2391): `new Array(n).fill(0x61)` where bytes are, or an array a function called where it is written builds | a new array of the expected element type the elements are copied into, then `ListFromArray` where a list is; a copy of an array a parameter holds, or of elements of no known range, stays refused | supported |
| an array another place may hold - a parameter, a field, a local handed to a call or a closure - where a list is expected | - | `PLY1102` |
| `new Map()`, `new Map([[k, v], …])`, `get` (an optional value), `set`, `has`, `delete`, `clear`, `size` | `Map(Insertion)` | supported |
| `new Set()`, `new Set([…])`, `new Set(array)`, `add`, `delete`, `has`, `clear`, `size` | `Set(Insertion)` | supported |
| `for (const [k, v] of m)`, `m.entries()`, `m.keys()`, `m.values()`, `for (const x of s)` | `Live` | supported |
| a spread argument of another method or call, `apply` on another receiver, another length or splice, the value of `push`, `set`, `add` or `splice`, `pop` or `get` of strings as a value, `indexOf` of records, a `Map` keyed by object literals, `WeakMap`, callbacks (`map`, `filter`, `sort`, `forEach`) | - | `PLY1102` naming it |

## C# backend

| IR | net2.0 | net3.5 … netstandard2.0 | netstandard2.1 … net10.0 |
| --- | --- | --- | --- |
| `List`; `Checked` loop | `List<T>`; `foreach` | same | same |
| `List`; `Live` loop | `for` reading `Count` before every pass | same | same |
| `pop`, `indexOf` on floats, `includes` on references | helpers `PopValue`/`PopReference`, `IndexOfStrictDouble`/`IndexOfStrictSingle`, `ContainsReference` | same | same |
| `Map(SlotReuse)` | `Dictionary<K, V>`; the nested `KeyedSlots<K, V>` where a checked loop's body may change a map or a set (.NET Framework refuses a removal there) | same | `Dictionary<K, V>` |
| `Set(SlotReuse)` | `KeyedSlots<T, bool>` (no `HashSet<T>`) | `HashSet<T>`; `KeyedSlots` as for the map | `HashSet<T>` |
| `Map`/`Set(Insertion)` | `Dictionary`/`HashSet` where no removal is reachable and no live loop's body may change one - then the slots are in the order of insertion; otherwise `KeyedSlots` without reuse | same | same |
| `Map`/`Set(JavaHash)` | the nested `JavaSlots<K, V>`: the JVM's table over slots, a treeified bucket a `NotSupportedException` | same | same |
| floating-point keys | the nested comparer `FloatKeys`/`SingleKeys` (.NET Framework hashes NaNs and zeros apart) | same | `EqualityComparer<T>.Default` |
| `TryAdd`; `TryGet` | helper `TryAdd`; helpers `FindValue`, `FindReference` (`FindSlotValue`, `FindSlotReference` on the slots) | same | `Dictionary.TryAdd` |

`KeyedSlots` is a public nested class, since a public function may take or return such a map (#1791). A loop over `KeyedSlots` walks its slots by index, skips the empty ones and, when checked, compares
the version - the count of insertions of new keys - before every step. Rows: `List<T>` (net2.0),
`Dictionary<TKey,TValue>` (net2.0), `HashSet<T>` (net3.5), `Dictionary<TKey,TValue>.TryAdd`
(netstandard2.1), `Dictionary<TKey,TValue> enumeration of .NET Core 3.0` (netstandard2.1),
`EqualityComparer<double>.Default normalising NaN and -0` (netstandard2.1),
`OrderedDictionary<TKey,TValue>` (net10.0, recorded; the slots stand in for it).

## JavaScript backend

| IR | es5 | es2015 … es2022 |
| --- | --- | --- |
| `List` | `Array`: `push`, `pop`, `length`, `indexOf`; helpers `$lget`, `$lset`, `$linsert`, `$lremoveAt` that trap outside the list; `$lindexEq`, `$lindexBy` for `Equals` | same |
| `includes` | helper `$lincludes` | native from es2017 (ECMAScript 2016), helper at es2015 |
| `List` under a checked loop whose body may change a list | every change through `$lvadd`, `$lvset`, `$lvinsert`, `$lvremoveAt`, `$lvpop`, `$lvclear`, which count in `$v`; the loop compares with `$lvcheck` before every step | same |
| `Map`/`Set(Insertion)` | `$Keyed` without reuse | `Map`/`Set`, walked by their iterator |
| `Map`/`Set(SlotReuse)` | `$Keyed` with reuse | `Map`/`Set` where no removal is reachable, the keys are no floating-point numbers and no checked loop's body may change one; otherwise `$Keyed` |
| `Get`, `Add`, `TryAdd`, `SetAdd` | `$mget`, `$madd`, `$mtryadd`, `$sadd` | same |
| checked loop over `$Keyed` | by slot, `$mvcheck` before every step | same |

`$Keyed` has the methods of `Map` and `Set` and keeps its entries in slots - the key as inserted,
so `-0` stays the key where .NET keeps it - with the order of either language; a key is found by
its type and text, a pair of 64-bit halves by its halves, an object by an identifier it is given.
Rows: `Map`, `Set`, `.entries`, `.keys`, `.values`, `.next` (2015, `$Keyed`), `.get`, `.has`,
`.delete`, `.clear`, `.add`, `.push`, `.pop`, `.splice`, `.slice`, `.map` (5), `.includes of an
array` (2016, `$lincludes`).

## C++ backend

A list is a `std::vector`, by value where it has one name and as a `std::shared_ptr` where it is shared
([optional values](optional-values.md)). An element is read and written through `ply_at`, which throws
`std::out_of_range` outside the list; its test is inlined and throws in a function of its own, so a loop holds a comparison
and no call (#3502). A length compared with zero is `empty()`.

A new list that a counted loop appends to is given its capacity in front of the loop (#3604):
`list.reserve(data.size())`, `list.reserve((data.size() + 3) / 4)` for a step of 4. `ListReserves` asks for the
number of elements only where the counter ends at the length of an array, a view, a list or a string, at a
constant up to 65536, literal or named, or at the smaller of two such, and where nothing leaves the loop early.
A number the program is only given, a parameter, a variable or a field, is reserved where the body does nothing
but append values that cannot throw, `list.reserve(static_cast<std::size_t>(std::max<std::int32_t>(n, 0)))`
(#3750). In front of any other loop it is not: one up to `int.MaxValue` that throws in its third pass must not
ask for all of that memory.

A loop that appends the element at one index of a list to another list and removes it there, `k` times, is
`ply_list_take(taken, list, index, k)` (#3610): one `insert` and one `erase`, so the rest of the list moves
once and not `k` times. `splice` of JavaScript arrives as this loop. A range that ends outside the list, or two
names for one list, runs the loop as it was.

A `while` that takes block after block from the front of a list of numbers or truth values, `splice(0, n)` until
the buffer is too short, would still move the rest once a block. Where nothing else in the loop can see the list,
C++ reads it from an offset (#3749):

```cpp
for (PlyFront<std::uint8_t> ply_front1(*this->input_buffer); static_cast<std::int32_t>(ply_front1.size()) >= 16;) {
  std::vector<std::uint8_t> block = ply_front1.take(16);
```

`PlyFront` erases what was taken in its destructor, so the list is shortened behind the loop, a `break`, a
`return` and an exception alike. `CppFronts` asks for a loop that uses the list for its length and its blocks
only, and for a list without a second name: a field that is only ever given new lists, is handed to nothing that
keeps it and is named by no function the loop may call, or a variable with a new list of its own. A loop that
calls a function value, an iterator or an asynchronous function stays as it is.

A write of JavaScript at the length of a list appends, so the frontend gives a test of the index with an
append on one side. Where the index is known to be inside, `CppListStores` leaves the write alone, and what
only the test and the two writes shared is written in its place (#3495): `ply_at(x, a) = ply_at(x, a) ^ t`.
It is known behind a read or write of the element, behind the append itself, and where a condition compared
the index with the length; it is forgotten when a variable, field or global it names is written or a list of
the type may get shorter, also in a function that is called.

## Perl backend

A list is an array reference, a map and a set are hash references, `$m->{$k}`, read by perl's own subscript. perl
keeps no order of a hash, so a type the module walks somewhere has a record of its order beside each hash (#4430):
the keys as they were put in, by slot, the slot of each key's text, the freed slots and the number of insertions.
Such a map is made by `_ply_keyed({})`, and only the insertion of a new key, a removal and a clear go through a
helper; the value of a key that is there is written in place. A map nothing walks stays a hash alone.

| IR | Perl |
| --- | --- |
| loop whose body changes nothing | `for my $k (@{$_order->[0]})`; with a test for empty slots where the module removes from the type |
| loop whose body may change what it walks | slot by slot, up to the count at each step; a checked one dies with `InvalidOperation` before the step behind an insertion |
| `SlotReuse` | an insertion takes the slot freed last; a clear drops the slots |
| `Insertion` | an insertion takes the next slot; a clear drops the slots, or empties them where a live loop may go on behind them |
| key of a floating-point number | as many digits as tell it from every other; every NaN is one key, both zeros are one |
| key that is an object | its address; the record holds the object, so a map or a set of objects always has one |
| key that is an exception | refused, `PLY1751`: the text of a library exception does not tell it from another |

A loop gives the keys as they were put in, a number as a number. The record ends with its hash. A hash a caller
made itself is walked in the order of its sorted keys; keys a caller wrote past the helpers follow the others.

## Go backend

A list is a pointer to a slice, `*[]T`, which `append`, the index, `range` and the package `slices`
work on ([Go backend](../architecture/GO-BACKEND.md#lists), #2890). A checked loop that may take a step
behind a change of a list of the type is `PLY2160`; one that is left behind the change is a loop as any other
(#4439). Maps and sets are Go's `map`, or, where a loop of the module walks one of the type or a key may be a
NaN, a map of entries linked in the order of insertion ([Go backend](../architecture/GO-BACKEND.md#maps-and-sets),
#3088); where the module removes from a map in .NET's order that it walks, a slice of slots with the freed ones
taken again (#4441). A checked loop that may take a step behind an insertion is `PLY2160`. One in the JVM's order
that is walked is the table of buckets itself, whose loop counts the changes and traps as the model says (#4578).

## Visual Basic .NET backend

A list is a `List(Of T)` (#3220), a map a `Dictionary(Of K, V)`, a set a `HashSet(Of T)` (#3343); a loop over them is
`For Each` ([Visual Basic backend](../architecture/VISUALBASIC-BACKEND.md#visual-basic-net)). A loop in JavaScript's
order over a map or a set of a type the module removes from, and a live loop that may change what it walks, are
`PLY2657` (#3347).

## JVM backend

A list whose elements are numbers, booleans or enums is an object of a class of the translation that
holds a growing primitive array, so no element is boxed
([#3054](https://github.com/Hawkynt/Polypiler/issues/3054)). There is one class for each element
type of the JVM, beside the class of the module: `<Module>$BooleanList`, `$ByteList` (`i8`, `u8`),
`$ShortList`, `$CharList` (`u16`), `$IntList` (`i32`, `u32`), `$LongList`, `$FloatList` and
`$DoubleList`. A list of references, an optional number among them, is a `java.util.ArrayList`, or a
subclass of it that counts its changes (below), a map a `LinkedHashMap`, a set a `LinkedHashSet`; a
map or a set whose loops may change it, or whose slots are used again, is a table of the translation
(below).

| IR | list of numbers | list of references |
| --- | --- | --- |
| `ListNew`, `ListOf`, `ListFromArray` | `new`, `of(T...)`, which keeps the array, `copyOf(T[])` of an array something else may name (below) | `new ArrayList()`, `add` |
| `ListGet`, `ListSet`, `ListAdd`, `ListInsert`, `ListRemoveAt`, `ListClear`, `ListCount` | `get`, `set`, `add`, `insert`, `removeAt`, `clear`, `size` | the methods of `ArrayList` |
| `ListCopyToArray` | `toArray()` | a loop |
| `ListIndexOfStrict` | `indexOf`, by `==` | `indexOf`, by `equals` |
| `ListIndexOfEquals`, `ListContains`, `ListIncludesSameValueZero` | `indexOfSame` of a `float` or `double`, which finds a NaN; `contains` | `indexOf`, `contains` |
| a live loop | by index up to the size at each step | the same |
| a checked loop | `checkUnchanged` before every step; `set` counts as a change where the module has such a loop | the same where its body may change such a list (below); else the iterator |

An index outside the list throws `IndexOutOfBoundsException`, or the module's own
`ArgumentOutOfRangeException` where a handler asks for the class
([exceptions](exceptions.md#jvm-bytecode)); a changed list in a checked loop
`ConcurrentModificationException`, or `IllegalStateException` where a handler asks for
`InvalidOperationException`. Java code makes such a list with `Module$IntList.of(1, 2, 3)` and
reads it with `toArray()`.

A list keeps the array it is made of where nothing else names that array
([#3699](https://github.com/Hawkynt/Polypiler/issues/3699)): `new T[n]`, an array literal, the copy of
a list or a view, the code units of a string, and the result of a function that returns only such
arrays, also one a local held while the function filled it. The array of a local is kept too where the
list is what the function returns, unless a `finally` or a `using` runs after that. Any other array is
copied: a parameter, a global, a field, an element, a local with a second name.

The iterator of an `ArrayList` sees neither a `set` nor a removal in the last pass but one. So a list
type of references is a **counted list**, `<Module>$CountedList`, where the module has a checked loop
over it whose body may change a list of that type, by the rule of the linked tables below
([#3077](https://github.com/Hawkynt/Polypiler/issues/3077)). It extends `ArrayList` and counts `set` as
a change too; one that fails, outside the list, is none.

The iterator of a `LinkedHashMap` does not go on after a change. So a map or set type is a **linked
table** where the module has a loop over it whose body may insert into, remove from or clear a
collection of that type - itself, in a function it reaches, or in a function value, a method of an
interface or a lazy sequence, of which nothing is known
([#3078](https://github.com/Hawkynt/Polypiler/issues/3078)). Its class `<Module>$LinkedTable` keeps a
`HashMap` of the keys over entries (`<Module>$LinkedEntry`) in the order of their insertion.

A type with the order `SlotReuse` is a **slot table**, `<Module>$SlotTable` over `<Module>$SlotEntry`,
under the same rule, and also where the module both removes a key from one and has a loop over one
([#3076](https://github.com/Hawkynt/Polypiler/issues/3076)); without a removal its slots are in the order
of insertion, and it stays a `LinkedHashMap` or `LinkedHashSet`. Its entries never move: a removed one
is emptied and waits, the last one first, for the next key, and after `clear` the keys take the entries
from the first one again. Both classes have the same methods.

| IR | linked table, slot table |
| --- | --- |
| `MapNew`, `SetNew`; `Count`; `ContainsKey`, `Contains` | `new`; `size`; `contains` |
| `MapPut`; `MapAdd`, `MapTryAdd`, `SetAdd` | `put`; `add`, which tells whether the key was new |
| `MapGet`; `MapTryGet` | `require`, which throws `NoSuchElementException`; `get`, `null` for a missing key |
| `Remove`; `Clear` | `remove`, which tells whether the key was there; `clear` |
| a live loop | linked: entry by entry; a removed one keeps its way to the one before it, from where the loop goes on, and what was inserted is behind the last. Slots: entry by entry, over the empty ones |
| a checked loop | the same, and `checkUnchanged` before every step: only the insertion of a key counts |

## Windows Batch backend

For a closed Int32 kernel with a finite pool of string keys, the `cmd` target has a compact
`Dictionary<string, int>` lowering. It assigns numeric IDs to
non-null keys from a finite set of literals using ordinal UTF-16 equality. An empty key, differently
cased keys, and distinct Unicode code-unit sequences can each have their own ID. A conditional or
local can select a key from that set.

Map references carry a map ID, so an alias updates the same entries. A slot stores the integer value
and its presence follows the environment variable's existence, including for zero. A new map clears
its owned slots under `SETLOCAL` and initializes its count. The generated commands use numeric IDs
when addressing an entry, make no external calls, and restore the caller's environment on return.

The supported operations are allocation, assignment, `Add`, indexer reads, `ContainsKey`, and
`Count`. A missing read or duplicate `Add` exits with status 97 and a `PLY_BATCH_TRAP` marker on
standard error. The shared 512-slot budget counts array elements, one slot per potential key per map
allocation, and each map's count. The compact lowering reports `PLY2850` when this budget is
exceeded. Other supported dictionary shapes use the general CMD runtime.

## Known differences

- A JavaScript read or write outside a list traps where JavaScript reads `undefined` or leaves a
  hole (caveat `js-oob-read`).
- `m.get(k)` is always an optional value; a `has(k)` test before it proves nothing to the import yet.
- `pop` and `get` of strings are refused as values: the IR has no optional string yet.
- `ToArray`, `FromArray` and `[...a]` of a list of class references are refused: the IR has no array
  of class references yet.
- `OrderedDictionary<TKey,TValue>` is not written for net10.0 yet; the nested slots stand in for it.
