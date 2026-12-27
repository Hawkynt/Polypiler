# The JavaScript backend

**Status:** implemented for the prototype's typed IR at ECMAScript 5, 2015, 2017, 2020 and 2022.
Related: [JavaScript frontend](JAVASCRIPT-FRONTEND.md) · [C# backend](CSHARP-BACKEND.md) ·
[backends: tree, passes, printer](BACKENDS.md) · [pipeline](PIPELINE.md).

`Polypiler.Core.Backends.JavaScript` writes one module or script, exporting the IR's public
functions. For the `Example.cs` in the [C# frontend guide](CSHARP-FRONTEND.md):

```sh
polypiler translate Example.cs --from csharp --to javascript --profile es2022 --output generated
```

The default format is an ES module, `generated/Example.mjs`. It can be loaded with
`import { Twice } from './generated/Example.mjs'`; `Twice(21)` returns `42`.
The CLI also writes `polypiler.manifest.json`, recording generation and the selected profile;
it does not turn generation into execution evidence.

## Pipeline and project

```mermaid
flowchart LR
  IR["Optimized structured IR"] --> Legalize["Legalize:<br/>IR helpers, traps, wide integers,<br/>portable floating point"]
  Legalize --> Check["Verifier and profile check"]
  Check --> Writer["Writer builds JsProgram"]
  Writer --> Passes["O0500 helper inlining<br/>O0501 unused declarations"]
  Passes --> Printer["JavaScriptPrinter"]
  Printer --> File[".mjs / .cjs / .js"]
```

| Source | Responsibility |
| --- | --- |
| [JavaScriptEmitter.cs](../../Polypiler.Core.Backends.JavaScript/JavaScriptEmitter.cs) | `Check`, `Build`, `Emit`, core expression writing and generated-file metadata |
| [Profiles/](../../Polypiler.Core.Backends.JavaScript/Profiles/) | Language level, packaging, keywords and capability replacements |
| [Library/](../../Polypiler.Core.Backends.JavaScript/Library/) | Which IR helper or portable implementation legalization binds |
| [Syntax/](../../Polypiler.Core.Backends.JavaScript/Syntax/), [Printing/](../../Polypiler.Core.Backends.JavaScript/Printing/) | Target tree, reader/rewriter and final printing |
| [Passes/](../../Polypiler.Core.Backends.JavaScript/Passes/) | Helper inlining and removal in module or IIFE scope |
| [IR helpers](../../Polypiler.Core.IR/Helpers/) | Shared arithmetic, trap and wide-integer implementations |

`Build` exposes the tree after the requested target passes. The `Emit` overload taking
`TargetPassOptions` uses them, as the CLI does; simpler overloads do not. Library callers must
legalize the module for the profile and float mode before emitting it. The syntax reader uses
Acornima to parse generated code back into the target tree.

## Profiles and packaging

| `--profile` | Default format | Important representation boundary |
| --- | --- | --- |
| `es5` | `cjs` | `var`/functions, helper-based classes and collections, plain arrays unless `--typed-arrays` is supplied |
| `es2015` | `esm` | Block bindings, classes, typed arrays, `Math.imul` and `Math.fround` |
| `es2017` | `esm` | Native async syntax where the IR contract permits it |
| `es2020` | `esm` | Fixed-width 64-bit values use native `BigInt`; null-aware syntax becomes available |
| `es2022` (default) | `esm` | Newer class-field/private-field and error forms where applicable |

`JavaScriptCapabilities.Standard` records each construct's first level and its fallback.
Selecting an older level selects the fallback, not a polyfill dependency that the user must
discover separately.

| `--module` | File | Export surface |
| --- | --- | --- |
| `esm` | `<module>.mjs` | ES exports; unavailable with `es5` |
| `cjs` | `<module>.cjs` | CommonJS exports |
| `iife` | `<module>.js` | A script exposing the object named by required `--global <name>` |

For example:

```sh
polypiler translate Example.cs --from csharp --to javascript --profile es5 --module iife --global ExampleApi --output legacy
```

This writes `legacy/Example.js`; after loading the script, its public function is
`ExampleApi.Twice`. `--global` belongs only to `iife` and must be a valid identifier.
`--typed-arrays` declares that an ES5 host has typed arrays and `DataView`; later profiles already
include that capability. Neither profile selection nor Node-based tests prove every old browser
implements an optional ES5 host facility.

`--js-host node|browser` names the host ([ADR 0010](../adr/0010-ir-host-layer.md)); it defaults to
`node` for `esm` and `cjs` and to `browser` for `iife`, and the header states it only where it differs
from that default. On `node` the IR's host operations become `process.argv.slice(2)`,
`process.stdout.write` and `process.stderr.write`, `process.exit`, `process.env` (null when a variable
is not set) and `process.platform` mapped onto `linux`, `windows`, `darwin` and `other`. A browser has
no process: each host operation is refused once with "host operation '<name>' cannot be expressed in
profile '<profile>': it has no process".

The clock (#2067, #2068) works on every host and level, because `Date` is ECMAScript's own. The wall
clock is `Date.now()` in nanoseconds: a `BigInt` from ES2020, below that the pair of halves, made
exactly from the milliseconds in 16-bit pieces. The offset of the zone at an instant is
`getTimezoneOffset()` of that instant, in whole seconds east of UTC. The monotonic clock is node's
`process.hrtime.bigint()`, else `performance.now()`, else `Date.now()`, and it never goes below its last
reading. A sleep blocks with `Atomics.wait` (the capability `Atomics.wait`, ES2017) where the thread may
block, on node and in a worker. Where `Atomics.wait` throws (a browser's main thread), where
`SharedArrayBuffer` is missing, and below ES2017, it waits busily on `Date.now()`. A busy wait also
covers what `Atomics.wait` leaves of the length, so a sleep lasts at least as long as asked.

| Level | Wall clock and offset | Monotonic clock | Sleep |
| --- | --- | --- | --- |
| ES5, ES2015, ES2016 | `Date`, nanoseconds as halves | `performance.now()` or `Date.now()`, as halves | busy wait on `Date.now()` |
| ES2017 | `Date`, nanoseconds as halves | `performance.now()` or `Date.now()`, as halves | `Atomics.wait` where allowed, else busy wait |
| ES2020, ES2022 | `Date`, nanoseconds as `BigInt` | `process.hrtime.bigint()`, `performance.now()` or `Date.now()` | `Atomics.wait` where allowed, else busy wait |

The random number (#2574), the host operation `HostRandom`, an `f64` in [0, 1), is `Math.random()` on
every host and level. The frontend lowers `Math.random()` to it, `performance.now()` to the monotonic
clock divided by 10^6 (milliseconds with a fraction) and `Date.now()` to the wall clock in whole
milliseconds. C# draws from one `System.Random` shared under a monitor; a backend without host
operations refuses the draw by its diagnostic.

The files (#1760) are node's synchronous `fs`, which `process.getBuiltinModule("fs")` gives an ES
module and a script alike: `$fileOpen` returns an object of the descriptor, the mode and what is left to
read; `$fileRead` decodes a text file at its first read (`TextDecoder` with `fatal` for UTF-8, a
`Buffer` for Latin-1, ASCII and UTF-16, a lone surrogate refused) and gives the bytes of a binary file
as a `Uint8Array`, or an array below the typed arrays. Every error of node is an `IoError` by its
`code`; a directory and a file in the place of a directory are found by `statSync` first. A browser has
no file system: each operation of the files is refused once with "it has no file system". The
capability table says so with the entry `process.getBuiltinModule`, which only the `node` host has.

## Numbers and arrays

| IR value or operation | JavaScript form |
| --- | --- |
| `i8`/`u8`/`i16`/`u16` | Numbers with explicit masking or sign extension |
| `i32`, `u32` | Numbers coerced with `\| 0` or `>>> 0`; multiplication uses `Math.imul` or its fallback |
| `i64`, `u64` from ES2020 | `BigInt` values cut to width with `BigInt.asIntN` or `BigInt.asUintN` |
| `i64`, `u64` before ES2020 | `{ hi, lo }`, two unsigned 32-bit limbs; arithmetic and conversions use legalized IR helpers |
| `f64` | A JavaScript number |
| `f32` | A number rounded after operations with `Math.fround` or its replacement |
| Numeric arrays | Typed arrays where the profile provides them, plain arrays where it does not; 64-bit element representation follows the profile |
| Checked arithmetic, integer division and conversions | Explicit trap checks and arithmetic preserving the IR contract |

A number cannot hold every 64-bit integer exactly. The older-profile fallback therefore uses
limbs instead of silently converting a 64-bit value to a number. The limbs are the external
representation too: callers of an older-profile function taking a 64-bit parameter must supply
the pair. This fallback is for fixed-width values; it does not supply an arbitrary-precision
`BigInt` implementation to an old engine.

The backend emits the meaning of the IR, not the permissive behavior of arbitrary JavaScript.
An array access that must trap receives its check; integer division does not become a floating
division that happens to be coerced later. See [integer operations](../reference/integer-operations.md).

`--float accurate` (default) and `--float strict` select the floating-point policy. Legalization
uses native functions only under the accepted contract and otherwise binds the portable
implementation. Strict output carries the bitwise contract; a missing older `Math` API is not
approximated by a similarly named expression. See
[floating-point operations](../reference/floating-point-operations.md).

A value of the dynamic type `variant` ([variants](../reference/variants.md)) is a pair
`[tag, payload]` - `[0]` for `Empty`, `[1]` for `Null` - since a JavaScript number cannot tell an
`i16` from an `f64`: the tag is `v[0]`, a payload the frontend tested `v[1]`, one it did not
`$variant(v, tag)`, which throws the `InvalidCastError`; a date is `[7, days]`, an array of the type
an `Array` of pairs whose new elements are `[0]`. A payload of 64 bits is its `BigInt`, a currency its
ten-thousandths (`[6, 15000n]`), where the profile has the type (ES2020 on); below it either is refused.
A closed tagged union ([unions](../reference/unions.md), #1598) is the member's own value where
`typeof` tells every member apart (`number`, `bigint`, `string`, `boolean`, and one struct, object or
64-bit pair of halves as `object`): its tag `$unionTag(u, kinds)`, an untested payload
`$union(u, kinds, i)`, `==` `===`. Otherwise - two numbers, an optional member - it is the pair of the
dynamic type, `[tag, payload]`, its payload checked by `$variant`, `==` `$unionEq`. `==` of a union
with a struct member, or with a 64-bit integer written as its halves, is refused. The record of a
structural shape ([records](../reference/records.md), #1588) is a plain object of every key, made by a
factory function of its name, `FPShape()`, at every level; its fields are read and written as
properties.
`FormatVisualBasic`, Visual Basic's text of a number, is the helper `$fmtVb` over the exact digits of
`$exact`.

## Objects, control flow and runtime contracts

Struct values, classes and interfaces have different representations: value records are copied
where the IR requires value semantics; classes retain identity. Modern profiles use classes and
their available field syntax; ES5 uses constructor functions, prototype chains and accessors.
The [records](../reference/records.md) and [classes](../reference/classes.md) pages give the rules.

Generic instantiations and specialized copies can share one declaration when their emitted text
matches after renaming. Otherwise each keeps a type-qualified name. The decision includes what
the declarations call; see [generics](../reference/generics.md).

Optional values use explicit null-aware operations, with conditional fallbacks on older levels;
their meaning is not JavaScript truthiness. Strings use UTF-16 code units. Collections preserve
the IR's selected equality, insertion/slot order and mutation-during-enumeration contract, using
helpers where native `Map` or `Set` behavior differs. See
[optional values](../reference/optional-values.md), [strings](../reference/string-operations.md)
and [collections](../reference/collections.md).

Branches, loops, switches, exceptions and resource cleanup remain structured target constructs.
Closures retain shared captures and per-iteration bindings, including environment-object
fallbacks below ES2015. Generators and async functions use their profile's native syntax or
lowered helpers/state machines for the supported IR. The contracts and restrictions are in
[functions and closures](../reference/functions-and-closures.md),
[sequences](../reference/sequences.md), [async](../reference/async.md) and
[exceptions](../reference/exceptions.md).

Views and pointers keep bounded region semantics, not raw JavaScript addresses; see
[views](../reference/views.md) and [pointers](../reference/pointers.md). Foreign calls require a
`--bind <library>=<module-or-global>` binding for each native library. ES modules import it,
CommonJS requires it, and an IIFE uses the specified global object. JavaScript does not acquire
a native ABI bridge merely by emitting that call; the binding must meet the
[foreign-call contract](../reference/foreign-calls.md).

## Helpers, refusals and verification

Shared arithmetic and portable floating-point helpers enter the IR before emission. Operations
specific to JavaScript's runtime representation use the backend's own helpers. Only required
helpers and their dependencies are carried; eligible ones may be inlined or removed by O0500 and
O0501. Their licences and origins are recorded with the output; see
[backend helpers](BACKENDS.md#helpers-one-library-in-the-ir) and
[licence of emitted code](../../LICENSE-OUTPUT.md).

`PLY1152` (exit 3) reports a construct with no valid form in the chosen profile, including missing
required bindings. Invalid IR receives verifier diagnostics. Invalid profile/module combinations,
such as `--profile es5 --module esm`, receive the CLI usage diagnostic `PLY0003` (exit 2).
The backend refuses instead of emitting a construct that the chosen language level cannot parse.

[Backend unit tests](../../Polypiler.Tests/Backends/JavaScript/) cover profiles, capabilities,
scope, numeric forms, syntax and helper selection.
[JavaScriptProfileTests](../../Polypiler.Tests.Acceptance/Prototype/JavaScriptProfileTests.cs)
and the other [prototype acceptance tests](../../Polypiler.Tests.Acceptance/Prototype/) load
the output in Node for each packaging/level combination and compare against the interpreter
and compiled source. Parsing as the requested level checks the syntax independently of a modern
Node engine accepting newer syntax. These checks establish the tested contracts; they do not
claim that an actual ES5-era engine ran the output.

The runner (`Polypiler.Core.Verification/Runners`, [#234](https://github.com/Hawkynt/Polypiler/issues/234)):
`NodeRunner` is the language runner `javascript` on the locked `node`, built on `LanguageRunnerBase`
(`ExecuteFunction`, `RunVectors`, `Record`) and an `IHelperRunner` for the frontend's bridge script.
`Compile` is `node --check` of every `.js`, `.mjs` and `.cjs` file; a rejection is `PLY0030` with
`PLY1191` (`file:line: SyntaxError: text`). A call runs `__driver.mjs` (`NodeDriverGenerator` in front
of the driver and image codec `Runners/Node/images.mjs.txt`) in a process of its own per operation.
The entry module is `exports` or `main` of `package.json`, else `index.mjs`, `index.cjs`, `index.js`,
else the one JavaScript file. A `.cjs` entry, or a `.js` entry without `"type": "module"`, loads
through `createRequire`; any other through `import()`. The export is a dotted path into the module's
exports. The signature always comes from the caller.

The driver maps the images to JavaScript values: integers up to 32 bits and `char16` are `Number`,
64-bit integers and `bigint` are `BigInt`, `bytes` and sequences of numeric scalars are their typed
arrays, other sequences and tuples are `Array`, records are plain objects, `opt` is `null` when
absent. A result is accepted only when it is of its type's class and range, so 0.5 for `i32` is
`!result-type number:0.5`, never a coerced value. `NaN` is written in its canonical pattern. `inout`
sequences, records and tuples are re-encoded after the call; other `inout` and every `out` parameter
go in as a holder `{ value }`. Thrown values: an error with `code` `Overflow`, `DivideByZero`,
`IndexOutOfRange`, `NullReference` or `Unreachable` is that trap; `RangeError: Division by zero` is
divide-by-zero; a `TypeError` reading or setting properties of `null`/`undefined` is null; an invalid
array or buffer length is invalid-argument; any other named error is `other:<name>`, any other value
`other:NonError`. Output written by the function under test is `PLY1195`, as is driver output that is
no image or trap line. A module that throws while loading, or a missing export, is `PLY1192`.
`RunTests` runs `node --test --test-reporter=tap` and reads the TAP counts and failures (`TapParser`).
`NodeRunner.Explain` adds `PLY1194` with the call's values after each `PLY0051`/`PLY0052`. The
acceptance tests (`NodeRunnerCaseTests`, `NodeRunnerTests`, `infra-run-js.feature`) run in the
layer `js` against `tests/fixtures/runner-javascript`.

### The TypeScript runner

`TypeScriptRunner` ([#747](https://github.com/Hawkynt/Polypiler/issues/747)) is the language runner
`typescript` on the locked `node` and `typescript`, built on `LanguageRunnerBase` and an
`IHelperRunner` (`node <script>`). Every build is `tsc -p . --pretty false` with the runner's
`tsconfig.json` (`strict`, `target: ES2022`, `module: NodeNext`, `rootDir: .`, `outDir: out`,
declarations on, no ambient `types`) and a `package.json` of `"type": "module"` where the program has
none; a rejection is `PLY0030` with one `PLY1991` per compiler error, carrying its `TS` id, text and
source range. A package must be an ES module without dependencies, since nothing is installed:
otherwise `PLY1996` and no build. The entry module is `index.ts`, else `index.mts`, else the one
TypeScript module. A call compiles the unit together with `driver.ts` (`TypeScriptDriverGenerator`:
the JavaScript driver and image codec above, opted out of type checking, with exit codes 97 for a
protocol error and 98 for a missing export) and runs `node out/driver.js`.

The signature of an export comes from the declaration file `tsc` writes for the entry module
(`TypeScriptSignatures`). `Derive` maps it by the table of #747; a supplied signature always wins
and is only checked against the declaration, `PLY1995` when it does not fit:

| TypeScript declaration | Derived image | A supplied signature may also name |
| --- | --- | --- |
| `number` | `f64` | `f32`, `char16`, every integer type up to 32 bits |
| `bigint` | `bigint` | `i64`, `u64` |
| `boolean`, `string` | `bool`, `utf16` | `utf8` for a `string` |
| `Uint8Array` | `bytes` | `seq<u8>` |
| the other typed arrays (`Uint8ClampedArray` too) | `seq` of their element | - |
| `T[]`, `readonly T[]`, `Array<T>`, `ReadonlyArray<T>` | `seq<T>`, passed as a plain array | - |
| `T \| undefined`, `T \| null`, optional parameter or member | `opt<T>`; an absent value is `undefined` unless the type admits `null` | `T` itself |
| a tuple of two or more elements | `tuple<…>` | - |
| an interface or object type of the above | `record{…}` in declaration order | the fields in any order |
| `void` result | no result | - |

A function, a class instance, `any`, `unknown`, a generic or overloaded export and a rest parameter
have no derived image (`PLY1995`); `any` and `unknown` accept every supplied type. An array, tuple or
record may be `inout`; TypeScript passes nothing else by reference. A number given an integer type is
converted exactly, and a result outside the type's range or not an integer is `!result-type`.
Thrown values follow `TypeScriptTraps`: `RangeError: Division by zero` is divide-by-zero, a
`RangeError` for an invalid array, typed array or buffer length invalid-argument, one that names
bounds or an offset (`DataView`, `set`) bounds; every other error is `other:<constructor name>` and a
thrown value that is no error `other:<typeof>`. A module that exits or throws while it loads is
`PLY1992` with its exit code. `RunTests` compiles a package (its own `tsconfig.json`, else the
runner's) and runs `node --test` on the compiled test files in `out` (`*.test.js`, `*.test.mjs`,
`*-test.js`, `*_test.js`). `TypeScriptRunner.Explain` adds `PLY1994`. The acceptance tests
(`TypeScriptRunnerCaseTests`, `TypeScriptRunnerTests`, `infra-run-ts.feature`) run in the layer `js`
against `tests/fixtures/runner-typescript`.
