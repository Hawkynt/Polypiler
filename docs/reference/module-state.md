# Module state

State that the functions of a module share and that lasts from one call to the next: a `static`
field of a C# class, a variable at the top level of a JavaScript module. The IR states the
semantics once (`IrGlobal` in `Polypiler.Core.IR`), the interpreter keeps them per instance of a
module, and both backends write them in every target profile and module format.
Related: [repository README](../../README.md) · [IR and analysis](../architecture/IR.md) ·
[value records](records.md) · [integer and bit operations](integer-operations.md).

## Semantics

- **One instance, one state.** The globals of a module instance - a loaded C# class, an imported
  JavaScript module, an `IrInterpreter.Instantiate` - are initialised once, in source order, before
  any function of the instance runs. Every function sees and changes the same values. There is one
  thread.
- **Static initializers.** An initializer is a constant, operators on constants and on globals
  declared before it, a new array of such a length, an array of listed values, an operation of
  strings, a call of a
  function of the module that is *pure*: it reads and writes no global, directly or through the
  functions it calls - or the element or the count of a list a global declared before it holds
  (#2377), which no function has changed yet. An element of an array global is not such a read. So an initializer never observes a global that is not initialised yet, and the
  order in which a language runs the initializers of its module - .NET's `beforefieldinit` class
  initialisation, ECMA-262 §16.2's evaluation of a module - cannot be told apart.
- **Default.** A global without an initializer starts as zero or false; an array global and a
  string global have an initializer, since neither null nor undefined is a value of the IR.
- **Arrays.** An array global holds a reference to an array, as a local or a field of array type
  does: its elements change in place, and `IrGlobalAssign` replaces the array it holds with
  another (#3938). Passed to a function, it is passed by reference, as every array is. A reader
  that took the array before the assignment - an alias `A = N`, a parameter, an element of another
  array - keeps the old one, as a JavaScript `let` holds a reference (ECMA-262 §14.3.1, §13.15.2);
  each read of the global after the assignment gets the new one. A replaced global is modelled as
  any written global is, not by a mark of its own: a backend that writes a scalar global as a field
  or a static asks the same question of an array global, whether anything but its initializer
  writes it, and writes one that something does in the form it gives a reassignable array local or
  field (C# a field without `readonly`, JavaScript a `let`, Go a slice of the package, which every
  array global is, Rust a `Vec` in the global's `Mutex`, C++ a `std::vector`, or a
  `std::shared_ptr<std::vector<T>>` where an alias writes through it, and never a `constexpr`
  table, #4017).
  A backend that cannot yet express that refuses the module by name ("the replaced array global
  N"); one only read or written element by element keeps its form. The array is taken where the
  source reads it: before an index, a value or an argument runs a function that replaces it. The
  JavaScript frontend holds it in a local there, the Perl backend copies the variable, which Perl
  would hand over as an alias. Rust, whose `Vec` belongs to the global alone, refuses by name
  (`PLY1550`) an access whose index or value replaces the array, a replacement by an array that
  another variable, a field or a caller may hold, and another global whose first value holds it. A
  language whose assignment copies the elements, as C++ does for a `std::array`, gives the global a
  new array; its frontend refuses a copy of another one by name.
- **Arithmetic.** A global wraps around and converts exactly as a local of its type does; a compound
  assignment evaluates the global once.
- **References.** A global may hold an object, a list, a map or a set (#1365); without an
  initializer it starts as `null`, and a new empty collection - or one of static elements - is a
  static initializer.
- **Mutability.** `IrGlobal.Mutability` (#2601) says that nothing writes a global after its
  initializer (`ReadOnly`), or that it is moreover a constant number, truth value or string that a
  caller may copy (`Constant`); the verifier refuses either without an initializer, a constant whose
  initializer is no constant, and an assignment of either. `IrGlobal.Visibility` is who may name a
  static field of a class. Neither changes what the IR computes.
- **The initializer of the module.** `IrModule.Initializer` names a private function of the module
  that takes and gives nothing and that nothing calls: the module runs it once, when it is loaded,
  after every global has its value - the statements at the top level of a JavaScript module, which
  register what it defines (#1365). The interpreter runs it in `Instantiate`; C# runs it from the
  static constructor of the class, when the class is first used; JavaScript calls it at the end of
  the module, once every declaration it uses is made.

## Nodes and verifier rules

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrGlobal(Name, Type, Initializer)` in `IrModule.Globals` | a variable of the module, in source order | name unique among functions, constants and globals; a truth value, a number, a [string](string-operations.md), an array of them, an object or a collection, never a [view](views.md); an array or a string has an initializer; the initializer is static and of the global's type |
| `IrModule.Initializer` | the function the module runs once when it is loaded | a function of the module, not public, without parameters, of `void` |
| `IrGlobalRef(Global)` | the value of a global, of an array global its array | a global of the module; in an initializer one declared before |
| `IrGlobalAssign(Global, Value)` | a statement: a new value; of an array global, another array, which earlier readers do not see (#3938) | a global of the module that is not read-only or constant; the value has its type |
| `IrStep` on an `IrGlobalRef` | `++`/`--` of a global | as for a local |

`IrVerifier.Impure(module)` names the functions that read or write a global, directly or through
calls. To the recognition rules a read of a global is an effect: no rule moves, merges or drops it,
and the code they rewrite computes with and without them alike.

## C# frontend

| Construct | Becomes | Status |
| --- | --- | --- |
| `private`/`internal` `static` field of a supported type, with or without an initializer | a global | supported |
| `static readonly` field whose initializer is no constant, or an array one whose elements a method writes (assignment, compound assignment, `++`/`--`, `Array.Fill`/`Clear`, the target of `Array.Copy`, `CopyTo`, `Buffer.BlockCopy` or `BitConverter.TryWriteBytes`) | a global | supported; a `static readonly` table only read stays a constant table |
| `static readonly` table of constants whose array is handed on (#3080): passed as `T[]`, returned, assigned, an arm of `?:`, a row, a source of LINQ other than `ToArray`, a `Span<T>` | a global, one array made once: every name of it is a name of that array | supported; a row may name a table of another class wherever that is declared |
| `static readonly` table of constants that is copied (`ToArray()` of numbers, `CopyTo`) or read through a `ReadOnlySpan<T>` or `ReadOnlyMemory<T>` (#3080) | a constant table, copied or read through a read-only view of it ([views](views.md)) | supported |
| `static readonly` table of constants of several dimensions, `T[,]` (#3083), that is only read: `T[i, j]`, `Length`, `GetLength` of a constant dimension, `foreach` | a constant table of one dimension, the last index running fastest; an index whose form does not show that it lies in its dimension is checked against it | supported; elements are numbers, `char` or `string` |
| Any other array of several dimensions (#3730) whose sizes are constants, the same for every array it is given: a local variable with an initializer, a field of a class, a `static` field; `t[i, j]` read, written, stepped or passed by reference, `Length`, `GetLength` of a constant dimension, `foreach`, `Array.Clear(t)` | one array of one dimension, `new int[2, 3]` made with 6 elements, with the same checks of the indices | supported; elements are numbers, `char` or `bool`. Refused by name: other sizes, a field code outside the assembly can name, the array used as a whole (a parameter, a result, a second name), a copy to an array of another rank |
| `static readonly` table of tuples of constants, `(int Offset, int Bits)[]` (#3115), that is only read: `T[i].Offset`, `T[i]`, `T.Length`, a deconstruction, `foreach` | a constant table per element that is read, `T_Offset` and `T_Bits`; an entry read as a value is made of its elements, and one nothing reads is left out | supported; elements are numbers, `char` or `string`; written, handed on, viewed or read with `^i` or a range it is `PLY1002`, and so is one the initializer of another field reads |
| a table of tuples `public` in a `public` class, written, handed on, computed or not `readonly` | — | `PLY1002` |
| a `public static readonly` array of a `public` class or struct whose value is computed, whose rows are arrays, whose elements are written or whose array is handed on (#4361) | a global named as the field with a small first letter, or the next free name, and a public function `T()` that gives it: the same array at every call, whose elements a caller may write, as the field shows it; the module itself reads the global | supported; an array of structs is `PLY1002` |
| a static property whose getter computes, `static string[] Extensions => [".qoi"];`, of a static class or a struct (#4360) | a function of the module without parameters named as the property, beside the host `C_P`, which every read calls | supported; one of a class that holds objects is a [static method](classes.md#c-frontend) of it |
| `static T P { get; set; }`, `static T P { get; } = v;` whose value is no constant (#4360) | a global, as a field of that value; a `public` one without a setter is shown by a function as an array is | supported; one that is `public` in a `public` class and has a setter is `PLY1002`, and so is a setter with a body, "a static property with a setter of its own" |
| `static readonly S F = v;` and `static S P { get; } = v;` of a struct of numbers, truth values, enums and such structs (#4362) | a function `F()` that gives the value, which the import computes: `new S(1, 2)` | supported where `v` touches no static field that is state and does not trap; `PLY1002` otherwise, as for a struct that holds an array or an object |
| reads, assignments, `++`, `--`, compound assignments, also as `Class.field` | `IrGlobalRef`, `IrGlobalAssign`, `IrStep` | supported |
| a local or parameter of the name of a field | hides the field, as in C# | supported; the backend renames what would clash |
| `public` static field that is not `readonly` | — | `PLY1002`: JavaScript code that imports a module cannot assign its exports, and the field made private would no longer be what the class shows |
| initializer that the one of a global cannot hold: a list or an array passed as a span, `Build(4, [1, 2])`, a spread, `[.. T, 3]`, an endian read (#3110) | a private function of the module, `T_initial`, whose call is the initializer; a private or protected member of a class it names is `internal` | supported where it reads and writes no static field that is state, itself or through a call; otherwise `PLY1002` |
| initializer that reads a later field or its own, or calls a method that reads or writes a static field: itself, through a method handed to it that it or a query runs, `T = Make(F)`, or through any override or implementation its virtual and interface calls and its `using` may reach | — | `PLY1002` |
| static constructor of a static class, a class or a record, in any part of it (#3737) | a private function of the module, `initialize` for the class the module is named after and `C_initialize` for a class `C`, that the initializer of the module runs; several are called by one `initialize` | supported where nothing shows when it runs: it reads and writes static fields of its own class only, itself and through what it calls, has no `throw` of its own, and no initializer of another class reads a static field of its class; otherwise `PLY1002`. A trap in it is a trap when the module is loaded, a `TypeInitializationException` at the first use in .NET |
| array or string field without an initializer that a statement of the static constructor's own block gives its first value, `T = new int[256];` (#3737) | the initializer of the global | supported where the value names no variable of the constructor and no static field that is state, and nothing uses the field before; otherwise `PLY1002` |
| static constructor of a struct or a generic class, static property of a generic class, an attribute on a field (`[ThreadStatic]`), `volatile`, `Interlocked`, `lock` | — | `PLY1002` |
| array field that is assigned, or has no initializer; a string field without an initializer (null); a static field of a struct type that may be assigned, an array of structs | — | `PLY1002` |

## JavaScript frontend

A variable of the module is typed like a local, from every value that reaches it in any imported
function and in its initializer.

| Construct | Becomes | Status |
| --- | --- | --- |
| `let`/`var` at the top level of the module, with or without an initializer | a global | supported |
| `const` at the top level holding a typed array or an array literal whose elements the file writes | an array global | supported; one only read stays a constant table |
| `const K = Ops.Hex32ToDWords('428a2f98' + …)`, `const S = 'a' + 'b'`: a `const` at the top level whose value is a call, an operation, a template or a key of another value, and that a function of the file reads (#1410) | a read-only global, its initializer computing it once, in source order | supported; so is `const VEST4 = new VESTProfile(…)`, an object made with `new` (no Array or typed array), made when the module loads as a call's value is, while a `let` or `var` of one that a function reads stays refused (#2736); so is `const CACHE = new Map()` or `new Set()` a function reads, typed by its JSDoc `@type {Map<K, V>}` or by what the file stores into it, which keeps what one call stores for the next (#2787), while a `WeakMap`, a `WeakSet` and `new Map(entries)` of elements that are no pairs stay refused, and Rust refuses a global collection kept in insertion order by name; one only the top level reads stays a local of the module's initializer, a literal one a constant; a string or a list of strings written as `+` of literals and templates without substitutions is a constant too (#2377), so a function reading it is pure, and `const SBOX = build(TABLES[7])` reads an element of a list computed before it |
| `const LEVELS = [new Level(24), …]`, `const N = T.length`, `const P = [T[0], N]`: a variable a function reads whose initializer the IR does not take as static, and one whose initializer reads such a variable (#2641) | a global that starts empty (zero, the empty string, an empty list, a new array of the listed length) and that the module's initializer assigns in front of the first statement of the top level after its declaration; a listed array is filled element by element | supported; the initializer `initialize` is made for a module without one. An array computed otherwise, `T.slice(0, 2)` or `[...T]`, starts as a new array of the length it has whatever the module ran before - its value calls no function and reads only constants and `const` variables with static values, so the length is computed at translation - and the module's initializer copies the computed elements into it (#2660); one of any other length, `T.slice(0, n)` of a `let n`, is `PLY1102` ("an array in the variable S of the module that is computed when the module loads"): the module's initializer fills an array global, it does not replace it |
| a statement of the module's initializer that reads a variable declared after it - itself, or through the functions it calls, the overrides of the methods it calls and the functions it makes values of | — | `PLY1102` ("K, read before the module computes it"): JavaScript finds the variable not yet given its value, the IR gives every variable its value before the initializer runs |
| `N = [7]`, `[N] = [[5]]`: a statement that gives an array variable of the module another Array (#3938) | an assignment of the array global | supported; a reader that took the old Array keeps it, as in JavaScript; a statement or a `for…of` that took the Array before a call replaces it goes on with it; the C#, JavaScript, Python, Perl, Rust, Go and C++ backends write it (Rust only an Array nothing else holds); an exported one is a property with a private setter in C#, one of a read-only type where its Arrays are frozen (#3754), and a live binding in JavaScript; any other refuses it with `PLY0174` ("the replaced array global N") |
| `const GF256_BYTE_MUL = GF256_MUL`: a `const` naming a `const` array global declared before it, also through a chain of them (#3810) | that global, under a second name: a write through either is seen through the other | supported; what the module runs before the alias's declaration and reads it, directly or through a function, an inherited constructor or an override it calls (#3839), is `PLY1102` ("GF256_BYTE_MUL, read before the module computes it"), where JavaScript throws; a `let` or `var` alias stays a global of its own |
| `let x;` read by a function before that function can have assigned it | — | `PLY1106`, as for a local |
| `export const`, `export let`, `export var`, `export { x }`, `export default x`, and a value a CommonJS or UMD module hands out through `module.exports = { … }`, `exports.X =`, `module.exports.X =` or its factory's result (#3783) | a public member of the module in C#, JavaScript, Python, Perl and Rust, read or not (C++, Go and Kotlin keep it private and the JVM has no member for a constant, #4098): in C# a `public static` field, or a property `{ get; private set; }` (C# 6 and later) for one the module assigns later, so an importer reads the current value, and a property of a read-only type for a frozen Array (#3754); in JavaScript the export, under its own name where a local of a function hides it (`export { x$g as x }`), and a getter for a live binding where the target is CommonJS or a script; in Python a module global listed in `__all__`; in Perl a package variable in `@EXPORT_OK`; in Rust a `pub static` of an array, otherwise a private static behind a `pub fn` that reads it | supported. An exported Array that is not frozen is a global even where the module never writes it, as an importer may; one of numbers the module writes holds doubles where JSDoc states no type, while a frozen one keeps its element type. A value computed in the export, `module.exports = { K: 1 << 4 }`, is a `const` where the export stands; one under a name the module declares as another value is `PLY1102`; one no member holds - an object of data, a table of tuples or a value of several types, which the translation holds in a form of its own, each name but the last of a chain `exports.A = exports.B = 7`, a variable that is `undefined` when the module has loaded, or a value `module.exports` or `export default` copies from a variable the module changes later, which a live member would show changed - is the warning `PLY1108` ("export 'K' is not part of the translation"). A module that hands out values and no function, a table of data such as Cipher's `shark-cboxes.data.js`, is a module of those values (#4140); a file that hands out nothing and has no function is `PLY1102` ("a file without a function"), never an empty module |
| a statement other than a declaration at the top level of a module - a call, an assignment, an `if`, a loop, a `throw`, a `const` of an object | the initializer of the module, a function `initialize` (`initialize1`, … where the name is taken) whose locals those `const`s are, run once as the module loads | supported (#1365), with or without variables of the module (#3710). Left out are a statement that can neither be observed nor throw (names the file has declared by then under `!`, `void`, `typeof`, `===`, `!==`, `&&`, `\|\|`, `?:`; a frozen literal nothing reads; a name it declares nowhere or further down, a member read and any other operator run), a pure definition of the file's functions (`module.exports = { f() { … } }`, a wrapper of nothing else), an export of names that have their value by then in a file imported alone (`module.exports = { f }`, `exports.f = f`; a linked module's exports are taken out before), and a call of a name the file declares nowhere, `Register(f)`, which is the host's: the caveat `js-host-call` names each with its line. A function of the language (`String(run())`), a timer, an imported name and a call whose arguments call, store or count are no host's: they run or are `PLY1102`. A file of such statements that has no function and hands out no value is `PLY1102` ("a file without a function"). An immediately invoked function that is no wrapper of the file, a TypeScript-style enum among them, stays `PLY1102` |
| `const T = buildTTables()`: an initializer that calls a function of the file reading or writing variables of the module declared before it, directly or through the functions it calls by name (#2652); `const BYTE_OPS_128 = MakeByteOps(128)`: one that makes an object of a class of the file, with `new` or through a call, whose constructor - its own, one of a class it derives from, the values of their field declarations or a method they call - reads such variables (#3839) | a global the module's initializer assigns in source order, as above | supported; an array of fixed length computed so stays `PLY1102`, as the module's initializer fills an array global whose length it knows; one a statement replaces as well is given its array there (#3938) |
| initializer that reads a later variable (temporal dead zone) or calls a function that reads or writes one, or the variable itself, a constructor with `new` and the overrides of the methods it calls included (#3839) | — | `PLY1102` ("an initializer that calls Make, which reads or writes a variable of the module", "… calls the constructor of B, …") |
| `const X = Make(); class B { … }` where `Make` makes a `B`: an initializer that makes an object of a class declared after it or calls a static method of one, itself or through the functions it calls (#3839) | — | `PLY1102` ("a use of B, a class the module declares after X"): JavaScript throws a ReferenceError as the module loads; a constructor function is hoisted and imports |
| `const X = g(); const T = [7];` where `g` reads `T`: an initializer or a statement of the module's initializer that reads a constant of the module - a number, a string, a table - declared after it, directly or through the functions, methods and constructors it runs (#3841) | — | `PLY1102` ("T, read before the module computes it"): JavaScript throws a ReferenceError as the module loads, the IR has the constant's value from the start; a constant declared before, or read only by functions the module's initializer never runs, imports |
| a variable holding an object literal; a string variable declared without an initializer | — | `PLY1102` |

A function an initializer calls is imported with the module.

## C# backend

The same form in every profile from `net2.0` to `net10.0`: a private static field of the generated
class, initialised in its declaration, with no static constructor, so that the class keeps
`beforefieldinit`. An array global is `readonly` unless a statement replaces it (#3938), as is a global nothing writes; a constant one is a
`const` (#2601). A global without an initializer is given its zero
all the same, because the compiler warns about a field nothing assigns (CS0649). An initializer that
wraps around stands in `unchecked(...)`. A name that is a keyword is written with `@`; a local named
like a global is renamed, the global keeps its name.

```csharp
private static uint _state = 2463534242;

private static int _calls = 0;

private static readonly uint[] _buckets = new uint[4];
```

## JavaScript backend

The globals stand after the constants and before the functions, so they are private to the module
in every format: at the top of an ES module, in the body of a CommonJS module after `"use strict"`,
inside the function of a script (`--module iife`), which returns only the functions.

| Level | Scalar | 64-bit | Array |
| --- | --- | --- | --- |
| ES5 | `var state = 2463534242;` | `var s = { hi: 20529293, lo: 3418323524 };` | `var t = $new($len(4), 0);`, a typed array with `--typed-arrays` |
| ES2015, ES2017 | `let state = 2463534242;` | `let s = { hi: 20529293, lo: 3418323524 };` | `const t = new Uint32Array($len(4));` |
| ES2020, ES2022 | `let state = 2463534242;` | `let s = 88172645463325252n;` | `const t = new Uint32Array($len(4));` |

An array global a statement replaces is a `let` (#3938) at every level from ES2015 on.

A 64-bit global below ES2020 is the object `{ hi, lo }` of its two halves, as every 64-bit value is
there; the helpers that compute with it return new objects, so the global is replaced on every
assignment and never changed in place. A global that a parameter or a local of some function would
hide is written with `$g` appended.

## Fixtures and checks

`tests/fixtures/prototype/state` holds Marsaglia's xorshift32 (shifts 13, 17, 5; seed 2463534242)
with a call counter, xorshift64 (13, 7, 17; seed 88172645463325252), a histogram in an array global,
a CRC-32 whose table the first call fills and a journal that keeps a string and a ring of the last
four strings it held, each in C# and in JavaScript. `ModuleStateTests` calls
every one in sequence in one fresh load - a node import in every level and module format, a build of
the C# against every profile's reference assemblies - and compares with the published values: the
first three numbers 723471715, 2497366906, 2064144800 and 8748534153485358512, 3040900993826735515,
3453997556048239312; CRC-32 of "123456789" = 3421780262 on the first and the second call.

## Not yet

Instance state, public mutable
state, threads and atomics, and module graphs of several files.
