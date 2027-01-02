# The JavaScript frontend

**Status:** implemented for the typed prototype subset, including the value and object families
linked below. It imports supported JavaScript algorithms, not a browser or Node.js application.
Related: [JavaScript backend](JAVASCRIPT-BACKEND.md) · [C# frontend](CSHARP-FRONTEND.md) ·
[pipeline](PIPELINE.md).

`Polypiler.Core.Frontends.JavaScript` parses source with Acornima and infers a static IR type from
the values that reach each parameter, local and result. JSDoc can state a boundary contract; it is
not required on every function. Save this as `example.js`:

```javascript
/** @param {uint32} x @returns {uint32} */
export function twice(x) {
  return Math.imul(x, 2) >>> 0;
}
```

```sh
polypiler translate example.js --from javascript --to csharp --output generated --explain-types
```

The default C# target writes `generated/example.cs`; `twice(21)` returns `42`.
`--explain-types` prints why the frontend chose each type. The output manifest records exports,
source hashes and semantic caveats; generation alone is not runtime verification.

## Pipeline and project

```mermaid
flowchart LR
  Files["Source and supported required modules"] --> Graph["ModuleGraph / Acornima"]
  Graph --> Collect["FunctionCollector:<br/>functions, classes, constants, state"]
  Collect --> Infer["TypeInference:<br/>value flow, JSDoc, calls"]
  Infer --> Copies["Copies for private functions<br/>used with different kinds"]
  Copies --> Lower["Lowering and ModuleState"]
  Lower --> IR["IrModule, caveats,<br/>type explanations"]
```

| Source | Responsibility |
| --- | --- |
| [JavaScriptFrontend.cs](../../Polypiler.Core.Frontends.JavaScript/JavaScriptFrontend.cs) | Import orchestration, diagnostics, caveats and type explanations |
| [JsDoc.cs](../../Polypiler.Core.Frontends.JavaScript/JsDoc.cs) | Supported type contracts at the source boundary |
| [Inference/](../../Polypiler.Core.Frontends.JavaScript/Inference/) | Value-flow typing and specialization of private functions |
| [Modules/](../../Polypiler.Core.Frontends.JavaScript/Modules/) | Supported module wrappers, linking and reachability |
| [Lowering.cs](../../Polypiler.Core.Frontends.JavaScript/Lowering.cs), [Lowering.Expressions.cs](../../Polypiler.Core.Frontends.JavaScript/Lowering.Expressions.cs) | Statements and expressions into typed IR |
| [Records/](../../Polypiler.Core.Frontends.JavaScript/Records/), [Objects/](../../Polypiler.Core.Frontends.JavaScript/Objects/) | Fixed shapes, constructors, classes and member typing |
| [Integer/](../../Polypiler.Core.Frontends.JavaScript/Integer/), [String/](../../Polypiler.Core.Frontends.JavaScript/String/), [Sequences/](../../Polypiler.Core.Frontends.JavaScript/Sequences/) | API mappings and the semantic lowering of these families |

## Parsing and module selection

`JavaScriptFrontend.Import(path, source, exports, read)` accepts a script or module. Without an
export selection it imports all collected functions. `--export` selects the public functions and
their reachable callees; an unknown name is an error. This is a translation boundary, not execution
of the file's exports machinery.

The optional `read` callback supplies required files. The CLI supplies file access for supported
CommonJS, UMD and wrapper shapes; the graph links the collected definitions and maps diagnostics
back to their original files. This is not a general Node package resolver. The accepted wrappers,
dependency order and reachability rules are described in [module graphs](../reference/module-graphs.md).

Functions, classes, constants and relevant module initialization are collected before lowering.
Module state follows the supported initialization contract in
[module state](../reference/module-state.md); arbitrary effects at load time are not evaluated by
running the user's JavaScript.

## Types and semantic operations

| Source evidence | IR interpretation |
| --- | --- |
| General JavaScript numeric arithmetic | `f64`, not an integer guessed from a name or a sample value |
| Bitwise operators, `Math.imul`, coercions such as `>>> 0` | Explicit `ToInt32`/`ToUint32` semantics and fixed-width integer results |
| Typed arrays | Their element type; reads and stores remain typed operations |
| JSDoc numeric contracts | `int8`, `uint8`/`byte`, `int16`, `uint16`, `int32`/`int`, `uint32`, `int64`, `uint64`, `float32`, `number`/`float64` |
| `boolean`/`bool`, `string` contracts | `bool` and UTF-16 `str` |
| A branch a kind test rules out: `typeof x`, `typeof x.length`, `Array.isArray(x)` or the truth of `x`, under `!`, `&&` and `\|\|` (#2373, #2875, #2912) | Left out, and what it does says nothing of the types, where the type the inference gives `x` decides the test against it. JSDoc is a hint here, never a guarantee: the deciding type is the join of what the callers of the file pass, so one that passes `null`, a number or a string keeps the branch. Only a function nobody of the file calls takes its stated type, the type it is translated with, which its signature enforces; a value outside it is a contract violation in the target - C# throws where JavaScript would read the value - not an input the dropped branch handles |
| Calls and assignments | Constraints propagated through parameters, locals and results |
| Private functions called with different supported kinds | Specialized copies where the inference can separate the calls |
| Private functions whose JSDoc int32 parameters the calls widen to doubles | One int32 copy where it lowers to less, its other parameters typed as the function's (#3881); the calls of the file call a guard that runs the copy for arguments that are int32 and not -0 and the function, unchanged, for any other (#3410); the copy reads int32 fields of an object parameter that only constructors write as integers of [0, 2^15 - 1], which the guard tests (#3405) |
| Bounded `BigInt` expressions | A fixed-width integer where the bounds prove it fits; unbounded values are refused |
| Numbers, truth values, strings, `null` and `undefined` reaching one place | A `variant` (#1593): its operators are calls of the helpers of JavaScript's semantics table (`Semantics/JsHelpers.cs`), and the module names the table in `DynamicSemantics`, so the shared de-dynamicization narrows what the values prove after all |

The source-level fixed point in `Inference/TypeInference.cs` stays where the types are inferred:
assignments, calls, returns and uses are iterated until nothing changes. A place it cannot give one
kind of those a variant holds becomes a variant instead of a refusal, and so does an operator whose
operands no typed operator takes, such as `true + 1` or `'7' * 2`; a value goes into a variant with the
tag of its kind and comes out of one as `ToNumber`, `ToString` or `ToBoolean` makes it. `Number.isNaN`
and its kin convert nothing, so of a value that is no number they are false. Two kinds no variant
holds both of, such as a number and an array, are still `PLY1105`. A `++` of a variant inside an
expression and the `undefined` of a call of a function that returns nothing inside an expression are
refused by name (`PLY1102`): the IR has no expression that both runs the effect and yields the value.

A translated class is closed (#2849). A concrete class the file defines, and every method of it the
file does not override itself, is no extension point of the translated API: code outside cannot
subclass it to change what its methods do. The C# backend seals a class nothing in the file derives
from and keeps a method no override reaches non-virtual, and a JVM backend makes them final. So
a call of such a method reaches only the overrides the file defines, and an array handed to it is
only read when every one of them only reads it (#2756); the copy of narrower numbers a caller takes
for it (#2519) is decided in the function that hands the array on, whichever function asks. Dispatch
stays open, and the call is no read, only through an interface or an abstract base class that is
public and that the file never fully implements itself: one outside code is meant to implement.

The distinction between a number and its integer coercion matters. A double addition is not
silently changed to wrapping `i32` arithmetic. An inferred integer parameter also narrows the
caller contract: JavaScript could coerce a fractional or non-finite number at its use, while the
translated function may require the integer itself. This is recorded as a caveat.

The supported construct families lower to the same IR as the other frontends:

| Family | Contract |
| --- | --- |
| Fixed-shape object literals | Value records, not arbitrary dictionaries; [records](../reference/records.md) |
| Classes and constructor functions | Identity, members and supported dispatch; [classes](../reference/classes.md) |
| `null`, `undefined`, null-aware operators | Explicit optional values and coercions; [optional values](../reference/optional-values.md) |
| Nested functions, lambdas and captures | Function values and shared captures; [functions and closures](../reference/functions-and-closures.md) |
| Arrays, `Map`, `Set` | Typed containers and ECMA enumeration/equality rules; [collections](../reference/collections.md) |
| Generators and array callbacks | Lazy sequences or eager callback operations as specified; [sequences](../reference/sequences.md), [sequence operations](../reference/sequence-operations.md) |
| Restricted async functions | The portable, order-insensitive subset; [async](../reference/async.md) |
| Strings, number conversion and frozen enum objects | [String operations](../reference/string-operations.md), [number text](../reference/number-text.md), [enums](../reference/enums.md) |
| Errors, catches and `finally` | Explicit exception operations; [exceptions](../reference/exceptions.md) |
| Typed-array subranges | Aliasing views; [views](../reference/views.md) |
| A conditional as a statement | `c ? a : b;` drops its value (ECMA-262 13.15.4: an expression statement's value is discarded), so it is a branch, as if spelt `if (c) a; else b;`: the test, then the chosen arm for its effects. A literal, a name, `this` or `void 0` arm has none and leaves its branch empty, so no value of either arm is made and the arms need no common type (#1699). |
| Labelled jumps and `switch` fall-through | The IR's `break` leaves the innermost loop or `switch` and its `continue` goes on with the innermost loop. A `break label` or `continue label` that passes an inner statement sets the function's pending jump (`$jump`, one code per jump) and leaves the innermost construct. Behind every construct it leaves, a test either completes the jump (clears it, then breaks or continues the named statement) or leaves the next construct. A labelled block that a `break` names, and a `switch` one of whose sections falls through, are a loop of one pass. Such a `switch` first chooses its entry section (`$entry`), then runs `if (entry <= i)` for each section in order until a `break` leaves (#229). Node agrees on `tests/fixtures/prototype/js/control.mjs`. |

Each reference page specifies the subset; the presence of a family here does not admit dynamic
property mutation, arbitrary prototype behavior or every method of a JavaScript built-in.

## Caveats are part of the result

`ImportResult` includes the module, diagnostics, caveats and `TypeExplanation` records. The CLI
puts caveats in `polypiler.manifest.json`. They are known changes at the import boundary, not a
claim that every JavaScript input has the same behavior after translation.

| Caveat | Boundary |
| --- | --- |
| `js-oob-read` | Invalid/fractional indexes, out-of-range writes and uninitialized array elements: the imported typed array model traps, truncates an index or reads its initialized zero (an empty string for strings) instead of all JavaScript behaviors |
| `js-div-zero` | Integer division/remainder under coercion can trap where JavaScript produces a non-finite number or a wrapped result |
| `js-param-integer-inferred` | An unannotated parameter inferred from integer-only uses requires the inferred integer contract |
| `js-param-array-inferred` | An unannotated array parameter takes the element/type contract of the arrays its calls supply |
| `js-sort-order` | An inconsistent double comparator, including NaN cases, is given the translation's stable-sort order |
| `js-throw-string` | Text thrown out of a function becomes an `Error` carrying that message |
| `js-host-call` | A call at the top level of a name the file declares nowhere, `Register(f)`, is left to the host and does not run in the translation; the caveat names each call and its line; a function of the language, a timer and a call whose arguments do something are no host's (#3710) |
| `js-locale-compare` | `localeCompare` is ICU's root collation of ASCII strings: a string with a code unit beyond U+007F raises a `NotSupportedException` where JavaScript returns its order, and a default locale that orders ASCII otherwise than root (`da`, `lt`) gives JavaScript another order (#3007) |

## Refusals and diagnostics

| Code | Meaning |
| --- | --- |
| `PLY1100` | JavaScript syntax error; exit 4 |
| `PLY1101` | A required type cannot be established or its stated contract is unsupported; exit 3 |
| `PLY1102` | A construct outside the subset; exit 3 |
| `PLY1103` | No longer raised: a `BigInt` nothing bounds is the IR's arbitrary-precision `bigint` (#2383) |
| `PLY1104` | A requested export does not name a function; exit 3 |
| `PLY1105` | Value kinds no variant holds both of reach one typed value (a number and an array, say); exit 3 |
| `PLY1106` | A read may precede definite assignment; exit 3. Behind `for (;;)` and `while (true)`, what every `break` of the loop has assigned is assigned (#2915) |
| `PLY1107` | An observed thrown value is not a supported error value; exit 3 |

For example, selecting `--export missing` from the example above receives `PLY1104`. The importer
does not invent a function or silently translate an unrelated export. The
[error catalogue](../errors/README.md) includes the remaining construct-specific refusals.

## Verification

[Frontend unit tests](../../Polypiler.Tests/Frontends/JavaScript/) cover inference, JSDoc,
definite assignment, selection, module graphs and refusals. The
[prototype acceptance tests](../../Polypiler.Tests.Acceptance/Prototype/) compare the original
under Node with the IR interpreter and emitted code over
[`tests/fixtures/prototype`](../../tests/fixtures/prototype/). They distinguish import caveats
from backend correctness instead of comparing outside the declared source contract.
The larger [Cipher corpus](../corpus/cipher.md) records what translates and what is refused;
it is evidence about those files, not general support for all JavaScript programs.
