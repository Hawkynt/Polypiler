# End-to-end compilation flow

**Status:** design contract, not an implemented pipeline. See [PRD §4](../prd/02-core-architecture.md#s4), [§8](../prd/04-roadmap-and-delivery.md#s8), [§17](../prd/05-semantics-and-recovery.md#s17) and [§24](../prd/06-recovery-acceptance-and-gates.md#s24).

Polypiler translates *observable program behavior*, not syntax trees. Source language, input representation, output language, runtime and CPU are separate axes. "Translatable" means the selected subset is representable in the destination and the generated artifact passes the required verification gate.

## One pipeline, several entry points

```mermaid
flowchart TB
  subgraph Inputs["Input families"]
    Source["Source text"] --> Frontend["Language frontend"]
    Tokens["Tokenized BASIC / p-code"] --> Decoder["Dialect decoder"]
    Bytecode["MSIL / JVM / Wasm / LLVM"] --> CodeLifter["Bytecode or IR importer"]
    Machine["x86 / ARM / 6502"] --> MachineLifter["Instruction and state lifter"]
  end
  Frontend --> Semantic["Source semantic IR"]
  Decoder --> Semantic
  CodeLifter --> Semantic
  MachineLifter --> Semantic
  Semantic --> IR["Structured typed tree IR: memory,<br/>effect summaries, iteration and objects"]
  IR --> Facts["Range, type, shape and alias facts"]
  Facts --> Recover["Recover semantic operations"]
  Recover --> Transform["Specialize and optimize<br/>under proven preconditions"]
  Transform --> Legalize["Representation, runtime<br/>and ABI legalization"]
  Legalize --> Emit["Emit source, IR, ASM or binary<br/>with helpers and bindings"]
  Emit --> Verify["Compile, execute and compare"]
  Oracle["Independent source oracle"] --> Verify
  Verify --> Manifest["Manifest and precise support status"]
```

These are **conceptual stages**, not necessarily separate serialized IR formats. Facts may flow back into earlier passes; iterative passes must converge or stop at a deterministic budget with conservative fallback. The [IR contracts](IR.md) define the representation boundaries [ADR 0009](../adr/0009-structured-tree-ir.md) the tree IR and its legality checks, and [ADR 0015](../adr/0015-ir-levels.md) the levels of the IR: the tree stays the form every frontend and backend uses, and a persistent data-flow IR (DIR, [#2203](https://github.com/Hawkynt/Polypiler/issues/2203)) is entered and left inside the pipeline, in the `DataFlow` stage, for the functions a DIR pass asks for; [semantic recovery](SEMANTIC-RECOVERY.md) explains recognition and proof obligations.

Two passes run on every translation before the optional ones, at every optimization level: the
specialization of Python's arbitrary-precision integer (O0062) and the de-dynamicization of
[ADR 0300](../adr/0300-static-types-first.md), which types the variants of a module that names its
language's semantics table (`IrModule.DynamicSemantics`) - within each function, on the tag tests of
its branches and across the module by clones per call-site signature - and leaves every other module
as it is. `translate --type-report <path|->` writes what the translation made of every place, by the
lattice level and certainty of its type, with the static ratio (`spec/schemas/type-report.schema.json`).

Every optimization number is registered once in a `PassRegistry` ([#157](https://github.com/Hawkynt/Polypiler/issues/157)) with its stage and its kind. The stages run in a fixed order:

1. `Specialize`: the required passes;
2. `Rules`: the rule fixpoint;
3. `DataFlow`: the passes over DIR;
4. `ModulePasses`: the passes over the legalized module;
5. `Target`: the passes over a backend's syntax tree.

A **required** pass, such as O0062, runs at every level. An **optional** one runs from `--opt default` on. Either kind stops running when `--disable-opt` names it. The registry is also the namespace `--disable-opt` checks: an unknown number is refused, and the message lists the numbers the registry has. The target passes of several backends share a number, as O0501 does for each backend's removal of unused declarations, and count as one entry. A number registered again in another stage or of another kind is refused when the registry is built.

The `DataFlow` stage ([#2212](https://github.com/Hawkynt/Polypiler/issues/2212)) runs after the rules and before legalization. A DIR pass (`IDirPass`) has an id and a name, says which functions it wants (`Wants`) and rewrites the DIR of one function (`Run`) through a `DirPassContext` that counts its work units and records what it applied. Only a function some enabled pass wants is converted to DIR, and only a function a pass changed is structured back; every other function keeps its tree exactly. A function that holds an alternative (ADR 0400) or a block value stays a tree. Each pass is charged at least one unit per value and block of the function against the function's budget; a pass that would go over it does not run, the function keeps its tree and PLY0352 names the stage `dataflow`. With verification on, the DIR a pass changed is checked by the DIR verifier and the structured tree by the IR verifier, and a failure is [PLY0353](../errors/PLY0353.md). The stage's first pass is [O0603](../optimizations/O0603-dead-block-parameter-removal.md), removal of dead block parameters.

## Detailed phases

| Phase | Receives | Produces | Must preserve |
|---|---|---|---|
| 0. Input discovery | Files, requested entry symbols, target profile, dependency manifest | Pinned compilation units and import graph | Input identity, version, provenance |
| 1. Parse/lift | Language syntax, bytecode, instructions, metadata | Structured source semantics and CFG | Dialect quirks, overflow, exception and order rules |
| 2. Bind/normalize | Modules, names, types, calls, external symbols | Typed references and explicit semantic operations | Dynamic dispatch, overload choices, API identities |
| 3. Construct IR | Bound code and memory model | Typed tree of structured statements and expressions, effect summaries, provenance | All observable state, control flow, traps |
| 4. Analyze | The tree (an SSA view derived where an analysis needs one; DIR for the functions a pass of the `DataFlow` stage wants, [#2212](https://github.com/Hawkynt/Polypiler/issues/2212)), interprocedural summaries, target facts | Ranges, known bits, shape, ownership, alias and effects | Soundness at each program point |
| 5. Recognize | Expressions, loops, library calls, mixed ASM | Canonical operations and proof obligations | Exact bit, floating-point and memory semantics |
| 6. Optimize | Semantic operations and proven facts | Optimized IR, proof/decision log | Behavioral equivalence under selected contract |
| 7. Legalize | Optimized IR and target capabilities | Target IR, type layouts, runtime closure, ABI adapters | Target instruction, runtime and FFI legality |
| 8. Emit/package | Target IR and dependencies | A syntax tree of the target language, rewritten by the target passes and printed last ([backends](BACKENDS.md)); source/binary plus build and dependency manifest | Reproducibility and debug/provenance mapping |
| 9. Verify | Source oracle, generated artifact, target toolchain | Passed/failed evidence and support tier | No false "verified" claims |

Phase 1 of a source frontend is a parser generated from a grammar where one exists ([ADR 1000](../adr/1000-grammar-described-frontends.md)): `polypiler-tooling grammar generate` turns a grammar in pegen's format into the C# half of a partial parser class, and the hand-written half supplies the token source, the hooks and the helpers the actions call. Both halves run on `Polypiler.Core.Syntax`, the runtime every generated parser shares: a token buffer filled only as far as the rules read, memo tables per rule made on first use and keyed by position and hook state, the nesting limit, the farthest failure, and the two passes in which the `invalid_*` rules give the reference compiler's messages. The grammars and their format are described in [grammars](GRAMMARS.md).

Stage 7 is built for the helpers of the prototype ([#1353](https://github.com/Hawkynt/Polypiler/issues/1353)): legalization replaces every operation the profile has no native form of by the call of its helper from the one IR library and copies the helper into the module ([backends](BACKENDS.md#helpers-one-library-in-the-ir)). The features a profile lacks (dispatch, closures, exceptions, allocation, wide integers, ...) will be synthesized in the same stage from a shared runtime library over the backend's declared primitives ([ADR 0301](../adr/0301-runtime-synthesis.md), [runtime synthesis](BACKENDS.md#runtime-synthesis)); no backend writes a feature's algorithm. Between legalization and emission the passes over the legalized module run over the helpers and every function a helper was inlined into, round after round until nothing changes: [O0463](../optimizations/O0463-lambda-specialisation.md) specialisation of functions for the lambdas passed to them ([#1360](https://github.com/Hawkynt/Polypiler/issues/1360)) - a function value that stays in the function it is made in is lifted into a function of the module, and its callee copied with it bound -, [O0006](../optimizations/O0006-inlining.md) inlining under a size budget of the helpers, the lifted functions and the copies, [O0003](../optimizations/O0003-sccp.md) constant propagation, [O0001](../optimizations/O0001-constant-folding.md) constant folding, [O0002](../optimizations/O0002-partial-evaluation.md) compile-time evaluation of pure calls with constant arguments, [O0464](../optimizations/O0464-call-merging.md) merging of identical pure and read-only calls, [O0005](../optimizations/O0005-dead-code-elimination.md) dead-code removal and [O0023](../optimizations/O0023-loop-unrolling.md) full unrolling of short counted loops and [O0381](../optimizations/O0381-dead-function-elimination.md) module-wide removal of unreachable functions together with [O0383](../optimizations/O0383-global-dead-code-elimination.md) removal of unreferenced globals. The atomic sweep follows code and data references from exports, frontend test entry points, initialization, retained type declarations and host/profile global roots; disabling O0381 keeps every function as a data root, and disabling O0383 keeps every global initializer as a function root. Initializers whose effects, modeled traps or termination are uncertain remain roots. Evaluation, merging and the removal of unused calls ask the effect summary of each function ([#1361](https://github.com/Hawkynt/Polypiler/issues/1361), `IrEffects`): what it reads and writes outside its own variables, whether it allocates, may trap and may run forever, computed bottom-up over the calls, recursion and loops without a proven bound counting as possibly endless and calls through function values as the worst case; evaluation and merging look at every function, as specialisation and inlining do.

The two repeating stages, the rule fixpoint of phases 5 and 6 and the passes over the legalized module, run to a controlled fixed point ([#157](https://github.com/Hawkynt/Polypiler/issues/157)). The rules repeat until a pass over the module changes nothing, at most 8 times; the module passes until a round changes nothing, at most 6 rounds. A stage that still changed the module in its last iteration reports the warning [PLY0352](../errors/PLY0352.md). Each function also has a budget per stage of 64 work units for every statement and expression node it has when the stage first meets it, plus 10 000. The rules charge one unit for every statement and expression they are offered and check the budget before each pass over the function. The module passes charge the size of the function for every look and look only while the look fits. A function over its budget is left as it is for the rest of the stage, again with PLY0352. The units count what was looked at, never time, so a translation stops at the same place on every machine, and the output stays valid because every rewrite leaves valid IR.

After every rewrite of the rule fixpoint and after every pass over the legalized module, `translate` checks the IR again with the verifier ([#157](https://github.com/Hawkynt/Polypiler/issues/157)). It checks only the functions the rewrite changed or made, because the others are as the verifier last accepted them. A rejected function is the internal error [PLY0353](../errors/PLY0353.md), naming the optimization and the function, and nothing is written. A module that the frontend already left invalid gets no such check, so the error falls on the backend that refuses the module, not on a rule.

The passes over the legalized module share the analyses of [#88](https://github.com/Hawkynt/Polypiler/issues/88) through a `PassContext` ([#157](https://github.com/Hawkynt/Polypiler/issues/157)): one `AnalysisManager` per function, kept from pass to pass. After a pass changes a function, every result is dropped except those the pass declares preserved (`IIrPass.Preserves`, none unless the pass says so). A pass that asks for no analysis runs as before. With `OptimizerOptions.VerifyPreserved`, which is on in every test and in a debug build, each preserved result is computed again on the changed function and compared with the cached one. A difference is the internal error [PLY0354](../errors/PLY0354.md).

Legalization leaves its own output as it is ([#2162](https://github.com/Hawkynt/Polypiler/issues/2162)): every backend in every profile, given a module it legalized with its helpers bound in, returns the same module, by the IR text, for every prototype fixture (`BackendLoweringIdempotenceTests`). A return from the passes over the legalized module to the rules may therefore legalize the functions they changed once more.

Where the target enters is decided by [ADR 0400](../adr/0400-recognition-and-selection.md) (proposed): recognition never asks the target, a recovered operation keeps the code it replaced as an alternative, and legalization selects the native form, the library helper or the original code by the profile's capability levels ([ADR 0302](../adr/0302-capability-levels.md)) and cost. Until [#2196](https://github.com/Hawkynt/Polypiler/issues/2196) removes it, step A of [#2162](https://github.com/Hawkynt/Polypiler/issues/2162) still gates the rules: `translate` gives them the Native answers of the chosen profile's capability query (`BackendCapabilityQuery` in `Polypiler.Core.Legalize`, ADR 0302), in which an operation is native when the backend's legalization leaves a function that only computes it unchanged and the backend's check accepts what legalization left, asked once per operator, type and constant operands. A check that refuses the same function without the operation as well (an ELF kernel without its `Run`) decides nothing. A rule whose result holds an intrinsic or a binary operation of an operator and type the replaced code did not hold, and that the profile has no native form of, is refused with the reason code `target-capability`, which `--explain-opt` prints as `Oxxxx not applied (target-capability): 'F' statement 1: the target has no native RotateLeft of u32 ('F')`. A rotate written as two shifts therefore stays two shifts on JavaScript and on .NET before Core 3.0, instead of becoming a helper that inlining turns back into shifts; .NET Core 3.0 and later get `BitOperations.RotateLeft`. Visual Basic for Applications keeps a minimum written as a selection, because its legalization keeps `Min` and its check refuses it. A legalization or check that cannot take the probe function on its own decides nothing, and the operation counts as native. Tests and tools that call the optimizer without a backend use `RuleTarget.Neutral`, on which every operation is native. New rules must not add target checks of their own; the gate leaves as a whole.

Stage 8 is built for the C# and the JavaScript backend of the prototype: each builds a typed syntax tree of its language from the IR, the capability table contributing tree fragments, runs the target passes (`O0500` helper inlining, `O0501` unused declaration removal) between building and printing, and only its printer makes text. `--opt`, `--disable-opt` and `--explain-opt` govern the passes over the legalized module and the target passes as they govern the IR rules. See [backends](BACKENDS.md). `--dump-ir` writes the module the backend receives, after those passes, as text ([the text form](IR.md#the-text-form)). Which dump checks a change: a change to a frontend or to the shared passes is checked with one diff of the neutral dump (`--dump-ir` without `--to`) over the corpus, since every target starts from that module; a change to a target's legalization, its passes or its backend is checked with the dump of that target (`--to <target> --dump-ir`) or the diff of its output, which the neutral dump does not see.

## Semantic recognition is not mandatory rewriting

O0105 bit reversal and O0106 byte swap use exact weighted-bit provenance as a
structural check; O0108 checks single-bit test, set, clear and toggle with a
shifted one; O0110 parity evaluates folds and nibble lookups as exclusive ors
of atom bits; O0120 minimum and maximum checks compare-select, mask-select and
subtract-sign forms; O0121 wrapping magnitude checks sign masks and signed
compare-select forms, including promoted narrow arithmetic; O0122 signum
evaluates comparison differences and selections for the three sign classes and
checks the shift-or form. These rules ask the host's `IRecognitionProver` to
prove the actual tree expression and replacement equivalent. `translate`
supplies `SmtRecognitionProver`, which encodes stable definitions, conversions,
signed shifts, rotations, comparisons (including equality), selections,
truth-valued results, `Min`/`Max`, the single-bit operations and the unrolled
values of pure counted loops for Z3. A single-bit operation is encoded only
when its position is provably within the width (a constant inside it or a count
masked to it), which is also when `IrShape` counts it as trap-free. Only a
proved verdict permits replacement; out-of-work, unknown and unavailable proofs
leave the candidate unchanged. Which rewrite fires must not depend on the
machine, so a proof is limited by work, not by time: `ProofBudget.SolverWork`
(20 million of Z3's `rlimit` units per obligation by default, some seven times
the most any proof of the fixtures spends) is counted the same on every machine
and under every load, and running out of it is the refusal `proof work limit`.
The time limit (ten minutes) only stops a solver that hangs; when it trips first,
`SmtRecognitionProver` throws `ProofTimeLimitException` and `translate` stops
with `PLY0400` instead of writing code a faster machine would write differently
(#1700). A rule whose only open condition is a range —
O0120's subtract-sign form, where `a - b` must not overflow — has the proof
establish it from the actual conversions and reports a refutation as that
condition (`subtraction may overflow`). `--explain-opt` includes proof classes and
refusals, a refusal by the compatibility contract (`--compat`,
[ADR 0014](../adr/0014-compatibility-contract.md)) among them. Library hosts enable these proof-dependent rules with
`OptimizerOptions.Prover = new SmtRecognitionProver()`; recognition itself has no
dependency on the verification module. `CreateObligation` exports the same
obligation for independent exhaustive checks and evidence.

Beside the notes, the optimizer returns structured remarks (`OptimizationResult.Remarks`, #1998). An
`AppliedRemark` names the rule, the site (the function and the path of its statement) and the proof,
if the rule needed one. A `RefusedRemark` names the rule, the site, a reason code and the detail. The
codes are `shape`, `effects`, `alias`, `bounds`, `volatility`, `trap-order`, `target-capability`,
`profitability`, `proof`, `contract` and `error`. A rule refuses through `RuleContext.Refuse`. When the
rule only states its reason in words, one table in `RuleContext` turns the words into a code.

A rule whose check throws is refused at that site with the code `error`, and the other rules go on.
This is still an internal error, never a quiet one: `translate` reports it as the warning `PLY0401`,
and the test suite fails when any product rule throws (`RuleFailureGuard`). A prover that has to stop
the compilation, such as a proof out of time (`PLY0400`), throws a `RecognitionStopException`, which
goes through.

`--explain-opt` prints the remarks of the rules grouped by rule. The rules appear in the order they
first remarked, and each rule's remarks in the order they happened. An application keeps its line
`O0100 rotate from a shift pair: 'F' statement 1`, followed by `O0121 applied: <what was proven>
[proof: <proof>]` when it needed a proof. A refusal is `O0100 not applied (effects): 'G' statement 1:
operand may trap or have effects`. `--remarks <path|->` writes the same remarks as JSON (`RemarkReport`,
`schemaVersion` 1): rule, function, statement and status. An application adds its proof and detail,
and a refusal its reason and detail. `spec/schemas/remarks.schema.json` describes the form, and the
tests check the writer against it for every reason code ([#157](https://github.com/Hawkynt/Polypiler/issues/157)).

A translation is deterministic: the order of the stages, of the rules and of the passes is fixed, and
nothing depends on the clock or on the order of a hash set. The measurement of PRD §4.2 is a test of the `Slow` tier: every
fixture of the recognition rules and of O0062 is translated 20 times by the command line, and the
SHA-256 of the files written and of the remarks has one value per fixture.

The passes over the legalized module report remarks too. Every application is an `AppliedRemark`.
The dead-code passes O0381 and O0383 give theirs the proof class `structural` and what they removed.
O0002 refuses a call its evaluation budget leaves as it is, and O0463 a call whose function values
its limits leave as they are, both with the code `profitability`. The class of a function of a scope is
no rewrite: it is `Information`, printed after the remarks.

A fact has a status (`FactStatus`, #1998), and the same vocabulary serves recognition, recovery and the
optimizer. [ADR 0200](../adr/0200-fact-confidence.md) (#2219) decides five statuses, each with a scope,
the region of the program where it holds:

- `Proven`: shown by the IR, by a proof or by a checked certificate. It holds in the whole function.
- `Guarded`: proven inside the region a runtime check of the fact dominates, with the check and the
  fallback named, such as "the decimal flag is clear" behind `if (D == 0)`. Outside that region it is
  unknown.
- `Assumed`: taken on trust from an option or a contract, such as a calling convention. A contractual
  fact (an ABI) is `Assumed` with an authorised source; there is no status of its own.
- `Observed`: seen in a profile or a trace. It drives no rewrite. It may only justify building a guarded
  version, inside which the same fact is `Guarded`.
- `Hypothesised`: guessed, such as a name or a likely type.

A rewrite takes the strongest fact it finds: `Proven`, then `Guarded` in its scope, then `Assumed` with
an authorised source. A remark names the status of the fact it used, and `guarded:<site>` for a guarded
one.

`OptimizerOptions.Facts` supplies facts about the values of variables, as `IrValueFact`s by function.
`RuleContext.Definition` uses one where the IR gives the variable no definition of its own. Each fact has
an `IrFactScope` (#2220): the whole function, or the arm of an `if` whose condition is the fact's check,
named with the site of that check. `IrFactScope.Entry` is a check at the function's entry, which guards
all of it. The optimizer tells the rules which arm they are in (`RuleFrame.Block`, `RuleContext.Guards`),
and `IrValueFact.Enables` takes those guards:

- a proven fact drives a rewrite anywhere;
- a guarded one drives a rewrite only in its scope, and only when the scope names a site;
- an assumed one drives a rewrite when its source is in `OptimizerOptions.Authorised`;
- an observed or a hypothesised one never does.

A guarded fact out of its scope, or an observed one, is reported as a refusal of the rule that asked, with
the reason `proof` and a detail such as "fact 'y' is guarded at '2' and not in scope here". The remark of a
rewrite that relied on a fact other than a proven one ends in `[fact: y guarded:2]`. As with an
initializer, the variable must be stable and the value must be free of traps.

O0126 reciprocal division asks no solver: a 32-bit division by a constant does
not finish within the budget and a 64-bit high product would need 128 bits.
It derives the divisor from the multiplier and the shift and checks an exact
certificate in `BigInteger` arithmetic, which is the proof (`validated-rule`);
its tests validate the rule exhaustively and with Z3 at 16 bits. It reports
through `RuleContext.Certify`, which, like a proof, publishes the application
only after the optimizer commits it.

O0103 proves loops that end early the same way: it unrolls the bit-scanning
loop symbolically into the chain of its passes' exit values (`c0 ? (c1 ? … : v1)
: v0`) and asks the prover to equate the final counter and shifted variable with
`TrailingZeroCount` or `LeadingZeroCount`, whose definitions test every bit
position. A loop that does not end for zero is proved only under the non-zero
fact a dominating `if (x == 0) return` or an enclosing `if (x != 0)` supplies.

O0104 de Bruijn bit scans read a constant table, which the frontends make of an
array nothing writes. A load from such a table is total when its index cannot
pass the table's end (a logical shift, a non-negative mask, or a conversion that
keeps the bound), and `IrShape.IsTrapFree` says so; the prover encodes the load
as the choice among the table's entries by the index. The one obligation covers
the multiply, the shift, the table and the zero case, which the replacement
keeps with a selection on `x == 0`; the rule's table check only names the first
wrong entry.

O0102 SWAR population count is recognition by proof: a structural gate (a final
fold at the root and the `0x55…`, `0x33…`, `0x0F…` mask families) selects the
candidate, and the proof against an independent bit-by-bit `PopCount` decides.
A refuted proof is reported as `not equivalent to PopCount`.

O0125 reads a wrapping shift-add or shift-subtract chain as a linear form `c · x`
modulo `2^w` and proves it against `Mul(x, c)`. The adapter encodes a
multiplication by a constant as the sum of the other operand shifted to the
constant's set bits (or the negation of that sum for `-c`), derived from the
constant alone: a bit-blasted 64-bit multiplier would take the solver seconds.

Translation validation (#2240) checks each rewrite as it happened, independently of the rule's own
proof. With `OptimizerOptions.ValidateRewrites`, `Optimizer.Run` and `IrPassPipeline.Run` hand each
function, before and after a rule application or a pass, to the host's `IRewriteValidator`.
`TranslationValidator` in `Polypiler.Core.Verification` walks the two sides in step. It encodes each
changed expression of a pure, loop-free region with the encoding of `SmtRecognitionProver`, substitutes
the values variables got earlier in the region, and takes the conditions of the enclosing branches as
preconditions. Z3 then decides the region under `ProofBudget.SolverWork`.

A refutation over the parameters of the function is `PLY0309`, with the smallest counterexample. Some
regions leave the rewrite with the evidence of its tests (`RewriteEvidence.Tested`):

- a refutation over an input the walk abstracted, such as a variable a loop writes, memory, a statement
  added or removed, or a fact assumed rather than proved;
- an unknown from the solver;
- an expression outside the encoding.

The test tiers turn validation on: `TranslationValidatorTests` runs over the prototype set. A release
leaves it off. Loops and memory are out of scope; validating them by bounded unrolling is a follow-up
with no issue filed yet.

Each solver query releases its native wrappers before closing the context. The
pinned Z3 binding's array parser retains temporary AST wrappers until collection,
so the integration loads assertions directly into the solver. The resource
regression runs repeated satisfiable and unsatisfiable queries in an isolated
process without managed collection, then forces finalization to check cleanup.

A pattern such as shifts/adds implementing multiplication may be recognized as a multiplication *candidate*. The optimizer may retain the original shift/add form when it is faster on 6502 or when the proof does not hold for the source's overflow and width behavior. Recognizing a permutation or a memcpy-like loop similarly does not authorize changing ordering or hardware effects.

## Two important flows

### JavaScript Cipher to C#

1. Import a pinned algorithm, its type annotations and the relevant known-answer vectors.
2. Reconstruct JavaScript bitwise coercions and typed-array semantics. Do not assume a JavaScript number is an arbitrary C# integer.
3. Infer fixed widths and values when sound; recognize bit manipulation and loop operations.
4. Emit the smallest necessary C# types and helpers.
5. Build the emitted C# under the requested runtime and compare results to the independently run JavaScript oracle.

### C# to DOS x86-16

1. Bind a supported C# algorithm and explicitly close its reachable runtime dependencies.
2. Monomorphize suitable generics, lower object features and cleanup, select compatible arithmetic and pointer representations.
3. Legalize to segmented near/far memory and DOS-compatible runtime operations.
4. Emit through the x86-16 backend **only** when all surviving operations are supported.
5. Execute in a DOS emulator and compare results, memory effects, errors and any promised timing constraints.

The x86-16 route is independent of the LLVM emitter: LLVM support does not imply an LLVM 16-bit DOS backend.

## Compilation result

Every invocation should produce a machine-readable manifest containing at least:

- Source identity, format, dialect, versions, hashes and chosen entry points.
- Target language, runtime, OS, architecture, ABI and toolchain versions.
- Resolved and unresolved dependencies, generated helpers, foreign libraries and licenses.
- Transformations with legality/proof status and conservative fallbacks.
- Build/run/oracle evidence, diagnostics and precise support tier.

See [verification](../quality/VERIFICATION.md) and the [normative CLI/manifest contract](../prd/04-roadmap-and-delivery.md#s10).

Related: [PRD and architecture index](../PRD.md#architecture-guides) · [IR](IR.md) · [semantic recovery](SEMANTIC-RECOVERY.md) · [targets](TARGETS.md).
