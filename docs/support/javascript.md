---
name: JavaScript
table: languages
order: 20
dialect: Frontend: ES2022 scripts and modules. Backend: ES5, ES2015, ES2017, ES2020, ES2022 as ES module, CommonJS module or script; Node
reads: partial
writes: partial
sources: javascript
targets: javascript
---

# JavaScript

Prototype subset.
The frontend imports plain JavaScript without annotations:
every number is a double computed as ECMA-262 computes it,
and a variable,
a parameter of a function nothing outside calls or a result is an `int32` or `uint32` where the program proves it — where every value that reaches it comes from a bitwise operator,
`>>> 0`,
`Math.imul`,
`Math.clz32`,
a typed array,
a `length`,
an integer literal or `+`/`-` directly under a coercion (a product is never narrowed).
JSDoc (`int8` to `uint64`,
`number`,
`float32`,
`boolean`,
every typed array,
and the spellings of Cipher's framework:
`byte`,
`int`,
`bool`,
`string`,
a class of the file,
`T|null` and arrays of arrays or of objects;
a union of them,
`string|uint8[]`,
that a `typeof` test of a method separates makes a method per alternative,
C# overloads and in JavaScript,
Python and Perl one method that tests the value (#2744)) states the contract of a parameter,
a setter stated as a `BigInt` that turns a Number into one gets a method of a Number beside the property, and in JavaScript tests for it itself (#4775),
and a literal default (`f(a = 1)`) is what a call that leaves it out passes,
any other default (`f(a, n = a.length)`) what the function starts the parameter with where the argument is `undefined`,
in parameter order (#2422),
and a call of the file that leaves out a parameter without one passes `undefined`,
which a function the file alone calls then takes besides the stated type (#2407);
without it an exported parameter is a double,
or the integer its function coerces it to,
which the import announces.
`BigInt` under `BigInt.asUintN(64, …)`/`asIntN(64, …)` is a 64-bit integer,
and so is `x & m` of a mask `m` from 0 to 2^64 - 1,
between 0 and `m` (#2651).
`BigInt(r)` of the counter of a loop up from a non-negative start is one of no sign,
which a stated `uint64` takes (#2850).
`Number` of a `BigInt` is the nearest double,
ties to even,
and the integer itself where the `BigInt` is proven one of 32 bits:
a mask `x & m`,
`BigInt.asUintN`/`asIntN` of up to 32 bits (#2430).
An Array or a list whose JSDoc states narrower numbers than reach it holds the wider ones wherever it goes:
the variable,
field,
parameter or result it is read from widens with it,
and a new copy is converted (#2428).
A stated `T[]` of numbers nothing in the file decides,
a parameter of a method only callers outside reach,
passed where JSDoc states elements that do not hold its own,
is an Array,
and the parameter takes the elements of both (#3540).
An Array written past its length is a list unless the write is proven inside it,
an array pushed into a list of lists is one of them,
and a typed array handed to a list a function only reads is copied into it (#2431),
as is a new typed array of integers or doubles - or one a local hands over and uses no more after,
but for its length - that reaches a place Arrays reach,
which is then the list of both;
a store into that list that the typed array would wrap,
and a change of its length,
are refused (#2688);
a field of Arrays and typed arrays that `Array.isArray` asks of carries the kind of its value beside it,
so the test gives node's answer (#2792);
a choice of the two, and a constant of one, store the kind of the side taken
where nothing before the store can change what the choice tests (#2850);
the Array a field holds is proven against every value the file stores into the field (#2482).
An Array of booleans is an array or a list of booleans (#2483);
fill of a whole Array of BigInts stores element by element as a statement as well (#2485);
`reverse`,
`shift`,
`unshift` and `splice(start[, count])` of a list act in place and yield what JavaScript yields (#2488);
`BigInt` of a string parses it as StringToBigInt does and a `BigInt` of no bound is written as text in any radix (#2489);
`new Array(n)` of strings holds empty strings until they are stored (#2490);
a static getter is read as a static method is called (#2494);
a call,
a `new` or a `super` that gives more arguments than parameters drops those whose evaluation has no effect,
and a `new` or `super` that leaves a parameter out passes `undefined` as a call does (#2495);
an Array spread as the last argument of a call of a function of the file gives it its parameters from there (#2507);
an Array of Arrays whose elements reach a list holds lists,
through a `for…of`,
an element read and the function or method that returns it (#2511);
`Uint8Array.from(a)` and the `from` of every typed array make what `new Uint8Array(a)` makes (#2515);
an array of narrower numbers a function only reads is copied into the wider array it expects (#2519),
`slice` of it counting as a read (#3542);
none of these copies is taken where a closure the function keeps reads the array past the call (#3787),
or where the call may write the array meanwhile (#4845),
which are refused;
a function of the file that only reads an Array is copied once per element type its calls pass when one is a typed array or stated,
named after it (`sha512Hash<u8[]>`, #2849);
a constructor function that gives its instances methods with `this.m = function (…) { … }`,
and one an object holds that `new A.B(…)` calls,
is a class,
and a method called with parameters left out passes them `undefined` (#2521);
`const [a, , b] = s` and `[a, b] = s` take an array,
typed array or list apart into names,
each the element at its place,
read once (#2524);
JSDoc's optional `[name]` and `[name=default]` state the parameter's type (#2525);
an optional `[name]` of an array,
a string or an object without a default is that type or `undefined` (#2936),
which a default of `null` makes optional (#2654);
`Array<T>` is `T[]` (#2529);
`boolean[]` is an Array of truth values (#2655);
`concat` of a stated `T[]` makes it an Array,
as `Array.isArray` does (#2657);
a getter that only returns `null` returns the type its setter states (#2526);
a stated `bigint[]` is the list,
Array or `BigUint64Array` the calls pass (#2527),
and arrays of BigInts or strings concatenate (#2528);
a `const` of `new ArrayBuffer(n)` only `new DataView` reads is its bytes,
and a DataView index that is a double is converted as ToIndex converts it (#2530);
typed arrays over such a buffer share its bytes,
a `Uint8Array` as the bytes and any other through little-endian loads and stores of its elements (#2926);
a `const` of `&&` or `||` that is read,
and only as a condition,
holds its truth (#2930);
`rows[r].push(x)` and the other changes of length of an array an element holds make the holder's arrays lists (#2532);
so does a write into a row,
`rows[k][r] = x`,
that is not proven inside the row,
and a copy by `slice()` or `Array.from` written past the length of what it copies is a list (#2513);
`n = list[i]++` steps an element of a list inside an expression (#2537);
whole doubles past the `uint8` a helper states for the Array it returns keep the Array one of doubles where JSDoc types are hints (#2514);
a module `const` of `true` or `false` is a constant (#2533);
an Array a list place takes through a function value is that list,
and an array and a list that meet at a parameter the function only reads are copied into its kind,
`slice` with positions of an array of `BigInt`s included (#2453).
A JSDoc integer type of a parameter is a hint:
the parameter holds the wider Numbers the calls of the file pass,
a `switch` on such a number chooses by `===`,
and `toString(radix)` of one writes the digits V8 writes;
`--jsdoc-contracts` checks the stated types instead (#2450).
A property a subclass declares is read through its base class (#2437),
as undefined of an object of a class above it where the file makes one (#2931),
one that unrelated subclasses declare alike as the class the object is, tested in turn (#3556),
as undefined of an object of none of them where the file makes one;
where only outside code can make such an object, of a class the file exports,
and the stores of the field read do not rule it out,
the read throws the TypeError where node goes on to fail on `undefined` at once,
a test of its truth counts the object as false,
and any other is refused by name (#4165),
an element stored into an Array a field holds widens the field (#2438),
and `**` of two `BigInt`s is exact,
a negative exponent the `RangeError` (#2443).
A top-level `require('./x.js');` loads a file for its effects (#2439),
as does a module the wrapper binds to a name it never reads (#2446).
`toUpperCase` and `toLowerCase` are Unicode 16.0's full case mapping,
the final sigma rule included,
as functions of the module over the tables the Python frontend's `str.lower` and `upper` share (#2470).
`replace` and `replaceAll` with a regular expression every match of which is one code unit of a class or a run of them (`/[^A-Z]/g`,
`/\s+/g`) are a walk over the code units (#2473),
and so is one anchored at one end, `/=+$/` or `/^perk[-_]?/` (#2854, #3524).
A string method whose translation reads an operand twice takes one with an effect,
`s.charAt(i++)` or a call,
evaluated once (#2477).
`s.localeCompare(t)` on ASCII strings is ICU's root collation,
its weights copied from CLDR 48's `allkeys_CLDR.txt`,
letters before case and the control characters ignorable,
as node gives it;
beyond ASCII it raises a `NotSupportedException` (caveat `js-locale-compare`),
and locales or options stay refused (#3007).
`new Uint8Array(a)` and the other typed arrays of an Array,
a list or a typed array copy its elements,
each converted as a store converts it,
`null` the length 0 (#2479).
`slice` of a typed array takes positions that are module constants or have an effect,
evaluated once (#2480).
[Module graphs](../reference/module-graphs.md):
a UMD factory,
a wrapper that assigns `module.exports` or a CommonJS file is imported with the files it requires (`require` relative to it),
of which only what it reaches;
what only probes the environment is folded away,
and what a module does at its top level,
with state or without,
runs once when it is loaded,
but for a call of a name it declares nowhere,
`Register(f)`,
which is the host's and which the import names as `js-host-call` (#3710)
([module state](../reference/module-state.md)).
A store to the `name` or the `length` of a class or a function that nothing reads throws node's `TypeError` where strict code runs it,
at the top level when the module is loaded,
and does nothing in a sloppy script (#2822).
What the Cipher framework writes ([#1365](../corpus/cipher.md)):
a function a required file declares is a helper whose parameters take what the graph passes;
what the file does not reach of a required file is left out, of an object inside an exported object as well (`Ops.Inner.f`, #4768);
a string that may be `null` and an optional number as a field;
a getter or setter a derived class declares again overrides the base class's,
and `this.key = …` calls the inherited setter;
a derived class without a constructor takes the parameters of the nearest one;
a frozen object of object literals of one shape (`Object.freeze({ HASH: { name: '…', … } })`) is a class of read-only fields whose members are read as new objects;
`typeof` of a value of a known kind is its constant,
and of an operand with an effect - a call,
`new`,
an assignment,
a step - the operand is evaluated once (#3033),
as is one that may throw, a property of what may be null or undefined, alone or behind an effect, whose TypeError is the typeof's (#4205);
`Object.keys(o)` of an object of a known shape,
and a loop over it,
are its keys,
written out once per key;
`o[key]` of an object of a class and a string key parameter is a copy of the function per literal key the file passes,
named after the key,
that reads the field,
and for a key from outside a dispatch over the object's fields that reads `undefined` for a key naming none,
their common type or the variant - the fields of one kind where only `===` and `!==` with values of that kind use the read,
`const size = set[field]; if (size === length)` - and refuses a key of the prototype (#2955);
an object literal that reaches a place objects of a class reach is an object of a class made for its shape,
as is one with a string value (#4162),
which runs no constructor and which `instanceof` of the class does not take,
and keys copied from it into a `new C` make that `new` one of a class with them as fields ([records](../reference/records.md#records-where-objects-of-a-class-are-kept-1388));
JSDoc's `T[]` of numbers is an `Array`,
a list or a typed array as the calls of the file pass it,
an `Array` where the function tests `Array.isArray`;
a parameter JSDoc states as an integer and the function only coerces takes any 32-bit integer;
`a % b` of two integers that are never negative is an unsigned integer;
`||` and `&&` of a left operand with an effect evaluate it once;
`slice`,
`fill` and `concat` of an Array whose length never changes,
and `concat` where an Array that grows by `push` takes part,
an int32 part joined into a float64 list as its elements convert (#2410),
and into a float64 Array whose length never changes (#2849);
`console.log`,
`info` and `debug` of strings write a line to standard output,
`console.warn` and `error` to standard error (#2411);
a getter and a setter a derived class declares over a field of its base class make the field a virtual property,
so that every store of it,
the base constructor's too,
runs the setter of the object's class,
and so does a field a store through the base class adds (#2412);
`===`,
`!==`,
`==` and `!=` on two Arrays or typed arrays of one representation compare which Array each one is,
a view (`subarray`) stays refused,
and the Rust backend refuses the identity of two arrays,
which it holds by value (#2421);
`a.fill(v)` as a statement sets every element of an Array that grows (#2423);
a chain `x[i] = y[i] = v` as a statement evaluates its places,
then the value once,
and stores the value itself in each,
innermost first (#2424);
a call of a method whose every implementation only throws,
taken by a local,
a `return` or an argument,
is the call and a throw that is never reached.
Functions:
declarations,
helpers of the wrapping IIFE,
properties of object literals,
also nested,
where `[]` for an array the JSDoc of a nested declaration states holds its elements if nothing else decides them (#2916);
numeric and table constants of the enclosing scope;
`let`,
`var` and written `const` arrays at the top level of a module as [module state](../reference/module-state.md) that its functions share,
typed like locals from every value that reaches them (a statement at the top level of a module and an initializer that reads a later variable or calls a function with state are refused);
an exported variable,
read or not,
and a value a CommonJS or UMD module hands out through `module.exports`,
`exports.X` or its factory's result as a public member of the C#, JavaScript, Python, Perl and Rust translation (C++, Go and Kotlin keep it private, #4098),
a value computed in the export as a constant where the export stands;
an exported Array of numbers that is not frozen and that the module writes holds doubles,
since an importer may store any number;
a handed-out value no member holds,
or a copy of a variable the module changes later,
is the warning PLY1108 (#3783);
a module of values alone,
tables and constants with no function,
is a module of them,
and a file that hands out nothing is refused rather than written empty (#4140);
typed arrays,
array literals,
`new Array(n)`;
`if`,
`while`,
`do`,
`for`,
`switch` with fall-through between sections and labels that are literals,
members of a frozen object of a class, folded to their integers, or any other number,
compared by `===` in source order and evaluated only until one matches (#4129),
`break` and `continue` with and without labels,
`break` out of a labelled block;
exact `Math` functions,
`Math.abs`/`min`/`max`/`sign` of proven integers as integer operations,
every function and constant of `Math` but `random` (`Math.pow` and `**` as ECMA-262's exponentiation,
which keeps `pow(1, NaN)` and `pow(±1, ±∞)` a NaN;
a power of 2 to a whole exponent that is never NaN and fits the int32 takes it as that integer, #3401),
`Number.isNaN`/`isFinite`/`isInteger`/`isSafeInteger`,
the global `isNaN`/`isFinite` of a number,
the constants of `Number` and the global `Infinity` and `NaN` (#2486) ([floating-point operations](../reference/floating-point-operations.md)),
`BigInt.asUintN`/`asIntN` of any literal width from 1 to 64,
and the `get…`/`set…` methods of a `const` [`DataView`](../reference/integer-operations.md#javascript-frontend) made of a `Uint8Array` of the function,
`getFloat32`/`getFloat64`/`setFloat32`/`setFloat64` among them (not `getFloat16`/`setFloat16`).
[Views](../reference/views.md):
`subarray` of a typed array is a view,
with the clamping and negative positions of ECMA-262 written out so that nothing traps where JavaScript does not;
`slice` copies,
`set` and `fill` copy and fill through views,
where the value of `fill` is converted once as a store of an element converts it and is evaluated before the positions (#4965),
and a method of a whole array that is `null` throws before its arguments run, also where it would copy or fill nothing (#4897),
`set` of an Array or a list of the element type as well (#2653),
and a `DataView` takes a view with its offset and length;
`for…of` goes over a typed array or a view,
and a view stored into a field of a class is a `Memory` (not a typed array over `buffer`,
which reads in the host's byte order);
a view goes where JSDoc states a typed array (#2839),
as a copy of its elements where the function only reads them,
unless the call may write the viewed array,
where the function takes the view itself and a member of a class is refused,
or the function keeps the parameter past the call,
which is refused (#2675),
and one that may be null is an optional memory,
which the Rust backend refuses (#2848);
a view a variable holds that a field keeps is that memory where the view is made,
also through the constructor of a class the module exports (#2851);
views in an array literal passed where JSDoc states an array of typed arrays the function only reads,
in place or by handing the rows on,
are copies under the same rule,
and so is a typed array among rows that are lists,
the list of its elements (#3131);
a `const` table of rows that mix strings with other values,
read at constant positions,
is rows of a class (#2847),
and `table.map(t => t[k])` of such a table of constants is the array of that position's constants (#4160).
The backend writes a [pointer](../reference/pointers.md) of a C# source as a region and a byte offset - two variables,
`[region, offset]` where it is passed - whose every load and store is checked,
a reinterpreting read through a little-endian `DataView` or,
in plain arrays,
through the bytes of the elements.
`--explain-types` prints each type with the expression that decided it.
[Value records](../reference/records.md):
an object literal of names whose values are numbers,
Booleans or such literals - also in shorthand,
destructured with `const { x, y } = p`,
passed,
returned and in array literals - is a struct,
one per shape - literals of different keys that reach one place are one of the keys of all of them,
a key a literal lacks `undefined` - as long as it is never written,
extended,
compared by identity or handed to anything but a function of the file;
each of those is refused by name.
[Strings](../reference/string-operations.md) by code unit:
literals,
templates with string holes,
`+`,
`+=`,
the comparisons,
`length`,
`charCodeAt`,
`charAt`,
`substring`,
`substr`,
`slice`,
`indexOf`,
`includes`,
`startsWith`,
`split`,
`join`,
`replace`/`replaceAll` with a constant replacement,
`trim`,
`padStart`,
`repeat`,
`String.fromCharCode` (also `.apply(null, a)` and `(...a)` over an array,
a list or a typed array),
`codePointAt`,
`switch` on a string and `for…of` by code point,
as `JavaScriptStringApi` lists them,
and `/pattern/flags.test(s)` of a regular-expression literal with the matches of ECMAScript in C# and JavaScript,
the flag `u` and `\p{L}` among them (#3768) ([regular expressions](../reference/string-operations.md#regular-expressions));
`localeCompare`,
case mapping and other regular expressions are refused by name.
[Numbers to text and back](../reference/number-text.md) by ECMA-262's rules:
`+`,
`concat` and template holes of numbers,
`BigInt`s and Booleans,
`String`,
`toString` (also with a literal radix,
of a proven integer),
`toFixed`,
`Number`,
unary `+`,
`parseFloat` and `parseInt`;
`toPrecision`,
`toExponential` and `toLocaleString` are refused.
[Enum objects](../reference/enums.md):
a `const` of `Object.freeze({ A: 0, … })` of distinct 32-bit integers is an enum over `i32` whose members are read as `X.A`;
a value only members reach is of the enum,
any other use of a member is its number;
an object that is not frozen,
a string member,
a repeated value,
`X[k]` and the object as a value are refused.
[Classes](../reference/classes.md):
ECMAScript 2015 classes (constructor,
methods,
`get`/`set`,
`static` methods),
ECMAScript 2022 fields with values,
`#private` fields and methods and `static` fields,
and constructor functions of ECMAScript 5 with methods on the prototype and `Object.defineProperty` accessors;
`new`,
`this`,
`null` and `===`/`!==` between objects;
the type of a field is joined from every value stored into it (a double unless the program proves an integer,
a field of two kinds is `PLY1105`),
a field may hold a string,
an object or an `Array` of them,
which is a list,
and an object or an array counts as true unless it is `null`.
[Hierarchies](../reference/classes.md#inheritance-interfaces-and-dispatch):
`class B extends A` with `super(…)`,
`super.m(…)` and `super` accessors,
ES5 chains of `Object.create(A.prototype)` with `A.call(this, …)` and `A.prototype.m.call(this, …)`,
`instanceof` with a class of the file;
a method a subclass overrides is virtual,
its overrides share one inferred signature,
a getter that gives another type than the one it replaces is a property of its own, which a read through its class finds,
while a read through a class above whose object may be of it is refused (#4158),
and a variable reached by several classes has their nearest common base.
A function the file does not export that its calls pass arrays or values of two kinds is copied per kind ([generics](../reference/generics.md#javascript-frontend));
an exported one keeps one type per parameter (`PLY1105`).
`delete o.k` as a statement leaves `undefined` and a mark that the key is gone,
which a copy of the keys honours,
and refuses the reads that would see it otherwise (#3834).
A property added outside the constructor,
`delete` as a value,
a computed member name,
prototype mutation,
`Object.setPrototypeOf`,
`extends` of anything but a class of the file,
a call of an overridden method on `this` during construction,
a method taken from its object,
`call`/`apply`/`bind` and `this` outside a method are refused by name.
[Exceptions](../reference/exceptions.md):
`try`,
`catch (e)`,
`catch`,
`finally`,
`throw`,
classes that extend `Error`,
`RangeError` or `TypeError` with `super(m)` and `super(m, { cause })`,
`new Error(…)`,
`new RangeError(…)` and `new TypeError(…)` (#2499;
one made without a message has the empty one),
`e.message`,
`e.cause`,
the name of a caught error as node has it (`TypeError`, `RangeError`, `SyntaxError`, `Error`), in `e.name` and in its text,
refused in a file that may throw node's `ReferenceError` or `QuotaExceededError` (#4717),
and `instanceof` a class of the file,
`Error`,
`RangeError` or `TypeError`;
a thrown value that is no `Error` only where nothing observes it (`PLY1107`),
and a string thrown out to the caller as an `Error` of that message (caveat `js-throw-string`),
`return`,
`break` and `continue` in `finally` refused;
a disposing `try … finally` stays one,
a `using` declaration is a syntax error at every level (`PLY1100`) and a `[Symbol.dispose]` method is refused (`PLY1102`).
[Optional values](../reference/optional-values.md):
`null`,
`undefined`,
`void 0`,
`return;`,
the end of a function and a missing argument,
`== null`,
`=== null`/`=== undefined`,
`??`,
`a?.b` and `??=`;
a number that may be absent is an optional value,
and an operator that computes with it applies ToNumber written out (`null` is 0,
`undefined` a NaN);
the branch of `r === undefined ? d : r` (and of `!==`,
`==` and `!=` of `null`) that reads `r` where the test rules the absent value out reads it present,
also of a result of the file not yet typed (#3002);
a number or a truth value both absent values reach is an optional of both that says which one it holds,
and a string both reach a variant (#2029);
a variant tells them apart too,
`typeof`,
`=== null`,
`== null`,
`=== undefined` and `??` of it as node computes them (#1989);
a string only undefined reaches is a string that may be null whose null reads as undefined,
and a parameter JSDoc states takes the null and undefined its arguments may be (#2505).
[Collections](../reference/collections.md):
an `Array` that changes its length (`push`,
`pop`,
`splice(i, 1)`,
`splice(i, 0, x)`,
`a.length = 0`,
`a[a.length] = x`) or is searched with `indexOf`/`includes` is a list,
one array one list wherever it is held,
and a new array nothing else holds - a literal,
a copy,
what a function returns that makes one - goes where a list is expected as a list of its elements,
one of integers of another type copied into the expected elements where every one fits (#2391),
and element by element,
trapping where one does not,
otherwise - a list made by `push` too (#2498);
`Map` (`get` as an optional value,
`set`,
`has`,
`delete`,
`clear`,
`size`) and `Set` in the order of insertion;
`for…of` over them,
`entries()`,
`keys()`,
`values()` and `[k, v]` walks them live.
[Functions and closures](../reference/functions-and-closures.md):
arrow functions,
function expressions and function declarations inside a function (hoisted to their block),
closures that share the variables they capture,
a top-level function as a value and calls of function values,
typed from the calls through them - a `for (let …)` gives every pass a variable of its own,
a `for (var …)` shares one;
one that returns nothing beside one that returns a value at the same parameter returns undefined,
and so does a nested function that ends without its value or returns a call that returns nothing (#2999);
`arguments`,
`this` in a function expression,
`new` of a function value and `call`/`apply`/`bind` are refused by name.
[Generators](../reference/sequences.md):
`function*` declarations and generator methods of classes as single-pass sequences,
`yield v` as a statement,
`yield*` of a generator object or an array,
`return;`,
and `for…of` over a generator object,
closed on every way out;
a yield that receives a value,
a generator that returns a value,
nested and async generators and `next()` outside a `for…of` are refused by name.
[Array callbacks](../reference/sequence-operations.md#javascript-frontend):
`map`,
`filter`,
`forEach`,
`reduce`,
`reduceRight`,
`some`,
`every`,
`find`,
`findIndex`,
`flatMap` and a stable `sort(comparator)` with arrows,
function expressions or functions of the file,
eager as JavaScript is - the length read once,
`(element, index, array)` as far as the callback's parameters reach,
a `TypeError` for `reduce` of nothing;
`sort()` of an Array without a comparator,
a comparator with effects,
`findLast` and a library function as the callback are refused by name.
No mutable object literals;
no `Map` keyed by object literals,
no callbacks of arrays.
A [closed union](../reference/unions.md) is its members' own values where `typeof` tells them apart (a BigInt member as `bigint`, #3015),
else a `[tag, payload]` pair;
the [record of a shape](../reference/records.md#records-of-structural-shapes-1588) a plain object made by a factory.
The backend writes every construct the C# frontend imports as an ES module:
integers of up to 32 bits as numbers with explicit wrap-around,
`long`/`ulong` as `BigInt` cut with `BigInt.asIntN`/`asUintN`,
`float` rounded with `Math.fround` after every operation,
arrays and constant tables as typed arrays from `Int8Array` to `BigUint64Array` and `Float64Array`,
`switch`,
`do`,
`break` and `continue`,
checked arithmetic and conversions that throw the generated error class of their trap (`OverflowError`,
`DivideByZeroError`,
… with `RangeError` in their chain),
structs as object literals that are copied exactly where the place they are read from can still be used,
with `$copy_T`,
`$equals_T` (a NaN equals a NaN) and `$newArray_T` helpers,
and helper functions only for what a module uses;
module state as `let` (`var` before ES2015,
`const` for an array) after the constants and before the functions,
private to the module in every format,
a 64-bit one as a `BigInt` or the pair of its halves;
a class as an ES2015 `class` (a constructor function with prototype methods and `Object.defineProperty` accessors in ES5),
its fields as ES2022 class fields and `#private` names (assignments in the constructor and `_`-prefixed properties before,
which the header states; a private member that code outside its class uses is `_`-prefixed at every level, #4718;
such a property is `_name$Class` where a base or derived class has one of that name, #4741),
static fields as `static` fields (assignments after the class before),
several constructors chosen by the number of arguments,
a record's equality as a null-safe `$equals_T` helper,
a derived class with `extends` and `super` (an `Object.create` chain and `A.call(this, …)`/`A.prototype.m.call(this, …)` in ES5),
interfaces as non-enumerable `$is_I` markers on the prototypes,
`instanceof`,
a `$cast_T` helper that throws an `InvalidCastError` (a `TypeError`),
`protected` members as `_`-prefixed properties,
exported as the module format says;
the instantiations and copies of one generic whose text is the same as one function or class under the source name and the others as `IndexOf$f64`,
`Ring$i64` ([generics](../reference/generics.md#javascript-backend)),
the equality of a generic definition on floating point as SameValueZero (`$sameValueZero`),
never `===` alone or `indexOf`.
That is the default profile,
`--profile es2022 --module esm`;
`--profile` also takes `es5`,
`es2015`,
`es2017` and `es2020`,
`--module` also `cjs` and `iife` (a script that declares the global object `--global` names;
ES5 has `cjs` and `iife` only).
Every construct is chosen from one capability table,
and a level that lacks one gets its replacement:
`var` for `let`/`const`,
helpers for `Math.imul`,
`Math.clz32`,
`Math.fround`,
`Math.trunc` and `Math.sign`,
`long`/`ulong` below ES2020 as objects `{ hi, lo }` of two unsigned 32-bit halves whose arithmetic is the library's limb helpers ([O0075](../optimizations/O0075-wide-integer-legalization.md)),
specialised by the passes,
plain arrays with explicit wrap-around where there are no typed arrays (ES5 has them with `--typed-arrays`).
Every [integer and bit operation](../reference/integer-operations.md) of the IR is written on every width in every profile:
up to 32 bits on numbers,
with `Math.clz32`,
`Math.abs` and `Math.min`/`Math.max` where they say it and a helper told the width otherwise,
64 bits on `BigInt`s from ES2020 and on the pair of halves below.
A view or a memory is the `subarray` of a typed array behind a helper that checks the range first,
or an object `{ a, o, n }` over a plain array where the profile has none;
a copy moves like memmove,
equality takes a NaN as equal to a NaN as .NET does,
and an endian access or a reinterpretation goes through a `DataView` with the byte order given.
A `float` or `double` in a byte array goes through a `DataView` of the array where the profile has typed arrays and through the bit casts of plain arrays below,
the same bytes in every profile (a NaN compared by class,
ADR 0005).
An optional value is `null` or its value,
an exported result the source spelled `undefined` stays `undefined`;
`??` and `?.` are written from ES2020 and `??=` from ES2021,
a conditional on `!= null` below (never `||`),
and `.Value` of none throws through `$unwrap`.
A list is an `Array` whose index checks are helpers,
a map a `Map` and a set a `Set` from ES2015,
and the helper `$Keyed` - slots in either language's order - at ES5,
for keys of 64 bits as halves and for .NET's order with removals,
floating-point keys or a checked loop that changes it;
a checked loop over a list that may change counts its changes ([collections](../reference/collections.md#javascript-backend)).
Every profile computes the same results and throws the same error classes.
A conversion between numbers and text by ECMA-262's rules is JavaScript's own,
by .NET's rules a helper (`$fmtNet`,
`$fmtNet32`,
`$fixedNet`,
`$parseNet`) at every level.
Exceptions are one `catch (e)` testing the clauses with `instanceof` in order,
a filter joined to its test or refused where it must run before a `finally` block (`PLY1152`),
a catch without a binding from ES2019 and the `cause` of ES2022.
A resource scope is the `try … finally` it means,
`const r = e; try { … } finally { if (r != null) r.Dispose(); }` (`var` in ES5),
nested per resource.
A floating-point function with a tolerance is a function of `Math` only with `--float accurate` and where ADR 0005 admits V8's measured error;
otherwise it is the correctly rounded portable implementation,
which gives the same bits at every level.
An [enum](../reference/enums.md) is a frozen object of its members (of 64 bits from ES2020 on;
below that a public one is `PLY1152`),
its text,
parse and definedness helpers with .NET's rules over a private table of the members.
Function values are arrow functions from ES2015 and function expressions in ES5,
a local function `const f = …`,
a bound method a closure over its receiver;
a C# `for` keeps its `let` in front of the loop,
a `for (let …)` of every pass is one again,
and in ES5 the variables of a pass a closure captures live in an environment object made every pass ([functions and closures](../reference/functions-and-closures.md#javascript-backend)).
An iterator function is a `function*` from ES2015 - a restartable C# sequence an object whose `[Symbol.iterator]` calls the generator anew - a loop over it a `for…of`;
in ES5 a state machine on the helper `$generator`,
a restartable sequence `{ $iterator }` and a loop over it a loop over `next()` that closes it,
so ES5 output has no generator syntax ([sequences](../reference/sequences.md#javascript-backend)).
The helpers of both backends come from [one IR library](../architecture/BACKENDS.md#helpers-one-library-in-the-ir) that legalization binds into the module,
and the passes over the legalized module - [O0006](../optimizations/O0006-inlining.md) inlining,
[O0003](../optimizations/O0003-sccp.md) propagation,
[O0001](../optimizations/O0001-constant-folding.md) folding,
[O0005](../optimizations/O0005-dead-code-elimination.md) dead code,
[O0023](../optimizations/O0023-loop-unrolling.md) unrolling - specialise them to their calls;
by the effect summaries of the functions [O0002](../optimizations/O0002-partial-evaluation.md) evaluates pure calls with constant arguments and [O0464](../optimizations/O0464-call-merging.md) merges identical pure and read-only calls.
The backend builds a syntax tree of JavaScript,
runs the target passes [O0500](../optimizations/O0500-target-helper-inlining.md) (a single-expression helper inlined where its call is not cheaper) and [O0501](../optimizations/O0501-target-unused-declaration-removal.md) (a helper or private constant nothing names any more removed) over it and prints it last ([backends](../architecture/BACKENDS.md));
with `--opt none` it writes what it wrote before the tree.
[Async functions](../reference/async.md):
an `async function` of the module that awaits every promise where it makes it - a call of such a function,
`Promise.resolve`,
a value and `Promise.all` of isolated calls of which at most one can fault - is imported,
and written as `async function` from ES2017,
as a generator driven by `$async` at ES2015 and refused with `PLY1152` at ES5;
`Task.WhenAll` becomes `$whenAll`,
which rejects with the first fault in argument order.
A stored promise,
`new Promise`,
`.then`,
timers,
async arrows and `for await` are refused by name.
[Native calls](../reference/foreign-calls.md) go through the binding module or global `--bind <library>=<module or global>` names,
with a documented value contract ([ADR 0007](../adr/0007-javascript-native-calls.md));
without a binding they are refused with PLY1152.
The arbitrary-precision integer is a `BigInt` from ES2020 on;
below,
a level has no such type and refuses it with `PLY1152`.
Outside an array and by a zero divisor the import computes what JavaScript does where the value meets a coercion,
and announces the rest ([import differences](../reference/import-differences.md)).
A top-level `const` computed by a call or an operation that a function reads is a read-only variable of the module,
computed once in source order ([module state](../reference/module-state.md), #1410).
`null` stored into an array or a list place,
JSDoc-stated or not,
is the absent reference,
and so is `null` passed to a parameter JSDoc states an array (#2396).
`++` and `--` of a field are values as well (`a[this.p++]`),
the receiver evaluated once ([classes](../reference/classes.md#javascript-frontend)).
An assignment to a variable and the comma are values inside an expression too (`while ((k = i * 2) < n)`,
`(x = a + 1, x * 3)`),
and a step under `&&`,
`||` or `?:` runs only where JavaScript evaluates it (#1994):
every target writes one that runs first in its statement,
C# and JavaScript the others too,
any other target refuses them with `PLY0102`;
a conditional whose value is dropped (`this._key ? new Uint8Array(this._key) : null;`) is a branch that runs the chosen arm for its effects (#1699);
an assignment to an element inside an expression is still refused.
A JSDoc `@typedef {Object}` with optional `@property` keys is a class of read-only fields,
and an object literal where it is stated an object of it ([records](../reference/records.md), #1409).
`new Array(n)` takes the element type of its place:
the `T[]` JSDoc states of a field,
the elements a local is given ([sequence operations](../reference/sequence-operations.md)).
A JSDoc `int64`/`uint64` that only Numbers reach is a Number.
An array literal may spread Arrays,
lists,
typed arrays and views (`[...a]`,
`[x, ...a, ...b]`),
a new Array of their elements in order ([sequence operations](../reference/sequence-operations.md)).
Function values made in a loop may be kept in an Array that grows,
a list of delegates,
each closure of a `for (let …)` keeping the variable of its pass ([functions](../reference/functions-and-closures.md#javascript-frontend)).
A JSDoc `T[]` nothing decides takes an `Array` in the JavaScript translation too.
`@template T` with `@param {T[]} arr` takes the arrays the calls pass,
a copy per kind,
also of a function of an object of functions of a required file ([generics](../reference/generics.md), #1411).
A JSDoc function type (`@param {function(byte[], int):T} f`,
`@template T`) states a parameter that takes the function values the calls of the file pass;
a field holds one,
`this._f(x)` calls it,
and an arrow capturing `this` may be stored by another object ([functions](../reference/functions-and-closures.md), #1408).
An Array of computed numbers is one of the integers JSDoc states where each is proven to fit,
`parseInt` of a short text a `/^[class]*$/.test` guard proves of digits among them,
a NaN trapping (caveat `js-nan-store`,
[sequence operations](../reference/sequence-operations.md#javascript-frontend), #1413).
A sum,
a difference or a product of integers,
and `Math.min`/`max`/`abs` of them,
stored or passed where JSDoc states an integer is that integer,
trapping outside it (caveat `js-stated-integer`,
[integer operations](../reference/integer-operations.md#javascript-frontend), #1416).
A number that may have a fraction passed where JSDoc states an integer parameter is checked where it enters - the integer,
else a `RangeError` (caveat `js-stated-fraction`, #2339) - and one a parameter read only under `ToInt32`/`ToUint32` takes is that coercion of it;
an integer of a wider type or of the other signedness stored or passed where JSDoc states an integer is checked into it (#2340, #2384),
and a parameter read only under `ToInt32`/`ToUint32` - also after a prologue `x &= 31`,
or added under them as `Add32` does - takes any 32-bit integer wrapped;
a function of only `return null` returns the reference type its `@returns` states.
`new Array(n)` takes any Number length,
checked as ECMA-262 checks it,
and is a list of `n` elements where a list is expected (#2341).
`push(...a)` and `a.push.apply(a, b)` append the elements of an Array,
a list or a typed array ([collections](../reference/collections.md), #2342).
`a.splice(s, d, ...b)` removes and inserts as JavaScript does,
and a literal of a list of arrays or objects spreads lists and arrays of its element type (#2737).
Rows that are arrays go where a function that reads them only takes rows that are lists,
and lists where it takes arrays,
as copies,
their numbers widened (#2759).
So does a fresh `slice` or `concat` of such rows that a variable takes where a list joins them and nobody writes a row (#2810).
`a.length = n` shortens a list from the end or lengthens it with the elements `new Array(n)` holds (#2738).
`join` of numbers,
truth values and BigInts writes each element as ToString does (#2739).
`split` by a regular expression of one class of code units,
`/[\s,:;]+/`,
gives JavaScript's pieces (#2743).
`Object.freeze(a)` of an Array is `a`,
and a write to it once frozen throws node's `TypeError` where the freeze is known and is refused by name where it is only possible (#3477),
while one that only an Array outside code passes in could make throw is made as written with the warning PLY1109 on a target that does not type the frozen boundary read-only (#3753; C# does, #3754);
`Array.from(a)` of an array,
a list or a typed array the copy `[...a]` makes (#2343),
which of a typed array that may be `null` is a copy of what it holds and traps where it holds none (#3842),
as do its `slice`,
`subarray` and `fill`,
its `set` and a `set` from it (#4792),
and `Array.from({ length: n }, (_, i) => …)` the array of what the callback returns at every index (#2392);
an Array and a typed array of one element type share a place (#2344),
and `slice` of it is such a place too;
the fields the methods a constructor calls through `this` assign are fields of the class (#2345);
a method a derived class declares with another number of parameters hides the base's,
and a call through the base class stays where no object of the hiding class can reach it,
refused at the call where one can (#2371);
`++` and `--` of a local JSDoc states an integer are `x += 1` and `x -= 1`,
checked (#2394);
a function of the module whose stated int32 parameters the calls widen to doubles gets an int32 copy where that copy lowers to less,
and the calls of the file call a guard that runs the copy for arguments that are int32 and not -0 and the function for any other,
which keeps its body for a caller from outside (#3410, #3881);
the copy reads the int32 fields of an object parameter that only the constructors of its class store as integers of [0, 2^15 - 1],
which the guard tests (#3405);
the counter of a `for` loop whose test bounds it by an int32 and that only the update writes is an `int32` (#2398),
stepped by `++`,
`--` or by `+=` and `-=` of a positive integer literal (#3196),
and so is one stepped by one up to the length of an array wherever the array lives,
an array variable of the module as much as a constant table,
whatever the body does to the array (#3844),
or up to a parameter its calls type (#3248);
the arithmetic of whole doubles reads such a counter as the range of the values it takes,
so a table JSDoc states of integers holds `2 * x` of it (#3356);
test vectors written as object literals of different keys are objects of the classes made for their own keys (#2406);
an array that grows after it passed through a setter,
a field,
a method's result or a parameter is a list there too (#2372);
`ArrayBuffer.isView` is decided by the inferred kind,
and an `if` such a test,
`Array.isArray` or `typeof` decides lowers only the branch taken (#2373);
so is a feature test of an array method,
`src.subarray ? src.subarray(…) : Uint8Array.from(src.slice(…))`,
under `if`,
`?:`,
`!`,
`&&` and `||`,
which throws node's TypeError for an array that is null (#3019),
and what the branch left out does reaches nothing in the inference,
as the `else` of a `Feed` that pushes its stated `uint8[]` itself where it is no Array (#2650);
a `let` or `const` of an inner block hides the variable outside it (#2374),
and the counter of a `for (var …)` is read after its loop in the block around it (#3685);
a chain `a = b = null` gives each place the null of its type,
and the value of a store of `null` is `null` where a place or a test takes it (#3711);
a field declared without a value reads `undefined`,
and a class of its own without a constructor gets the empty one (#2375),
as does a field that code the constructor runs reads before the constructor assigns it (#3432),
or that the constructor may end without (#3449);
a table of strings written as `+` of literals is a constant,
and a top-level `const` may read an element or the count of a list computed before it (#2377);
a top-level `var` or `let` made with `new` that no function names is made by the module's initializer (#2506);
a top-level `const` made with `new` that functions read is a read-only variable of the module,
made when it loads (#2736);
so is a top-level `new Map()` or `new Set()`,
a cache the functions read and fill (#2787);
a new list of test vector literals,
made by `map` or joined by `concat`,
is a list of `TestCase` (#2791);
so is a local list of a subclass the function fills and then hands over,
using it no more,
and one another place may hold is refused by name (#3130);
an object literal that `null` reaches,
a cache that starts null,
is an object of a class made for its keys (#2793);
a top-level `new Array(n)` the top level fills is a variable of the module,
and `a.fill(v)` as a statement stores into its elements (#2500);
a property a file adds to objects of a class outside the constructor is a field that starts `undefined`,
which a copy of the keys of a literal takes too (#2378,
#3832);
`Array.isArray` of a field of a required file's class that only `null` reaches is a test of `null` (#2379);
a file a UMD wrapper requires as a statement of its own is linked before the module,
with what it does when loaded (#2380),
and so is a file the factory requires for its effect from a guarded block or function (#2409).
The C# backend writes a setter of another type than its getter as a method `set_k(v)` beside a getter-only property (#2376),
and spells no variable of a setter `value` (#2531).
The backend writes the IR's dynamic type `variant` (from Visual Basic's `Variant`) as a `[tag, payload]` pair.
An access through a [volatile view](../reference/views.md) of integers is `Atomics.load`/`Atomics.store` from ES2017,
64-bit elements from ES2020 (#2051).
JSDoc types are hints:
a whole number past a stated integer type,
a store of one into a copy of a stated array and a step past it widen the place rather than trap,
and `--jsdoc-contracts` checks them instead (#2569);
a setter over a field takes what the file stores through it (#2570);
an Array another place may hold that reaches a list,
or an array of wider numbers,
is copied there,
which the import names as `js-array-copy` (#2571, #2569);
a function invoked on the spot at the top level of a module runs in the module's initializer,
in source order (#2572);
a `require` of a computed specifier links the files the module's strings may name (#2573);
a new array of 64-bit `BigInt`s where JSDoc states `BigInt[]` is widened (#2575);
an Array a function writes past the end its caller made it with is the caller's list,
and `unshift` grows as `push` does (#2576);
`Math.random()` is the host operation `Random`,
`performance.now()` and `Date.now()` read the monotonic and the wall clock,
emitted for C# and JavaScript and refused by the other backends (#2574);
an Array that `null` and integers reach is a list of optional integers,
and of optional doubles where only `null` does,
which a read under ToNumber makes 0 of,
as JavaScript does,
for C#,
Python and Perl (#2676);
a call of a small helper that returns one bitwise expression of its parameters keeps the range of its arguments (#2608);
a file a wrapper requires into the global object inside a probing `if` is linked under the name of the property (#2610);
a call `G.m(…)` of a global neither the file nor node defines, which the file reaches in a function before anything with an effect, throws node's `G is not defined` there, not when the file loads (#4161);
a function of the file that writes an element of an array parameter gets a copy per element type its calls pass,
and `!a`,
`a == null`,
a typed array made of `a` and `Array.from(a)` only read it (#2611);
a file a function of the factory binds with `const M = require('…')` is linked under that name (#2615),
a function that destructures a required file,
`const { x } = M;`,
takes its declarations as the top level does,
where nothing writes them once it is loaded (#3773),
and `C.prototype.m.call(o, …)` runs C's method on an object of C where no class it may be of replaces the method (#2616);
an undeclared method parameter of which a method no Number has is called takes what the calls pass (#2617);
so does one a method only stores into fields or passes on,
`this.d = k`,
`super(algorithm)`,
unless the calls pass a number or nothing,
which leaves the double;
a method a class below the object's class declares is called of the object as one of that class (#2619),
and of one of it or none where the file may hold another,
whose call throws the TypeError JavaScript throws,
after its arguments (#4165),
and `super.m(…)` of a method no class above has throws that TypeError after its arguments (#3691);
an object of a class above the one JSDoc states for a parameter of a function or a method is passed as it is,
and the parameter,
with that of every override of the method,
holds the class above,
so the cast comes only at a member the class below alone has (#2824, #2753);
a setter takes such an object too,
and an Array of them,
or of rows of them,
is passed where JSDoc states one of the class below,
while an Array of the class below that another place holds is refused by name where the parameter takes the class above (#4156);
a branch that throws assigns nothing a later read needs (#2621);
a parameter stated `int64` or `uint64` that its function tests with `Number.isInteger` is a Number (#2623);
a stated `uint64[]` widens to the BigInts past 64 bits an argument holds (#2628).
An empty Array stored into a field and filled through it,
or returned by a helper and stored there,
has the field's type (#2632),
and so has one cleared to null first (#2654),
and `pop` of a list of arrays,
lists or strings gives null for `undefined` on an empty list (#2633).
`slice` of an Array of strings,
booleans or references copies it (#2636).
A list passed where JSDoc states `string[]` or another Array that nothing shapes is that list (#2637).
`Array(n)` called without `new` is `new Array(n)` (#2638).
`reverse()` of an Array whose length never changes or of a typed array swaps it in place (#2639).
A top-level variable a function reads whose initializer is not static - an Array of objects made with `new`,
the length of an array - is assigned by the module's initializer in source order (#2641),
and so is one that calls a function reading or writing variables declared before it (#2652)
or makes an object whose constructor reads them (#3839),
and an array computed of a length known in advance,
`T.slice(1, 3)` of a `const T`,
which is copied into the array the global starts with (#2660).
A `const` that names a number,
truth value or string constant declared before it,
`const FOLD = N`,
is a constant of the same value (#2663).
A `const` that names a `const` array of the module declared before it,
`const GF256_BYTE_MUL = GF256_MUL`,
is that array: a write through either name is seen through the other (#3810).
An array variable of the module that a statement gives another Array,
`N = [7]`,
is replaced,
and a reader that took the old Array keeps it,
on the C#, JavaScript, Python, Perl, C++ (#4017) and, by an Array nothing else holds, Rust targets;
any other target refuses it with `PLY0174` (#3938).
`concat` joins an argument JSDoc states as `T[]` that no call decides as an Array (#2665).
A computed `const` that only the initializers of variables of the module read,
`const GF = build(); const EXP = GF[0]`,
is a variable of the module too (#2666).
A `/** @type {T} */` of an integer or an array of integers before a variable of the module states its type as for a local (#2674).
`++` and `--` of a field of BigInts add or subtract 1n (#2678).
A prefix `++a[i]` or `--a[i]` inside an expression yields the old element plus or minus one as a Number,
whatever a typed array wraps the store to (#2679).
A store into a field or an element inside an expression,
`return o.k = v`,
yields its right-hand side (#2681).
A word that may be null passed where a helper reads it only under `ToInt32` is ToInt32's 0 of null (#2642),
and so is a double that may be null or undefined,
whose field also steps from ToNumber of it as a statement (#2658);
a `switch` section that throws leaves the switch,
and an array or an object assigned on some paths only and read through a member starts as null,
so the read traps where JavaScript throws a TypeError (#2659);
two classes that step alike fields as values get step functions of their own (#2643);
the fields a setter the constructor runs assigns are fields of the class (#2644);
`++` and `--` of a variable that may be undefined or null step the number ToNumber makes of it (#2645);
the copies of a function that writes its array parameter are grouped again by element type once they are made (#2647);
a BigInt local narrowed by O0062 may be the argument of a call whose result is narrowed too (#2640);
a store into an Array not proven at or inside its length appends on the length and sets below it;
past it,
an Array made empty and filled at indices no counter steps,
as a table filled through a permutation,
leaves holes and is a list of optional numbers whose holes read undefined,
and any other Array throws a RangeError 'store past the end leaves a hole' (#2732);
a store past the end of an Array of arrays built by index grows it with holes that read undefined (#3952),
and a callback method that skips holes, as `forEach` and `map` do, is refused for an Array that may have them;
an element read outside a list of objects is null and a store past its end grows it with null references,
where the module never tells null from undefined at the value (#3372);
a read at the variable of the loop its length bounds needs no test of the index, also of a list a field holds (#3597);
a destructuring swap of a literal of lists is typed by the lists (#2758);
a module `const` that `new` makes of a class the file declares before it is a variable of the module its initializer makes when the module loads (#2752);
a module constant a call computes when the module loads,
and an Array of a length only that call knows,
folds to the value the call gives within a budget of steps (#2754);
`sort()` of a typed array without a comparator orders by number,
-0 before +0 and NaN last (#2760);
`crypto.getRandomValues` of a Uint8Array or a view of one fills it from the host operation `SecureRandomBytes`,
emitted for C#,
JavaScript,
Python,
Perl and Rust,
and the probes of `typeof globalThis`,
`window`,
`self` and of the Web Crypto object fold as node decides them (#2687);
a BigInt JSDoc states is a hint the calls decide,
so a helper of `a ^ b` called with Numbers computes on Numbers,
and one called with Numbers and BigInts gets a copy per kind (#2677);
an operator between a `BigInt` and a Number literal throws the `TypeError` node throws,
never converting either (#2755),
as does one between two operands whose values decide the kinds (#4387),
and a `BigInt` compares with a Number proven an integer by their values;
a place a `BigInt`,
or a `BigInt` or a Number,
and a value of another kind reach is a variant that holds the `BigInt` beside the other kinds,
whose arithmetic and bitwise operators compute two BigInts exactly and throw the `TypeError` beside any other kind,
and whose comparisons,
equalities,
truth,
text and `typeof` take either by the mathematical values,
a string as StringToBigInt reads it,
while a place only BigInts and Numbers reach stays their union (#4184);
a variant's `length`,
index and string methods are its string's,
with `undefined` for the members of another kind and the `TypeError` of a method of one or of a member of `undefined` or `null`,
and `toString` is the text of any kind;
an Array a string and a Number reach holds variants,
a literal of both kinds and a table's row too,
read as `undefined` past the end,
at a fraction and at a NaN,
and one made of a length or grown by its length holds `undefined` until something is stored there,
`indexOf` and `includes` of one,
and `++` of an element but as a statement on a list stay refused by name (#4185);
an Array of strings a helper stores Numbers into,
as `OpCodes.ClearArray` clears the wheels of `classical/jefferson-wheel.js`,
holds variants in the helper,
in its callers and in every variable,
field and result that holds it,
so a read gives the string before the clear and the Number after it,
while such an Array stays refused by name where JSDoc states `string[]`,
in an object literal and for `join` and the value of `pop` (#4159);
a typed array made of a literal with spread elements joins the parts and converts each element,
one made of an array that is `null` or `undefined` is empty,
and a parameter handed only to a function that reads it is one its function only reads (#2756);
a typed array and a view that reach one place make it a view,
the array the view of all of it,
so a write through the view is seen by the array,
and a parameter JSDoc states as `uint8[]` is a view where a view reaches it,
while a parameter of an override JSDoc states nothing for takes what it states on the method it overrides (#2757);
a branch that a `typeof` test of a value of known type never takes says nothing of the types (#2875);
so does one the truth of an array and `typeof` of its `length` rule out,
by the types the callers pass (#2912),
a `null` passed for a parameter JSDoc states as a typed array among them (#4004);
behind `for (;;)` and `while (true)` what every `break` assigned is assigned (#2915);
`x === null || x === undefined` is the loose test of both absent values (#2876);
`Object.freeze` of an object of a class that nothing writes afterwards is the object,
and an optional parameter JSDoc states as a class is that class or `undefined` (#2879);
a `BigInt` that may be `null` or `undefined` is an optional `BigInt`,
read where a test of `null` or an early `if (x === null) return` proves it present,
and beside a present `BigInt` one that may be absent traps where node throws its TypeError,
while two that may both be absent are refused (#2850);
an Array of BigInts a helper clears with the Number 0,
as `OpCodes.ClearArray` clears the state of `hash/whirlpool.js`,
holds BigInts and Numbers both,
a [closed union](../reference/unions.md):
an operator takes the member of its other operand's kind and throws node's `TypeError` where the element holds the other one,
`typeof`,
`String`,
`Number`,
`===` and a test of truth ask the tag (#3015),
and so do `==` and the comparisons with a Number,
a `BigInt`,
a string,
a truth value or another such value,
by the mathematical values,
`++` and `--`,
which add a one of the kind they find,
`indexOf` and `includes`,
and an operator on two such values,
which computes where both are of one kind and throws node's `TypeError` where they are not;
a field of a class and a `?:` of a `BigInt` and a Number hold both as well (#4394);
`toString` of a number or a `BigInt` that may be absent traps where node throws its TypeError (#2996);
a field of `this` that `if (!this.f) throw`,
`if (this.f === null) return`,
an `||` of such tests,
`if (this.f && …)` or `?:` proves present reads present behind the test,
while neither the test nor anything between may write it,
directly or through a function,
constructor,
field initializer,
getter,
setter,
generator or callback it may run (#2995).
