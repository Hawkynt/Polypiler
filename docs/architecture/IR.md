# Canonical IR and analysis contracts

**Status:** proposed semantics, not a claim that these types or passes exist. See [PRD §4](../prd/02-core-architecture.md#s4), [§17](../prd/05-semantics-and-recovery.md#s17) and [§§29–30](../prd/08-interop-and-language-semantics.md).

The IR is language-independent **without erasing source-language behavior**. Some source rules must remain as explicit operations or policies until they are legally lowered. The IR is the structured typed tree of `Polypiler.Core.IR` ([ADR 0009](../adr/0009-structured-tree-ir.md), superseding the SSA parts of [ADR 0001](../adr/0001-ir-stage-invariants.md)); the verifier runs on every module before it is interpreted or emitted, and target legality is checked per profile by legalization and the backend's capability table.

## IR levels

[ADR 0015](../adr/0015-ir-levels.md) makes the IR a family of logical levels that share one semantic
specification — `IrType`, the operation vocabulary of `IrOperators` and `IrIntrinsicOp`, the effects of
[ADR 0012](../adr/0012-ir-effect-model.md) and the contracts of [ADR 0002](../adr/0002-numeric-contracts.md)
and [ADR 0014](../adr/0014-compatibility-contract.md). A level adds structure, never a second meaning of an
operation.

| Level | Kind | Status on `main` |
| --- | --- | --- |
| SIR, the structured tree | stored form | implemented: every frontend, pass and backend |
| DIR, SSA values in blocks with block parameters and arbitrary control flow | stored form | the data structure, its text and its bytes are implemented in `Polypiler.Core.DataFlow` ([DIR](#dir)); block parameters in a mutable arena per function, constants as values of the function ([ADR 0100](../adr/0100-dir-representation.md)); verifier (#130), interpreter, conversions and the `DataFlow` stage of the optimizer (#2212) are implemented, the rest follows in the issues of [#2203](https://github.com/Hawkynt/Polypiler/issues/2203) |
| BIR, behaviour before recovery: indirect transfers, flags, undefined values | legality set over DIR, the same object model ([ADR 0100](../adr/0100-dir-representation.md)) | decided; [#2221](https://github.com/Hawkynt/Polypiler/issues/2221) |
| AIR, algorithmic operations (the intrinsics and recognitions) | legality set over SIR and DIR | the intrinsics and recognition rules of today |
| TIR, target execution decisions | legality set over SIR and DIR | legalization and capability tables; the decisions and their order: [TARGET-EXECUTION.md](TARGET-EXECUTION.md) |
| MIR, [MachineIR](MACHINE-IR.md) | stored form | implemented in `Polypiler.Core.MachineSemantics` |

The tree enters DIR by SSA construction and leaves it by structuring, irreducible regions through a
dispatch loop; the round trip of [#2210](https://github.com/Hawkynt/Polypiler/issues/2210) verifies both. Frontends and backends keep the tree.

## DIR

`Polypiler.Core.DataFlow` (layer 3, over `Polypiler.Core.IR` and, for its analyses, `Polypiler.Core.Analysis`) holds DIR as
[ADR 0100](../adr/0100-dir-representation.md) decides it:

- **`DirFunction`** owns a mutable arena of values, instructions and blocks. `DirValue` and `DirBlock` are
  handles: numbers within their function. The entry block comes first; its parameters are the function's.
- **Values:** a block parameter, a constant or an instruction result. A constant (`bool`, an integer or a
  float, carried as `IrConst` carries it) is one value per type and value, usable in every block.
- **Instructions (`DirInstruction`):** an operation of the tree with its arguments and the result type.
  The operations are `DirBinary` (`IrBinaryOp`), `DirUnary`, `DirConvert` (`IrConversion`), `DirIntrinsic`
  (`IrIntrinsicOp`), `DirCall`, `DirLoadElement`/`DirStoreElement` (as `IrArrayLoad`/`IrStore`), `DirArrayLength`/`DirNewArray` (as
  `IrArrayLength`/`IrNewArray`) and `DirHost` (`IrHostOp`). Each means exactly the tree operation of the same
  name. A value keeps its origins (`OriginsOf`): the tree node it was converted from, with its source location.
- **Terminators:** `DirJump`, `DirBranch`, `DirSwitch`, `DirIndirectJump` (targets as edges, or unresolved),
  `DirReturn` and `DirTrap`. Every edge passes one argument per parameter of its target.
- **Edits:** `ReplaceUses` records an alias that every read resolves. `RemoveParameter` also removes the
  argument from every incoming edge. `Predecessors` lists the incoming edges as block and edge index.
  `Clone` copies the tables.

`DirText` prints and parses a function exactly (print, parse and print again gives the same text):

```text
fn sum(n: i32) -> i32 {
entry: jump loop(0, 0)
loop(i: i32, s: i32):
  c = lt.i32 i, n
  branch c, body(), exit(s)
body():
  s2 = add.i32 s, i
  i2 = add.i32 i, 1
  jump loop(i2, s2)
exit(r: i32): return r
}
```

**Instructions.** An instruction is `name = operation.type operands`. One without a result is written
`operation operands`, for example `store_element a, i, v` or `call @g(x)`.

- For a binary or a unary operator, the type is that of its operands. A comparison yields `bool`. For every
  other operation, the type is that of the result.
- Operator names are short: `add`, `sub`, `mul`, `div`, `rem`, `and`, `or`, `xor`, `shl`, `shr`,
  `shr_logical`, `eq`, `ne`, `lt`, `le`, `gt`, `ge`, `neg`, `not`. Checked and logical forms carry a suffix,
  such as `add_checked` or `logical_and`.
- Conversions are `convert_wrap`, `convert_trap` and `convert_saturate`.
- Arrays are `load_element`, `store_element`, `array_length` and `new_array`.
- Intrinsics are the lower-case `IrIntrinsicOp` name (`popcount`). Host operations are `host_` and the
  lower-case `IrHostOp` name (`host_writeoutput`).

**Constants** are written inline. Where the position fixes the type, the constant stands alone: both
operands of an operator, an edge argument, the returned value, a branch condition. Anywhere else it carries
its type, as `5:i32`. A NaN is written as its bits in hexadecimal, so it reads back exactly.

**Refused text.** Text that does not parse is refused with `PLY4106` ("DIR text line <n>: <reason>"). The
dataflow block `PLY4100`–`PLY4199` is registered for the diagnostics of DIR.

`DirFormat` writes a function as bytes in the manner of `IrModuleFormat`: magic `PLYDIRFN`, a version
(`DirFormat.Version`), the content and its SHA-256. It keeps every value number, name, alias, removed
parameter and removed instruction (version 3; version 2 had no removed instructions). Bytes of another version, or damaged bytes, are refused.

**Coverage.** Text and bytes cover the types without declarations: `void`, `bool`, the numbers, `bigint`,
`variant`, `str`, and pointers, arrays, spans, memories and optionals of those. Declared, tagged and
qualified types, and `IrHostOp.Open` (whose result is a class of the library), arrive with the conversions
of [#2208](https://github.com/Hawkynt/Polypiler/issues/2208), which bring the module's declarations.

**From the tree.** `TreeToDir.Convert(module, function, diagnostics)` builds DIR by SSA construction
(Braun et al., CC 2013): structured statements become blocks and terminators; a local the function changes
becomes SSA values, with a block parameter where definitions meet and trivial parameters removed. A local
whose address is taken stays memory: a region of one element (`arrayof`), read and written by element, its
address `pin` of the region. Every instruction keeps the origins of its expression, or of its statement.
`TreeToDir.Convert(module, diagnostics)` converts a module, leaving out a function whose calls reach one
that stays a tree. A function with a construct DIR has no operation for (a lambda, `try`, `throw`, a
reference, a global, a string, an object, a collection, a sequence, `await`, a pin or a `stackalloc` into a
pointer, whose region lasts until the end of a block) stays a tree with `PLY4107` ("'<function>' stays a
tree: <construct> has no DIR form yet"); it is never converted in part. The signature of an abstract method
has no code and is left out of a module without a diagnostic. A step of a narrow integer is one in `i32`,
narrowed back by wrapping or trapping, as the tree computes it. Of the 1 829 functions of the C# files of
`tests/fixtures/prototype`, 1 396 (76.3 %) convert.

**Running DIR.** `DirInterpreter.Run(module, function, arguments, options)` runs a function of a
`DirModule`, a named set of functions that calls resolve against. It has no arithmetic of its own: each
instruction is evaluated as the tree node of the same name over its arguments by
`IrInterpreter.Semantics`, so every operator, trap and host effect is the tree interpreter's. The DIR
interpreter adds block parameters, terminators and a step budget: each instruction and each terminator is
one step, and a run that needs more than `DirInterpreterOptions.MaxSteps` is refused with `PLY4105` ("DIR
interpreter step budget of <n> exhausted in '<function>'"). A `trap` terminator raises
`IrTrap.InvalidOperation`. An indirect jump is refused: a machine address means something only at the
machine level. Values cross the boundary as they cross `IrInterpreter.Call`. The fixtures of
`tests/fixtures/dataflow` each have a C# tree equivalent beside them, and every function agrees with
`IrInterpreter` on it.

**Back to the tree.** `DirToTree.Structure(function, diagnostics)` structures a DIR function into the tree
that every backend prints, by the dominator-tree algorithm of Ramsey ("Beyond Relooper", ICFP 2022). A
loop header heads `while (true)`; a block that merge blocks follow is `do { … } while (false)`, the merge
blocks after it, latest outermost; an edge back to a header is `continue`, an edge to a merge block is
`break`, and an exit past an inner loop or switch sets an exit local and is taken again after it. A
`switch` with one case is an `if`. Block parameters become locals, which every edge assigns in parallel:
copies are ordered so that none reads a local already overwritten, and a cycle goes through one
temporary. A value read once, by what is evaluated right after it, is written where it is read; every other
value is a local assigned once, constants stay inline, and origins carry over. A section of a switch that
ends the block before a merge block reaches it by its end, without an exit. Regions of one element come back
as what they were made for: one only read is its value, one also written or pinned is a local whose
address is taken. Given the constants of the module, a table the entry block makes of the values of one of
them and only reads is read as that constant again. An
irreducible graph, a structured form larger than 64 units (tree nodes) per instruction plus 10 000, or
constructs nested deeper than 256, give the whole function as one dispatch loop, `while (true) switch
(label)` with one section per block, reported as `PLY4103` (info); only a section's return or trap leaves
it, and nothing follows it. The irreducible fixtures are in `tests/fixtures/dataflow/irreducible/`.

The Batch frontend is the first import that structures through `DirToTree` (#2226): its label graph goes in
as DIR, one block per run of statements that only follow each other, a `GOTO` a jump, an `IF … GOTO` a
branch, `EXIT /B` a return. DIR has no strings, so a block carries what its statements do as a call of a
name of its own, and the tree that comes back gets the statements, the condition and the status in their
places; `CALL :label` stays the frame expansion it was.

**The round trip.** The test tier `DataFlowRoundTrip` (#2210) converts every function of the C# prototype
fixtures into DIR and structures it back, with the original tree as the oracle: every generated call of a
function of scalars at its boundary values, and every call list of a fixture, has the original's result,
trap and output in `IrInterpreter`; every backend in every profile takes each module round-tripped that it
takes as written; the C# build of each, in every C# profile, computes what the C# compiler's build of the
original does; and a second round trip writes the same IR text.

**Analyses.** `Polypiler.Core.DataFlow.Analysis` (#2211) holds the analyses every SSA pass needs, as keys of
the analysis manager (`DirAnalyses`): a pass asks a `SubjectAnalysisManager<DirFunction>` for them and
declares what it preserved, as for the tree. `DataFlow` references `Polypiler.Core.Analysis` for this, a
same-layer exception of the module rules.

- `DominatorTree`: Cooper, Harvey and Kennedy's iterative algorithm over the reverse postorder, with
  dominance frontiers. A block the entry does not reach has no dominator and dominates nothing.
- `PostDominatorTree`, converted from PB-Compiler's `IrPostDominators`: dominance on the reversed graph from
  a virtual exit. The exits (a return, a trap, an indirect jump whose targets are unknown) and every block
  that reaches no exit hang from it, so a path into an endless region is never the one future of a branch.
- `LoopInfo`, converted from PB-Compiler's `IrLoopAnalysis`: a natural loop per header that a back edge
  reaches, with its latches, entering, exiting and exit blocks, nested by containment. With the back edges
  removed, each remaining cycle (a strongly connected component of more than one block) is an irreducible
  region: marked, never a loop.
- `Liveness`: the parameters and instruction results live into and out of each block. A block's parameters
  are live into it when read; its predecessors pass them as edge arguments instead.

The dominator trees and the loops read only the edges, so `PreserveCfg` keeps them; liveness reads the
instructions. 500 random graphs of up to 8 blocks (seed 2162) agree with a brute-force search on every
immediate dominator and on post-dominance.

**Verifier.** `DirVerifier.Verify(function, context)` (`Polypiler.Core.DataFlow.Verification`, #130) checks a
DIR function and collects every violation as a diagnostic naming the function and the block, and the
instruction where there is one; it never throws on bad DIR.

- Types (`PLY4100`): an instruction is typed by the rules the tree verifier applies to the tree node of
  the same name over its argument types (ADR 0015 §2). An operator's operands must have the type its name
  carries, and the result must be the type the node computes. A branch takes a `bool`, a switch an
  integer, and a return the function's type.
- Dominance (`PLY4101`): a parameter is defined at the start of its block and an instruction at its
  position. Constants are exempt. A block the entry does not reach is legal and checked for everything
  but dominance.
- Edges (`PLY4102`): as many arguments as the target has parameters, each of exactly the parameter's type.
- Structure (`PLY4104`): a terminator in every block, no edge into the entry, entry parameters equal to the
  signature the context gives, and distinct switch labels.
- Calls (`PLY4108`): arity and argument types against the callee's signature, when the context
  (`DirModuleContext`, of a DIR or a tree module) knows the callee.

The arena makes the remaining invariants unrepresentable: one terminator slot per block, no edge to a
block the function lacks, and every read resolving the aliases of `ReplaceUses`. Operation families add
rules through `DirVerifierRuleRegistry`. A rule registered there runs on every instruction; a resolver
names the rule for an operation. Every fixture under `tests/fixtures/dataflow/verifier` has an LLVM IR
twin, with phis for the block parameters. `opt -passes=verify` accepts exactly the fixtures the verifier
accepts, and `print<domtree>` prints the same dominator trees.

**In the pipeline.** The `DataFlow` stage of the optimizer (#2212, [pipeline](PIPELINE.md)) converts a function
to DIR only when an enabled `IDirPass` wants it, runs the passes that want it, verifies the DIR a pass
changed, and structures the function back only when a pass changed it; every other function keeps its tree
exactly. `DirFunction.RemoveInstruction` detaches an instruction a pass no longer needs. Its first pass is
[O0603](../optimizations/O0603-dead-block-parameter-removal.md), removal of dead block parameters.

## Core data model

- **Values and control:** typed expressions over named locals in structured statements (blocks, `if`, loops, `switch`, `break`/`continue`, `return`), explicit source locations. On `main` the tree is the only stored form of the semantic IR; an analysis may derive an SSA view and map its results back to tree nodes. A persistent data-flow form beside it, [DIR](#dir), exists as a data structure with text and bytes, which `TreeToDir` and `DirToTree` convert to and from; the `DataFlow` stage of the optimizer uses it for the functions a DIR pass wants (see [IR levels](#ir-levels)).
- **Semantic types:** sized integers, arbitrary precision when required, floats with format and rounding, fixed point, encoded values, structures, variants, closed tagged unions ([unions](../reference/unions.md)), functions, ownership and dynamic shapes.
- **Memory:** allocations, address spaces, provenance, alias classes, byte/bit offsets, alignment, lifetime and storage identity.
- **Effects:** per-function summaries (`IrEffects`) of writes/reads, potential faults, exceptions, synchronization, device I/O, external calls, stack/register/flag state and dynamic control flow.
- **Iteration:** induction variables, access functions, strides, reductions, dependences, mutation and evaluation order.
- **Object/runtime:** classes, interface dispatch, generic instantiations, type identity, [cleanup, continuations and error-handler regions](LANGUAGE-LOWERING.md).
- **Machine:** explicit registers/flags and instruction effects for binary lifting/inline ASM; uninterpreted operations only with conservative effect summaries. These live on a level of their own, [MachineIR](MACHINE-IR.md), which is raised to and lowered from this IR.
- **Provenance:** source instruction range, import module, optimization provenance and licensing identity.

## Do not conflate widths

Each value can have four independently tracked representations:

| Width | Meaning |
|---|---|
| Semantic | Value-domain requirements and signedness/overflow behavior |
| Execution | Chosen physical register or temporary width |
| Storage | Serialized/in-memory field width, stride and alignment |
| Public ABI | Externally observable width and calling convention |

A semantic 96-bit value whose range is proven to fit eight bits might execute using an 8-bit register, but an exposed foreign 96-bit record still requires its original bytes and alignment at the boundary. Narrowest execution is not automatically fastest; speed, code size, conversions and register pressure all influence selection.

```mermaid
flowchart TB
  Value["One semantic value"] --> Semantic["Semantic width<br/>domain and overflow rules"]
  Value --> Execution["Execution width<br/>registers and temporaries"]
  Value --> Storage["Storage width<br/>bytes, stride and alignment"]
  Value --> ABI["Public ABI<br/>call and layout contract"]
  Facts["Proven range and cost facts"] --> Execution
  Foreign["Observable foreign contract"] --> Storage
  Foreign --> ABI
```

## The semantic type registry

`Polypiler.Core.Types` holds the port `ITypeRegistry` of PRD §5.3 (#133). A type's identity is its canonical spelling, a `TypeId` such as `u32`, compared ordinally. No CLR type and no size is an identity. Its `TypeDescriptor` records:

- the family;
- the storage bits and their alignment;
- whether the byte order depends on the target;
- what operations may do with it (`Arithmetic`, `StorageOnly`, `Opaque`);
- the family's parameters, such as `signed` for an integer.

`TypeRegistry.CreateDefault()` contains:

- **Built-in types:** the six rows of `spec/types/builtin.yaml` (`void`, `bool`, `iptr`, `uptr`, `exception` and `scope`). [`type.schema.json`](../../spec/types/type.schema.json) describes the file.
- **The integer family:** `IntegerFamily` resolves `u<N>` and `i<N>` for every width from 1 to 65,536. It makes a descriptor only when a spelling is asked for. The storage is the width. The alignment is the next power of two of the width, at least 8 bits and at most 64; the layouts of wider integers wait for #895.
- **The string family:** `StringFamily` resolves `string<enc>` and `string<enc,unvalidated>` for the encodings `ascii`, `latin1`, `utf8` and `utf16le` (#379). `StringDescriptor` reads a spelling back. A string has no fixed storage; its alignment is that of a code unit. See [encoded strings](../reference/encoded-strings.md).
- **Aliases:** the names in `spec/types/aliases.yaml`, grouped by namespace. Examples are `csharp:uint`, `c:uint32_t`, `pb:DWORD` and `bitbench:dword`, which all name `u32`. `csharp:string` names `string<utf16le,unvalidated>`, and `rust:str` and `python:str` name `string<utf8>`.

Lookups are exact:

- `U32` and ` u32` name no type.
- An alias names an existing type and never creates one.
- A name looked up without a namespace resolves only when every namespace that has it agrees on the type. Otherwise the lookup fails with `PLY0204`. For example, `byte` is `u8` in C# but `i8` in Java.

A conversion exists only where a `ConversionContract` was registered for that pair. Equal storage sizes never make one. Each contract records:

- the source and target types;
- how exact it is (`Exact`, `Rounded`, `Lossy`, `Partial`);
- the operation that performs it.

The registry carries no layers per type. The IR keeps a value's representation and the type a program observes as one `IrType` with a logical tag ([ADR 0011](../adr/0011-logical-type-tags.md)): `i64'Currency` is stored and computed as an `i64` and stays a `Currency` where it is printed, converted or boxed into a variant. C#'s `char` is `u16'Char`: arithmetic computes on the `u16`, and the string operations take a character, or an array of them, as the code units they are; any other tag is no code unit.

The registry refuses a request by throwing a `TypeRegistryException`, whose diagnostic gives the reason:

| Code | When |
|---|---|
| `PLY0200` | the type is unknown |
| `PLY0201` | the type or alias is already registered |
| `PLY0202` | the descriptor, alias or contract is invalid |
| `PLY0203` | no conversion is defined for the pair |
| `PLY0204` | the alias is ambiguous without a namespace |
| `PLY0206` | an `f80` constant is an unsupported x87 encoding |
| `PLY0208` | a `vaxf` constant is the VAX reserved operand |
| `PLY0211` | a `netdec` constant has a scale above 28 or a reserved flag bit set |
| `PLY0214` | a `posit<n,es>` has n outside 2..64 or es above 4 |
| `PLY0215` | an `mxfp4<N>` block is used outside `MxDecode`/`MxEncode`, or its count is outside 1..65536 |

`spec/types/families.yaml` lists every family of types and the issue that delivers it. Once a family's issue is closed and its entry is marked `available`, its spellings must resolve. The "Integer Types" table of BitBench's pinned ReadMe is the oracle for the names. Every row of an available family resolves under its own name and under each language name the table lists.

`f80` is the x87 double-extended format: sign, 15-bit exponent in excess 16383 and a 64-bit significand with an explicit integer bit, stored in 10 bytes little-endian and written as 20 hex digits, so 1.0 is `0x3FFF8000000000000000` (`pb:EXT`, `pascal:Extended`, `c:x87-long-double`). Every float operation and conversion rounds once to 64 significand bits in any of the five modes, and every normal result has its integer bit set; an invalid operation gives the real indefinite `0xFFFFC000000000000000`. A pseudo-denormal (exponent 0, integer bit 1) is accepted and normalized. An unnormal, a pseudo-NaN or a pseudo-infinity (integer bit 0 under a non-zero exponent) is no value: as a constant it is `PLY0206`, as an operand it traps `InvalidOperation`. Padding to 12 or 16 bytes belongs to the ABI, not the type.

The legacy floats `ibm32` (IBM System/360 hexadecimal, excess-64 radix-16 exponent, 24-bit fraction without a hidden bit) and `vaxf` (VAX F_floating in PDP-11 word order, held as the 32-bit integer whose little-endian bytes are the stored bytes, so 1.0 is `0x00004080`) are storage-only: `FloatConvert` to and from `f32` and `f64`, `FloatBits` and `BitsToFloat`; arithmetic on them is `PLY0203`. Decoding into `f64` is exact, unnormalized IBM encodings included. Encoding normalizes, rounds once in the stated mode and renormalizes on carry. Neither format has -0, NaN or infinity: a value without an image traps with `[trap <label>]`, becomes the largest finite value of its sign with `[clamp]` or `[sat]`, and traps `Overflow` when no policy is written (a NaN traps `InvalidOperation` under `clamp`). A magnitude below the smallest normalized one becomes zero with the underflow flag. A `vaxf` operand with exponent 0 and sign 1 traps `InvalidOperation`; as a constant it is `PLY0208`.

`netdec` is the 96-bit scaled decimal of .NET (`csharp:decimal`, `vb:Decimal`), never folded into an IEEE decimal: a coefficient below 2^96, a sign and a scale 0..28, stored as the flags word over the `hi`, `mid` and `lo` words. `FAdd`, `FSub`, `FMul`, `FDiv`, `FRem`, `FNeg` and `FCmp` compute what `System.Decimal` computes: trailing zeros are kept (1.10 + 1.90 = 3.00), a result that does not fit is rounded half to even to the largest scale it fits at, an integer part beyond 96 bits traps `Overflow` and a division by zero traps `DivideByZero`. `FloatConvert` from `f32` and `f64` keeps the runtime's 7 and 15 significant digits; integers convert in exactly and out truncating with `[rtz, trap Overflow]`. A constant with a scale above 28 or a reserved flag bit is `PLY0211`.
The posits `posit8` (es 0), `posit16` (es 1) and `posit32` (es 2), and `posit<n,es>` for n 2..64 and es 0..4, are tapered floats: a sign, a regime run, es exponent bits and a fraction with a hidden 1, negatives the two's complement of their magnitude. There is one zero and one NaR (1 followed by zeros), which NaN and both infinities become and which a division by zero gives. Arithmetic rounds the exact result once to the nearest pattern, ties to the even pattern, whatever the rounding mode, and saturates: no finite non-zero result becomes 0 or NaR, so overflow gives maxpos and underflow minpos of its sign. `FCmp` orders the patterns as signed integers, NaR below every value. `FloatConvert` from `posit8` and `posit16` to `f32` and from all three to `f64` is exact. `posit<n,es>` with n outside 2..64 or es above 4 is `PLY0214`.
The reduced-precision floats are one parametric codec, `SmallFloatFormat`: `e4m3` (OCP FP8, 1/4/3, bias 7, NaN only at S.1111.111, no infinity), `e2m1` (OCP FP4, 1/2/1, bias 1, neither NaN nor infinity), `e8m0` (an unsigned exponent, 2^(e-127), 0xFF NaN), `bf16` (the top half of `f32`), and the FrameworkExtensions layouts `bf8` and `quarter` (1/5/2), `bf32` (1/11/20), `bf64` (1/15/48) and `tf32` (1/8/10 in the top 19 bits of 32). All are storage-only but `bf16`, which computes under IEEE rules at 8 bits of precision. `FloatConvert` to and from `f32` and `f64` rounds once in the stated mode; above the largest finite value the range policy decides: `[sat]` gives the largest finite value, `[ieee]` gives ±∞ where the format has it, else NaN where it has one, else the largest finite value. The policy is never implicit: a `FloatConvert` or `IntToFloat` into one of these formats without `sat`, `ieee`, `clamp` or `trap` is `PLY0141`. A NaN into `e2m1` traps `InvalidOperation`; zero and negative values into `e8m0` give its NaN. An `mxfp4<N>` block is `N` `e2m1` elements under one `e8m0` scale: `MxDecode.mxfp4<N>` takes the scale and the elements and gives `N` `f32` values element × scale, `MxEncode.mxfp4<N>[mode]` takes `N` values and gives the scale 2^(⌊log₂ amax⌋ − 2) and the elements rounded in the mode and saturated; any other operation on a block is `PLY0215`.

## Abstract interpretation

Analyses should expose facts **at a program point**, not just an unqualified global range:

- intervals, signed and unsigned bounds, known zero/one bits, demanded bits;
- congruences, alignment, affine/index relations and induction bounds;
- float classes, possible NaNs, signed zeros, precision and rounding constraints;
- reference shape, class identity, nullness, escape, ownership and aliases;
- memory effects and summaries across procedures, external calls and ASM.

A pure function does not invalidate unrelated memory facts. A write invalidates facts about possibly overlapping memory; unresolved external code invalidates the appropriate conservative region(s). A stack address is not assumed to be a normal local variable without provenance.

Use fixpoints with widening/narrowing and deterministic budgets where required. After any pass changes the CFG, effects or representation, invalidate or recompute affected facts.

### The fact facade (what exists)

`Polypiler.Core.Analysis` holds the one place a pass asks for facts (#88). The IR is a structured tree,
so a **program point** is `ProgramPoint(block, index)`: the point before statement `index` of a block
node, or its end when the index is the number of statements; the edge into a branch of an `IrIf` is the
entry of that branch. Points compare by the identity of the block node, not by record equality.

- `ValueFacts` answers `Get<TFact>(value, point)` for any registered domain. A domain without a provider,
  a provider that gives up (`FactUnavailableException`) and a provider out of its budget (PLY0301, once
  per domain) all answer the domain's `Unknown`; only `Require` insists (PLY0300). `Decide` asks every
  provider that decides comparisons and reports two that contradict each other (PLY0302). `Describe`
  lists one line per domain in the order of the domain names. A value may only be asked about where every
  variable it reads is defined; elsewhere the query is an `ArgumentException`.
- A fact type names its domain (`IFact<TSelf>.Domain`); a domain (`IFactDomain<TFact>`) is a lattice with
  `Unknown` on top, `Unreachable` at the bottom, join, meet, widening and `Contains` for an observed value.
- `TreeDataflow<TFact>` walks the tree forward: joins after branches, iterates loops to a fixpoint and
  widens after three passes, records the state at every point. A variable a lambda captures, whose
  address is taken or to which a reference is bound (`IrReferences.Bound`) is always `Unknown`; a write
  inside an expression forgets the variable; catch and finally blocks start from the state before the
  `try` with what it may write forgotten.
- `ConstantAnalysis` is the first provider: integer and truth constants, folded by the interpreter
  itself, refined on the edges of `==`, `!=`, truth variables, `!`, `&&` and `||`.
- `RangeAnalysis` is a minimal interval provider (`ValueRange`, mathematical integers, so a `u64` fits):
  exact constants, sums, differences and products while they stay within the type, masks with a
  non-negative operand, remainders and divisions by a positive divisor, and the edges of `<`, `<=`, `>`,
  `>=` and `==`. The full range analysis (#94) is to replace it.
- `ProvenanceAnalysis` (#93) gives every bounded pointer its allocation sites - a `stackalloc`, a pin, the
  address of a local; at most four, more is `Unknown` - its byte offset as a `ValueRange` and whether it may
  be null. Pointer arithmetic adds the range of its count times the element size, read from the range
  analysis at the same point; an offset that may leave 64 bits is `Unknown`, the sites stay. `IsInBounds`
  answers `True` only for a never-null pointer whose every site has a known size that holds the access,
  `False` when every possible pointer leaves its region. A pointer bumped in a loop keeps its site but
  loses its offset to widening: narrowing by the loop's trip count is not done yet. The IR stores no
  pointer to memory and has no integer-to-pointer conversion, so those sources of the issue do not arise.
- `FloatDomainAnalysis` (`Polypiler.Core.Analysis.FloatDomain`, #347) knows, for every `f32` and `f64`
  variable, the IEEE 754 classes it may be in (NaN, the infinities, normal, subnormal and zero of each
  sign), an interval of its numbers and whether they are integers (`FloatFact(Classes, Min, Max,
  Integral)`), on every execution reaching a point. Every bound is rounded outward in the format of the
  operation, with the exact sign of the rounding error where it is known. Constants are exact; `+`, `-`,
  `*`, `/`, `%`, negation, `Abs`, `CopySign`, `Sqrt`, `FusedMultiplyAdd`, `Min`, `Max`, `MinNumber`,
  `MaxNumber`, the roundings and the conversions between the formats move the facts; an integer converted to
  a float has the range the range analysis knows at the point; the exponentials, `Cosh`, `Hypot` and `Acos`
  are never negative; the other transcendentals are `Unknown`. Branches and loop heads join, loops widen.
  The true edge of an ordered comparison makes both sides numbers and narrows a variable against the other
  side; the false edge narrows only sides that cannot be NaN; class tests narrow the classes on both edges.
  Ordered comparisons, `!=` and class tests are decided where the facts settle them; `IsNegative` of a
  possible NaN is never decided, its sign bit is not known. `ValueFacts.FloatAt` asks through the facade,
  `FloatDomainAnalysis.Key` through the analysis manager. An observed `f32` or `f64` value is an `IrConst`
  of its bits, so `FactChecker` checks these facts too. The tests hold the class tables against every pair
  of an 8-bit minifloat, the transfer functions against sampled numbers of both formats, and the facts
  against seeded random functions (seed 316) in the interpreter; they port the cases of PB-Compiler's
  `FpDomainSpecializationTests`.
- `KnownBitsAnalysis` (`Polypiler.Core.Analysis.KnownBits`, #89) knows, for every integer and truth
  variable, the bits that are 0 and the bits that are 1 on every execution reaching a point
  (`KnownBits(Width, Zeros, Ones)`, the bits of a signed value those of its two's complement, a truth value
  one bit). Constants know every bit; `&`, `|`, `^`, `~`, shifts by a constant (the count masked as the
  IR masks it, an arithmetic shift copying a known sign bit), conversions (truncation, zero or sign
  extension by the source's signedness), rotations by a constant, `BitReverse` and `ByteSwap` move the
  masks; a shift by an unknown count keeps only the low or high zeros every count keeps; a sum or
  difference knows a bit where the operand bits and every possible carry are known (the tnum operations
  of Vishwanathan et al., CGO 2022); a product keeps the sum of the operands' low zeros; a bit count
  leaves the bits above its largest value 0. Branches join to the bits both sides agree on. The edge of
  `v == c` gives `v` the bits of `c`, that of `(v & m) == c` the bits of `c` under the bits known 1 in
  `m`; an equality a known bit contradicts is decided, and so is an unsigned ordering the smallest and
  largest values the bits allow settle. `ValueFacts.KnownBitsAt` asks through the facade and
  `KnownBitsAnalysis.Key` through the analysis manager. The tests hold every transfer function against
  every member of every pair of abstract operands at width 4, and the facts against 10 000 seeded random
  functions (seed 303) in the interpreter.
- `CongruenceAnalysis` (`Polypiler.Core.Analysis.Congruence`, #84) knows, for every integer variable, a
  modulus and a residue: `Congruence(Modulus, Residue)` says the value, read as unsigned, satisfies
  `v ≡ Residue (mod Modulus)`; modulus 1 is `Unknown`, 0 a constant. Join is the smallest coset holding
  both (`gcd(m1, m2, |r1 − r2|)`), meet the Chinese remainder theorem, so a loop head settles without
  widening. Sums, differences and products follow Granger (1989), a shift left by a constant is a product
  with `2^k`, a mask with `k` low zero bits gives `(2^k, 0)`, an unsigned remainder by a divisor of the
  modulus a constant, a truncation keeps `gcd(m, 2^n)`. An operation the range analysis does not prove free
  of wrapping in the unsigned view - a checked unsigned one never wraps - keeps only `gcd(m, 2^w)`: a
  congruence modulo a power of two survives wrapping, any other does not. The edges of `v % c == k`
  (unsigned) and `(v & (2^j − 1)) == k` meet `v` with `(c, k)` and `(2^j, k)`; an equality whose residues
  modulo the gcd of the moduli differ is decided `False`. Signed division and remainder are not modelled.
  `ValueFacts.CongruenceAt` asks through the facade and `CongruenceAnalysis.Key` through the analysis
  manager. The tests hold every transfer function against every member of every pair of facts with a
  modulus of at most 12 at width 6, the lattice laws on those facts, and the facts against 10 000 seeded
  random functions (seed 304) in the interpreter.
- `ScalarEvolution` (`Polypiler.Core.Analysis.Scev`, #350) describes the loops of a function: an
  induction variable is one a loop writes exactly once, by `v = v ± s` or `v++` with an invariant `s`,
  directly in its body before any `continue`, or in an `IrFor`'s step. Read where a pass starts, it is an
  `Evolution.AddRec(start, step)`; sums, differences, negations, products with an invariant and constant
  left shifts of such values, single definitions in the body (`At` reads them at a point after the steps
  that ran) and truncations stay recurrences, an extension only with its no-wrap flag. `TripCountOf`
  gives `Exact`, `Symbolic(value, offset)`, `Max` or `Unknown` for a `while` or `for` test comparing a
  recurrence with an invariant, or a conjunction of such tests, from the constant and range facts at the
  point before the loop: a count only where no value the test reads can wrap first, an `!=` test only when
  the step divides the distance, a bound when the body can also `break`, `return` or `throw`. The no-wrap
  flags come from such a count or from a checked step - never from the source language. A `do`-`while`
  has recurrences but no count. `ValueFacts.EvolutionOf` and `TripCountOf` ask through the facade. The
  tests hold the analysis against the iteration traces of 2 000 seeded loops (seed 315) in the
  interpreter, and the PB-Compiler cases it is converted from.
- `RelationalAnalysis` (`Polypiler.Core.Analysis.Relational`, #349) knows, at a point, difference bounds
  `x - y <= c` between two values in a signed or an unsigned view (`DifferenceBound(X, Y, C, View)`). A
  value is a local, a local plus or minus a constant when the operation is checked or the range analysis
  proves it does not wrap, a conversion that keeps the order of the view, or else the whole pure expression
  as one opaque value. Bounds come from the conditions that guard a point - the branch of an `if`, the body
  of a loop, an `if` whose other branch cannot fall through, the exit of a loop without `break` - and from
  definitions `v = w + c`; an assignment to a local drops every bound that mentions it. A `ConstraintClosure`
  closes the bounds through at most two intermediate values, keeping at most 16 per value. A comparison its
  bounds settle is decided, a contradictory set of bounds makes the point unreachable. `RelationalFact` is the
  domain (join keeps the bounds both sides have at the looser constant, meet all at the tighter).
  `ValueFacts.RelationalAt`, `MaxDifference` and `Relation` ask through the facade, `RelationalAnalysis.Key`
  through the analysis manager. The tests hold every bound and every decided comparison against 5 000
  seeded random functions (seed 314) in the interpreter, and against every 12-bit input of 40 of them.
- `DynamicFacts` (`Polypiler.Core.Analysis.Dynamic`, #1581) is the domain of what a dynamic place may
  hold ([ADR 0300](../adr/0300-static-types-first.md) decision 2): a `DynamicType` - `Nothing`, `Exact`
  (one IR type, with the language's kind where two kinds share one IR type and no logical type tells
  them apart; Visual Basic's `Currency` is the `i64'Currency` itself, which joins no `i64`), `Nominal`, `Shape`, `Optional` (the language's missing values `Null`, `Undefined`, `Empty`),
  `Union` (2 to 4 members) or `Variant` - with a `Certainty` from `Dynamic` to `Proven`. Elements are
  canonical: an optional is outermost, so a union's members are exact, nominal or shapes. Joins go up:
  two exact types join where the language's `IJoinPolicy` cannot tell them apart, two shapes of the same
  field names field by field, everything else to a union, a fifth member to `Variant`; a join takes the
  weaker certainty. The widening turns shapes nested deeper than four into `Variant`. `DynamicState`
  carries the facts of the places at a point and joins them place by place. The tests check the lattice
  laws - commutative, associative, idempotent joins, bounds, monotone widening - over every pair and
  triple of 40 generated elements under two policies.
- `DemandedBitsAnalysis` (`Polypiler.Core.Analysis.Demanded`, #85) knows, for every integer and truth
  variable, the bits some user may observe (`DemandedBits(Width, Mask)`, the same at every point): a
  backward fixpoint unites over the users what each needs given its own demanded bits. A mask by a constant
  passes the bits under (`&`) or outside (`|`) the constant, `^` and `~` pass them on, a shift by a constant
  moves them (an arithmetic right shift adds the sign bit when a shifted-in bit is demanded), a sum,
  difference, product or negation demands every bit up to the highest demanded one, a truncation the low
  bits, an extension the source bits (a sign extension the sign bit when a higher bit is demanded), a
  conditional its branches as itself and its whole condition. A shift by an unknown count demands the low
  bits up to the highest demanded one (left) or every bit (right) of its value and the low `log2(w)` bits
  of its count, the bits the IR reads. Comparisons, division, remainder, intrinsics,
  stores, arguments, returns, conditions and every operand of an effect demand all bits, and so does a
  variable whose address is taken. A variable nobody reads demands nothing. `ValueFacts.DemandedBitsOf`
  asks through the facade, `DemandedBitsAnalysis.Key` through the analysis manager. The tests flip the bits
  a variable does not demand at each of its definitions in 2 000 seeded random functions (seed 306) and
  compare every run with the unflipped one, and port the cases of PB-Compiler's `DemandedBitsTests`.
- `FactChecker` holds every answered query against runs of the interpreter, which reports each point it
  reaches to an `IIrObserver`; a value a run observes outside its fact is PLY0302. The tests check the
  constant domain on 10 000 seeded random functions (`RandomIr`, seed 300) and on loops, switches and
  exception handlers of real C#.
- `AnalysisManager` (`Polypiler.Core.Analysis.Manager`, #90) owns the analyses of one function, converted
  from PB-Compiler's manager. An `AnalysisKey<TResult>` names an analysis and the analyses it is declared
  to depend on; `Get` computes those first, then the analysis, and caches the result, and any analysis a
  computation asks for becomes a dependency too. A cycle of declared dependencies, or of computations
  asking for each other, is PLY0303 with its path (`A -> B -> A`); a computation that throws leaves
  nothing cached. The IR is immutable, so a pass that changes a function hands the manager the new one
  with `Edit` and then says what survived:
  - `Invalidate(PreservedAnalyses)` drops every result the set does not keep (`All`, `None`,
    `Preserve(key)`, `PreserveCfg()` for the keys marked `Cfg`) and, transitively, every result that
    depends on a dropped one.
  - `Facts` is a `ValueFacts` whose providers are analyses of the manager (`Provide`); each answer is
    cached per domain, value and point. `InvalidateValue(local)` drops the facts that may rest on a
    variable, `InvalidateRegion(region)` those that read memory a store may have changed - decided by an
    `IAliasOracle` if one is set, otherwise every fact that reads memory - and keeps the facts of pure
    arithmetic. A fact rests on the variables its value reads, on every variable written from those,
    transitively, and on every variable a statement that holds blocks reads (a branch, a loop, a switch):
    changing a variable a condition reads drops every fact, which is sound and blunt. `Edit` drops the
    facts at points of blocks the new function no longer holds.
  - A result read between `Edit` and the invalidation that acknowledges it is a stale read, PLY0304
    when `CheckStaleReads` is on, as it is by default in a debug build.

  `ModuleAnalysisManager` caches module analyses (`ModuleAnalysisKey<TResult>`) the same way and keeps the
  manager of each function; its `Edit` and `Invalidate` reach them all. `FixedPointScheduler` iterates
  analyses under an `AnalysisBudget` (16 sweeps per analysis, 4 rounds across analyses, widening after 3
  sweeps): `Solve` sweeps the blocks of a function in the order of `FunctionLayout.Blocks` - the body
  first, each block before the blocks it holds - until a sweep changes nothing, and `SolveTogether` runs
  mutually dependent analyses in name order. A budget that runs out makes the affected facts `Unknown`,
  never an intermediate state, with PLY0301 once per function and analysis. The tests compare the facts
  the manager keeps across 1 000 seeded edit sequences (seed 301) with a fresh analysis, and run the
  interpreter against the facts it answers.

## Numeric, encoded and collection operations

IR semantics should distinguish:

- integer add/sub/mul with **checked**, wrapping and saturating variants;
- signed division modes, carry/borrow, high/wide multiply, bit-count and bit-field operations;
- floating-point format, exceptional values, fused versus non-fused operations, rounding and domain;
- reversible **Encode/Decode** versus numerical **Convert/Quantize** versus bitwise **Reinterpret**;
- arrays/views/iterators/tensors, including laziness, mutation, exceptions and iteration order;
- bit routing/permutations and Boolean transforms (not every routing is invertible);
- strings with an explicit encoding and indexing unit, `string<enc>` (#379, [encoded strings](../reference/encoded-strings.md)), next to the UTF-16 `str` of the prototype.

Canonical intrinsic names permit recognition and late target-specific decomposition. They are not permission to ignore runtime semantics.

## Representative memory/effect nodes

| Conceptual node | Semantics |
|---|---|
| Load/Store | Typed access to an allocation and offset; may trap or be volatile |
| Region/AddressSpace | RAM, device, executable, stack, foreign, near/far, banked |
| ExternalCall | Symbol + ABI + unknown or declared effects |
| `IrWriteLine` | Ordered standard output of one typed string |
| `IrHost` | The process and its files ([ADR 0010](../adr/0010-ir-host-layer.md)): arguments, a write to standard output or error, the exit status, an environment variable, the platform; the open, read, line read, write and close of a text or binary file, and the test and removal of a path |
| MachineInstruction | Decoded register/flag/memory effects |
| OpaqueInstruction | Preserved bytes/text plus worst-case effects and target requirement |
| AbiMaterialize | Create exact external layout at a boundary |
| ResourceScope | Deterministic cleanup across all relevant exits |
| Suspend/Resume | Coroutine or async continuation state |

Bind an interpreter output sink with `IrInterpreter.Instantiate(module, sink)`. The sink receives
one text record per write, with an empty record for a null string. The target runtime determines the
line ending and encoding. Initializers and nested calls use the same instance sink. Earlier records
remain available if a later operation traps. The C# backend emits the string overload of
`System.Console.WriteLine` in every profile, so the host console controls line endings and encoding.

The host operations run against an `IIrHost` the caller gives `IrInterpreter.InstantiateHosted`; the
tests give a `FixedHost` of fixed arguments, environment and platform that records both streams. A
line `IrWriteLine` writes then goes to the host's standard output with `\n`. `HostExit` throws
`IrExitException`, which no catch of the program stops and after which no finally block runs, as none
runs after `Environment.Exit` or `process.exit`. Without a host, a host operation fails with
`IrInterpreter.NoHost`. A backend whose profile has no process refuses each operation once; the C#
backend has the row `host process` in every profile, JavaScript only on the `node` host, and every
other backend none yet.

The files (#1760) follow Python's `open()`. `HostOpen` carries an `IrFileOpen`: the mode (read,
write, append, exclusive creation) and, for a text file, the encoding (`utf-8`, `utf-8-sig`,
`latin-1`, `ascii`, `utf-16`, each strict) and the newline handling (`universal`, `untranslated`,
`lf`, `crlf`, `cr`), which every frontend passes explicitly; the default is UTF-8, never the
locale's. It gives a `TextFile` or a `BinaryFile`, two opaque classes of the library, so the verifier
refuses a text write of bytes, a binary write of a string, and an encoding or newline handling given
to a binary file. `HostRead` and `HostReadLine` give a string or a `u8[]` by the file's type, empty
at the end; a line keeps its terminator. A host reports a failure as an `IrIoException`, which the
interpreter raises as an `IoError` of its kind and path ([exceptions](../reference/exceptions.md));
a read or write of a closed file traps `FileClosed`, one its mode does not allow
`UnsupportedOperation`. The host opens, reads and writes bytes (`IIrHostFile`); the interpreter
decodes, encodes and translates the text (`IrFileText`), so every host reads the same text. A
`FixedHost` holds its files in memory: the directory `.`, the directories added to it, and paths
that may be denied. `/` and the folders above its working directory exist and list the way to it, but
nothing can be made directly in them, as for a Linux user without rights there (#3801). `tests/fixtures/ir/host/files.json` is the oracle's input: CPython's outcome of
every step, on a host of each line separator, is sealed beside it, and the interpreter, C# and node
must give it. C# has the row `host files` in every profile and nests the classes `HostFile` and
`IoError`; JavaScript has `fs` on the `node` host through `process.getBuiltinModule`; every other
backend refuses each operation once: "it has no file system", and refuses an `IoError` made of a
kind (`IoErrorOfKind`, #1851) or a read of its `Kind` or `Path` once per function.

The clock (#2067) is shared by every frontend:
- `HostWallClock` is the `i64` nanoseconds since 1970-01-01T00:00Z.
- `HostLocalOffset(instant)` is the whole seconds east of UTC at an instant, so local time reads the
  clock once.
- `HostMonotonicClock` is the `i64` nanoseconds of a clock that never goes back.
- `HostSleep(nanoseconds)` waits.
- `HostLocalIsDst(instant)` and `HostLocalAbbreviation(instant)` are the DST flag and the abbreviation
  of the zone's type in force at an instant, as the zone file records them (#2077).

A `FixedHost` gives a wall clock, a monotonic clock and a zone of transitions, and a sleep advances both
clocks, its zone's types giving each its flag and abbreviation. C# has the row `host clock` in every profile and nests the class `HostClock`, which reads the type record from
the TZif file `TZ` names and the POSIX rule at its end on Unix, and from `TimeZoneInfo` (`TimeZone`
before .NET 3.5) on Windows. JavaScript has the clock on every host and level (#2068) but no zone
record: it refuses the flag and the abbreviation once each, "it has no zone record". Every other
backend refuses each operation once: "it has no clock".

An example IR fragment is illustrative, **not** a proposed parser grammar:

    %a = Load8(program_ram, base + 0)
    %b = Load8(program_ram, base + 1)
    %sum = AddWithCarry8(%a, %b, incoming_carry)
    Store8(program_ram, base + 2, %sum.value)
    ObserveFlags(%sum.flags)  // retained only if flags are live

### Effects: summaries per function, accesses per operation

[ADR 0012](../adr/0012-ir-effect-model.md) fixes what an effect is: an access of a place (a local a
closure shares, a global, a field, the elements of an array type, a referent) or of a resource outside
the program (the console, the files, the clock, the environment, the process, memory regions, devices),
read or written, volatile or not. `IrEffects` is the summary of a function, and `IrEffectQuery.Of(module)`
computes it once per function. Two summaries commute when neither writes what the other touches.

[ADR 0016](../adr/0016-effect-dependencies.md) (#2214) refines that to one operation. An access
(`IrAccess`, #2216) also has the allocation it touches, an offset range (`ValueRange`), a size, an
alignment, the faults it may raise (bounds, null, alignment, device) and its atomic ordering. Two
operations depend on each other by one of five kinds:

- `ReadAfterWrite`, `WriteAfterRead` and `WriteAfterWrite` hold when the accesses overlap. Disjoint
  offset ranges, or distinct allocations, make them independent: stores to `a[0..3]` and `a[4..7]` may
  swap.
- `Order` keeps observable events in their trace: volatile accesses, the console, writes of files,
  the process and devices. A volatile device store and a line written to standard output never swap.
- `Control` keeps the order of faults: a load that may fault is not hoisted above the branch that
  guards it.

Machine registers and flags are `Machine` places, one per root register (a sub-register is a byte
range of its root) and one per flag. An unknown access is the worst case of its kind, never of all
kinds: a load through an unknown pointer depends on every store to memory and on no console write. The
summary stays the unit between functions; a call's accesses are its callee's summary.

`IrAccessQuery` (in `Polypiler.Core.Analysis.Effects`, #2216) computes the accesses of a statement or
an expression at a program point. An element of a managed array has the range of its index as its
offset, in elements, since the array starts its allocation. A variable bound once to an array the
function makes names that allocation and its length, so an index proven in bounds raises no fault. An
element of a view or through a pointer has no offset; provenance names its allocation where it can. Every
other operation takes the places its summary names, each as a whole. `IrAccess.Conflicts` gives the kind,
or none. `IrAccessQuery.Summary` widens accesses back to a summary, and on every prototype fixture that
gives the summary's own places. `IrEffects.Commutes` keeps two observable events in order, as the
accesses do. Status: the accesses and the dependence kinds are implemented on the tree; the DIR half
waits for #2206, the dependence graph is #2217.

The memory dependencies of a DIR function are MemorySSA, a side structure the analysis manager builds on
demand ([ADR 0201](../adr/0201-dir-memory-dependencies.md)). DIR instructions carry no version or token
operands. The partitions are the targets of ADR 0012 joined where they may overlap, plus one partition
whose definitions are the observable events, kept in one chain. `ClobberingAccess` walks up from a load
to the nearest definition that `IrAccess.Conflicts` says it depends on. Status: decided; built by
[#86](https://github.com/Hawkynt/Polypiler/issues/86).

## Alternatives of recovered operations

A rule of the optimizer that recovers an operation keeps the code it replaced ([ADR 0400](../adr/0400-recognition-and-selection.md), #2194):

- **Nodes.** `IrAlternative(Chosen, Original)` for an expression rule and `IrAlternativeStmt(Chosen, Original)`
  for a statement rule, in `Polypiler.Core.IR/Alternatives`. An `IrAlternative` has the type of its chosen part.
  Both parts of an `IrAlternativeStmt` are blocks, because a statement rule may put several statements in place of one
  (O0101 makes `c = c + PopCount(x); x = 0;` of a Kernighan loop).
- **Recording.** `Optimizer.Pass` records the original where it commits a replacement, so no rule can drop it. The
  original is the code as written: alternatives within it are replaced by their own originals. A statement rewrite inside
  the chosen part of an alternative replaces chosen statements and keeps the original. Statements that declare a local
  are spliced in without an alternative, since a block part would end the local's scope.
- **What sees which part.** The rules see the code with every alternative replaced by its chosen part and the chosen
  statements spliced into their block, and are never offered an original part, so the rules stage applies the same
  rules at the same positions as without alternatives. `IrTree.Operands`, `IrTree.Blocks`, `IrPurity.Operands` and
  `IrStatements.Blocks` list both parts, so a walk that asks what is read or written visits both. A pass that cannot keep
  both parts consistent may replace an alternative by its chosen part (`IrAlternatives.Chosen`).
- **Verifier.** Both parts verify; `PLY0100` "alternative types differ" for parts of different types and "nested
  alternative" for an alternative inside an original part.
- **Interpreter.** Only the chosen part runs. With `IrInterpreter.CheckAlternatives`, which the test projects turn on for
  the whole run, the original part runs too, on a copy of the variables, and a difference in value, trap or how the
  statements ended throws `AlternativeMismatchException`. A variable the parts leave different does so once the code after
  them reads it before writing it: a rule's proof covers only what stays live. An original that writes anything but
  variables, and a traced, observed or budgeted run, run the chosen part alone.
- **Serialization.** `IrModuleFormat` writes both parts (tags `Alternative` and `AlternativeStmt`); a module without
  alternatives has the bytes it always had.
- **Backends.** `OptimizerOptions.KeepAlternatives` hands the alternatives on; `translate` sets it, and without it
  `Optimizer.Run` returns the chosen parts. Every backend's `Lower` starts with `AlternativeSelection.Select`
  (`Polypiler.Core.Legalize`), and every backend's `Check` refuses an alternative that is left with `PLY0102`
  (`AlternativeSelection.Refusals`). Until the selection by capability and cost (#2195) exists, `Select` takes the chosen
  part, so the output is the one the rules produced before alternatives existed.

## The reference interpreter

`IrInterpreter` is the executable definition of the IR and the oracle of the differential tests.
`IrInterpreter.Call` evaluates a function with .NET values and throws for a trap or a budget.
`IrInterpreter.Run(module, function, arguments, options)` (#119) is the observing form: it verifies the
module first (`PLY0124`, nothing runs), takes and gives scalar `IrValue`s (type plus bit pattern, so a NaN
payload or the sign of a zero survives), and returns an `ExecutionResult` instead of throwing:

- **Outcome** — `Returned` (with the value), `Trapped` (the `IrTrap`, or the class of an object the
  program threw, and the statement it happened at), `Aborted` (a diagnostic) or
  `UndefinedBehaviourReached` (an evaluator signalled a violated `[undefined]` contract).
- **Budgets** — `MaxSteps` (default 10 000 000) and `MaxCallDepth` (default 10 000). A step is each
  statement executed, each call and each pass of a loop, so that `while (true) { }` ends too. Exceeding
  either aborts with `PLY0121`; a run executes on a thread of its own with a stack for that depth.
- **Trace** — the ordered `EffectEvent`s: lines written to standard output (`Write:stdout`), and the
  events of external models and evaluators. A foreign call is resolved through `IExternalModel`
  (`ExternalModel` by name); without a model the run aborts with `PLY0123` before any event.
- **Probes** — `Steps`, `Allocations` (array, object, collection and closure creations), `MaxFrameDepth`
  (1 for a function that calls nothing) and, with `RecordValues`, every scalar value each variable was given.
- **Evaluators** — an `OpcodeEvaluatorRegistry` replaces the interpreter's own meaning of an operation
  for a node of scalar operands and result. The operations of the tree IR are its intrinsics, so an
  evaluator is keyed by `IntrinsicId`; a registered one wins over late-bound resolvers (`AddResolver`).
  Its `EvaluationContext` carries the operands and the options unchanged — `BoundsMode`, `ByteOrder`,
  `IMemoryModel` (flat by default), `ISchedule` (`Ascending`, `Descending`, `Seeded`) — and can emit an
  event, trap, report an access outside its region (`PLY0142` under `CheckAll`) or reach undefined
  behaviour.
- **Never invented values** — reading a variable that was never given a value aborts with `PLY0120`.

The structural fixture `tests/fixtures/ir/interp/Structural.cs` has a hand-written LLVM IR twin in SSA
form; `Structural.expected.json` is what `lli` prints running it, and the interpreter's run of every
case must agree with it.

## The text form

`IrPrinter.Print(module)` in `Polypiler.Core.IR` writes a module as stable text (#3429), and
`polypiler translate <file> --from <language> --to <target> --output <dir> --dump-ir` writes it as
`<dir>/<file>.ir.txt`: the IR the backend receives, after its legalization and the passes over the
legalized module, next to the target's files. Without `--to`, `--dump-ir` writes the IR after the shared
passes, on the neutral target, and nothing else. A module whose neutral IR text did not change enters
every target's legalization alike, so one diff of the neutral dump over a corpus tells which files a change
to a frontend or to the shared passes can affect on any target; a change to a target's legalization, its
passes or its backend needs that target's dump or output diff ([pipeline](PIPELINE.md)).

- **Order** - the module's own: its header (name, caveats, semantics, aliasing, initializer, sources,
  implementations, inlined and scope functions, clones), then the declarations, constants, globals, foreign
  functions and functions, each a block after an empty line, and the generic templates the functions name
  once at the end in the order they are first named. The calls of a template are sorted by name.
- **Names** - the IR's own: a local is `%name`, a global `@name`, a constant of the module `#name`, a
  function, a method or a constructor its function's name. No hash code, object identity, address or
  time is written, so a function's lines stay as they are when an unrelated function changes.
- **Nodes** - a statement is a line, the blocks it holds indented by two spaces below it (`if`, `else`,
  `while`, `do`, `for` ... `step`, `switch` with its `case` lines, `try`, `catch`, `finally`, `using`,
  `monitor`, `foreach`); an expression is its kind, its attributes in brackets and its operands in parentheses:
  `Binary[Add i32](%i, Const[i32 1])`. A lambda and a block value write their statements on the lines
  below, closed by `}`.
- **Types and constants** - types as the IR spells them (`union<i32, str>`, `list<u8>`, `i32?`); an
  integer in decimal, a `u64` unsigned, a truth value as `true` or `false`, a float as its shortest
  round-trip text and its bits (`Const[f64 -0 0x8000000000000000]`), a BigInt in decimal, a string in
  quotes with every code unit outside printable ASCII as `\uXXXX`.
- **Left out** - the origins of the nodes in the source, which move whenever a line above them changes;
  they change no backend's code.
- **Completeness** - every node kind has a form; a node of a kind the printer does not know is an
  `UnreachableException` that names it, and a test holds one node of each kind the IR assembly defines,
  so a new kind cannot be skipped silently.

## Source locations and provenance

What exists today, on the prototype's tree IR (`Polypiler.Core.IR`), where an instruction is a
statement (`IrStmt`) other than a block:

- **Sources.** `IrModule.Sources` lists the `SourceArtifact`s a module was made from: repository,
  commit, path relative to the repository, SHA-256 of the file and dialect ID (`pb/3.5`). Never an
  absolute local path, never the text.
- **Origins.** `IrStmt.Origins` and `IrExpr.Origins` hold, in order, any number of `SourceSpan`
  (source index, 1-based start and end line and column, end exclusive, columns in UTF-16 code units;
  `SourceSpan.FromOffsets` computes one from text offsets), `AddressSpan` (source index, byte offset,
  length, for binary inputs) and `Synthetic` (the ID of the pass that made the node). Origins take no
  part in equality, hashing or `ToString`: two nodes that differ only in origins are equal and
  interchangeable for every pass.
- **Rewrites.** A `with` expression copies origins, and `IrTree.With` keeps them also for the
  expressions it rebuilds with `new`. `IrOrigins.Replace(replacement, replaced...)` gives a
  replacement the origins of everything it replaces, in their order (one for a replacement, N for a
  merge); `IrOrigins.MarkSynthetic(node, passId)` marks a node a pass inserted; `IrOrigins.Split`
  leaves both halves of a split block the block's origins. A missing origin is never borrowed from a
  neighbour.
- **Verification.** `IrVerifier.Verify` runs `OriginRule`: a malformed origin or source is PLY0116,
  an origin naming a source index at or past `Sources.Count` is PLY0117, and in a module that declares
  sources every instruction without an origin is PLY0115. A module that declares no sources is exempt
  from PLY0115: no frontend records locations yet, and the optimizer's passes do not yet carry them,
  so the rule binds exactly the modules made by something that tracks them. The IR has no stages, so
  the rule is the same wherever it runs.
- **Text form.** There is no textual IR; the suffixes `!loc(0:12:5-12:18)`, `!addr(0:0x1F40+3)` and
  `!synthetic("O0100")` are printed by `Origin.Format` and read by `Origin.TryParse`, and the
  `sources { 0: "repo@commit:path" sha256:<hex> dialect:"pb/3.5" }` header by
  `SourceArtifact.FormatTable` and `SourceArtifact.TryParseTable`.
- **Bytes.** `IrModuleFormat` keeps sources and origins exactly. A node with origins is preceded by a
  marker byte and its origins, and a module with sources ends with their table; a module without
  either writes the bytes it always wrote, so the layout version stays 11.
- **Export.** `SourceMapWriter.Write(module, function)` writes a function's `*.map.json` per
  [`spec/ir/sourcemap.schema.json`](../../spec/ir/sourcemap.schema.json): the ECMA-426 field names
  where the concepts coincide (`version`, `sources`), the hashes (`sourcesSha256`) where ECMA-426
  embeds content, and one mapping per instruction with its number, kind and origins.

## Object-model features

The features of PRD §30.1, such as `class`, `virtual-dispatch`, `closure` and `generator`, are
registered in `spec/objects/features.yaml` (#150). `FeatureUsage.Collect(IrModule)` in
`Polypiler.Core.IR.Features` reads the features a module uses from its nodes and shape attributes,
never from a declared list. The tree IR has no opcode table, so the mapping lives in `FeatureUsage`:

| Node or attribute | Feature |
|---|---|
| `IrNew` | `class` |
| a class of the module with a base, an abstract class | `inheritance`, `abstract-class` |
| `IrMethodCall` of kind `Virtual`, `Interface` | `virtual-dispatch`, `interface-dispatch` |
| a function with a generic `Origin` | `generic-type` |
| `IrLambda` | `closure` |
| `IrTypeTest` | `pattern-matching` |
| `IrUnionOf`, `IrUnionTagOf`, `IrUnionValue` | `tagged-union` |
| `IrVariantOf`, `IrVariantTagOf`, `IrVariantValue` | `dynamic-type` |
| a global of the module | `static-storage` |
| `IrTry` with a catch, a filter, a finally block | `exception-hierarchy`, `exception-filter`, `finally` |
| `IrUsing` | `resource-scope` |
| `IrYield`, `IrYieldFrom`, `IrYieldBreak` | `generator` |
| an async function, `IrAwait`, `IrAsync` | `async-await` |

The body of a lambda is walked like the body of its function.

## Monitors and volatile fields

`IrMonitor(Target, Body)` (`Polypiler.Core.IR/Threads`, #2362) is Kotlin's `@Synchronized`, C#'s `lock` and Java's
`synchronized`: it evaluates the target, an object, enters its monitor, runs the body and leaves the monitor on every way
out of the body, an exception included. A monitor is re-entrant. `IrField.IsVolatile` and `IrGlobal.IsVolatile` mark a
field or global whose every load acquires and every store releases (Kotlin's `@Volatile`).

The IR runs on one thread. The verifier requires an object as the target and checks the body as any block; the
interpreter traps on a `null` target (`NullReference`, as C# and the JVM throw) and otherwise runs the body; it ignores
the volatile mark. The effect summaries treat a monitor as the worst statement, so nothing moves across it, and
an access of a volatile field or global as a volatile access of its place ([ADR 0012](../adr/0012-ir-effect-model.md)): a
read and a write that no pass drops, repeats or forwards. The binary
module format writes the monitor under its own tag, a volatile field as a bit beside its visibility and a volatile global
as a byte before its type; a plain field or global keeps the bytes it always had.

A backend states whether it writes threads. C# does (`lock`, `volatile`, `Volatile.Read`/`Write`); for every other target
`translate` rewrites each monitor as the evaluation of its target followed by its body (`IrThreads.Unlocked`), leaves the
volatile marks unread and writes the note `single-threaded`, which the manifest of the translation lists as a caveat.

## Pass contract and invariants

Every transformation needs:

1. **Pattern:** the precise source/IR form being recognized.
2. **Preconditions:** type, range, order, alias, effect, arithmetic and target restrictions.
3. **Replacement:** a canonical operation or target-representable graph.
4. **Proof:** established rewrite theorem, solver result or independently verified equivalence obligation.
5. **Diagnostics:** why the pass succeeded, declined or used guarded specialization.
6. **Tests:** positive, negative and boundary cases; a failed proof must not enable a rewrite.

Unknown is **not false** and not **proven safe**. A timeout never counts as a proof.

Related: [PRD and architecture index](../PRD.md#architecture-guides) · [pipeline](PIPELINE.md) · [semantic recovery](SEMANTIC-RECOVERY.md) · [foreign interop](INTEROP.md).
