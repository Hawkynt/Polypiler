# Verification, diagnostics and release gates

**Status:** required quality strategy; no CI jobs or compiler behavior are claimed to exist yet. See [PRD §§6–7](../prd/03-behavior-and-testing.md), [§§22–24](../prd/06-recovery-acceptance-and-gates.md) and [§§31–33](../prd/09-interop-acceptance-and-execution.md).

A plausible generated source file is not evidence of successful transpilation. Polypiler should verify both the **semantic transformation** and the **actual artifact under its destination toolchain**.

## Evidence ladder

| State | Meaning | What must be recorded |
|---|---|---|
| planned | No usable implementation | Feature and milestone specification |
| experimental | Prototype exists | Known limitations and experimental tests |
| compiled | Generated output builds under the target compiler | Toolchain/version, logs and artifact hashes |
| executed | Destination artifact runs on test inputs | Inputs, outputs, exit status, effects |
| verified | Independent required oracles and semantic tests pass | Differential evidence, negative cases, proof assumptions |
| unsupported / blocked | Unsupported or not verifiable in chosen environment | Exact diagnostic and missing capability |

Do not elevate a language pair to "verified" because the parser completed, the file compiled, or a handful of sample inputs passed.

```mermaid
stateDiagram-v2
  [*] --> Planned
  Planned --> Experimental: usable prototype
  Experimental --> Compiled: real destination compiler accepts output
  Compiled --> Executed: artifact runs on specified inputs
  Executed --> Verified: independent oracles and required semantic tests pass
  Experimental --> Blocked: unavailable capability or oracle
  Compiled --> Blocked: unavailable capability or oracle
  Executed --> Blocked: verification cannot be established
  Blocked --> Experimental: prerequisite resolved and gates reevaluated
  note right of Verified
    Evidence applies only to the exact
    source subset and target profile.
    Proof timeout is not success.
  end note
```

## Test pyramid

1. **IR/model tests:** type checks, verifier failures, SSA/control-flow validity, memory effects, exceptional edges.
2. **Analysis tests:** ranges, known/demanded bits, congruences, dominance, alias/lifetime, loop dependences.
3. **Transformation tests:** before/after equivalence, positive and negative pattern recognition, structural invalidation.
4. **Lowering tests:** target types, packing, ABI classification, runtime helpers, native instruction semantics.
5. **Compiler/toolchain tests:** compile every supported sample with the real target compiler.
6. **Differential execution:** source oracle versus destination artifact, including return values, mutation, errors and external effects.
7. **Metamorphic/property/fuzz tests:** bit-width boundaries, shapes, random inputs and minimized failures.
8. **Performance tests:** reproducible comparisons; correctness is not optional in speed modes.

Use NUnit and the repository's prescribed non-fluent assertions for the .NET test suites; target fixtures may use native toolchain test frameworks.

## Example BDD scenarios

**JavaScript fixed-width result**

    Given a pinned Cipher JavaScript algorithm and official vectors
    When it is translated to C# for .NET 9
    Then the generated C# builds under the specified toolchain
    And the outputs match the independent JavaScript execution
    And the manifest identifies all generated helpers and licenses

**Unknown external call**

    Given a method invoking an unrecognized foreign symbol
    When the target environment cannot invoke or emulate that symbol
    Then translation fails with a precise unresolved-dependency diagnostic
    And the operation is not dropped or replaced by an arbitrary value

**Unsafe rewrite**

    Given a multiply-based bit routing candidate with input-dependent carries
    When a solver cannot prove equivalence
    Then the rewrite is not applied
    And the original legal representation is preserved or target legalization fails

**Foreign packed record**

    Given a five-byte packed C record
    When the target's native UDT inserts three bytes of padding
    Then the foreign call does not receive that padded UDT as if compatible
    And the backend uses a verified packed representation or explicit ABI bridge

**Inline ASM and device effects**

    Given recognized arithmetic instructions interleaved with a volatile device write
    When equivalent arithmetic is recovered
    Then arithmetic may be optimized where independent
    And the device write's value and observable ordering are retained

## What the verifier compares

Return values are insufficient when behavior can also be observed through memory, pointer identity, IO ports, DLL calls, errors, cleanup, exceptions, scheduling, output file formats and CPU flags. Define the observation contract per test; for hardware-dependent software, specify whether cycle timing is part of it.

- Integer arithmetic: exact widths, signedness and overflow.
- Floating arithmetic: precision, rounding steps, NaNs, infinities, signed zero and exceptional modes.
- Memory: permitted accesses, bounds, layout, aliasing, lifetime and copies.
- Runtime: call traces, exceptions, handler state, deterministic cleanup.
- Foreign ABI: layout oracles and actual compiled-library calls.
- Bit manipulation: exhaustive inputs for small widths and SMT bitvector proofs for feasible larger widths.
- Binary lifting: emulator-oracle comparisons and explicit CPU variant profiles.

A proof timeout, an unsatisfied target capability or a missing reference toolchain means **no verified claim**.

## Equivalence proofs

A rule hands its rewrite over as a `ProofObligation` (`Polypiler.Core.Verification.Proofs`): the before
and after fragments in the IR notation of `backlog/README.md` and ADR 0002 (`%r = Op.type[contract]
operand, operand`, `<w>` for the width), their inputs and preconditions. Two provers answer it through
one contract, `IEquivalenceProver.Prove(obligation, budget)`; only `Proved` lets the rewrite fire.

| Prover | Proof class | How | Gives up |
| --- | --- | --- | --- |
| `ExhaustiveProver` (#70) | `exhaustive-<n>bit` (`<w>` = 8) | every input combination, both sides evaluated by `IrInterpreter`, compared by bit pattern; the first counterexample in enumeration order (first input slowest) | more than `MaxInputBits` (24) input bits: `PLY0057` |
| `SmtBitvectorProver` (#71) | `smt-bitvector` (`<w>` = 16, 32, 64) | Z3 (NuGet `Microsoft.Z3`, pinned as `microsoft-z3` in `tooling/toolchains.lock`) decides `preconditions ∧ valid(before) ∧ (¬valid(after) ∨ before ≠ after)` in `QF_BV`; a model is re-evaluated by `IrInterpreter` before it counts | out of work (`rlimit`, counted the same on every machine), timeout or `unknown`: `PLY0055`, never a proof |

Equivalence is refinement: an input where a precondition is false or the before side is invalid (a
`[strict]` shift by the width or more, a zero divisor, a signed division with `ovf=trap` of the
smallest value by -1) is excluded; everywhere else the after side must be valid and give the same
bits. A counterexample is `PLY0056`; floating point, loads, stores, calls and unknown operations are
`PLY0062`. `ProofDiagnostics.ReportLine` writes the opt-report line (`<rule> <proof-class> proved <n>
cases` or `<rule> <proof-class> <verdict>: <detail>`); with `POLYPILER_PROOF_DUMP` set, every SMT query
is written as `<rule>-w<width>.smt2`, its header giving the verdict, the time and the work it took.
`ProofBudget` limits a solver proof by work (`SolverWork`, Z3's `rlimit`, one budget for all widths of an
obligation) and by time (`SolverTimeout`); the work decides, because it gives the same verdict on every
machine, and the time is a safety net. The proof classes are spec documents,
[`spec/verification/proofs/`](../../spec/verification/proofs/); the obligations of the tests are
`tests/fixtures/verify/exhaustive/` and `tests/fixtures/verify/smt/`.

## Verification chain

A translation crosses up to six boundaries, and each one is checked on its own, so that a claim can be
traced to the check behind it (#2239). The table names, per boundary, what the two sides must agree
on, the check that runs **today** and the evidence class that check gives. A check an issue only plans
is named under *Planned*, never as running.

The **evidence classes**, from weakest to strongest:

- `tested`: the two sides agree on a finite set of inputs (fixtures, vectors, random inputs with a fixed
  seed).
- `bounded-checked`: they agree on every input within a stated bound (every value of an 8- or 16-bit
  domain, every path up to an unrolling depth), by exhaustive enumeration or bounded model checking.
  The bound is part of the class and is reported with it.
- `proved`: they agree on every input, by a complete proof: an SMT proof of the obligation at every
  width it is used at, or exhaustive enumeration of the obligation's whole domain.

A round trip (source → IR → the same source, or target → lifted IR → source) is **secondary evidence
only**. It shows that nothing was lost in a representation, not that either side means what the source
means, so it never raises a boundary's class. A proof timeout, an `unknown` from the solver or a missing
toolchain gives no class at all, not `tested`. Such a rewrite keeps only the evidence its tests already
gave it, which is what `RewriteEvidence.Tested` records.

| Boundary | Compares | Check | Evidence class | Planned |
| --- | --- | --- | --- | --- |
| input→imported | the source run by its own runtime or an emulator against the imported IR run by `IrInterpreter`: returns, traps, output, memory at effects | the differential tests of each frontend (`JavaScriptDifferentialTests`, `PythonDifferentialTests`, `RustDifferentialTests`, `CppOracleDifferentialTests`, `VBScriptOracleTests`) and, for machine code, the instruction semantics against the SingleStepTests vectors (`SingleStepVectorTests`) and the py65 and x64 snippet oracles | tested | — |
| imported→recovered | each recognized operation against the code it replaces: result bits, traps, and that the replaced code had no effect besides its value | the rule's `ProofObligation`, answered by `ExhaustiveProver` at 8 bits and `SmtBitvectorProver` at 16, 32 and 64 bits; only `Proved` lets the rule fire | proved | the effects of a recovered operation of lifted code (flags, memory) through ADR 0016's accesses: #2216, #2224 |
| recovered→optimized | the optimized IR against the IR before the optimizer: returns, traps, the arrays a trap leaves behind | `RecognitionFixtureTests`: every function of the recognition fixtures, both modules in `IrInterpreter`, exhaustively over 8- and 16-bit inputs; edges and 10 000 random tuples where the inputs are wider (bound: up to 2^19 calls per case). Each changed expression of a pure, loop-free region is also checked by `TranslationValidator` (#2240) with Z3, over the prototype set in `TranslationValidatorTests`. Such a region is `proved` once the solver answers `unsat`; a refutation is `PLY0309` | bounded-checked | loops and memory, by bounded unrolling: no issue filed yet |
| optimized→legalized | an operation as the intrinsic the interpreter evaluates against the helper call legalization makes of it, and that call after the passes over the legalized module: value, or the kind of the trap | `HelperHarness` and the helper tests (`WideIntegerLegalizationTests`, `TrapLegalizationTests`), and the reference vectors of `spec/intrinsics/` (`ContractConformanceTests`) | tested | — |
| legalized→artefact | the generated file under the destination's real toolchain against the legalized IR: compiles with warnings as errors, returns, output, exit status | the backend tests that build each output with the profile's toolchain (C# against the reference assemblies of its framework, `node`, `javac`, `rustc`, …) and run it on the fixture inputs | tested | — |
| end to end | the source's own harness and vectors against the artefact, through the cross-language runner | `layer-corpus`: each registered pair translated, built, run on the fixture's vectors and held to the manifest state `verified`; the acceptance scenarios tagged `@translation` | tested | — |

**What a boundary compares** is the compatibility contract of the translation ([ADR
0014](../adr/0014-compatibility-contract.md)), not a fixed list: returns, memory, aliasing, exceptions and
traps, termination, ordered I/O, synchronization, floating-point precision, flags and ABI where the
contract keeps them, and timing only where it is promised. A boundary whose check does not compare a
dimension the contract keeps gives no class for that dimension.

**Fields of the manifest and the capability report** (PRD §10.2, #2241):

- the manifest's `chain` lists the boundaries the translation crossed, in the order of the chain, each
  with the check behind it and its class:
  `{ "boundary": "recovered-optimized", "check": "RecognitionFixtureTests", "evidenceClass": "bounded-checked", "bound": "every input of 8 and 16 bits; …" }`.
  `boundary` is one of `input-imported`, `imported-recovered`, `recovered-optimized`,
  `optimized-legalized`, `legalized-artefact` and `end-to-end`. `evidenceClass` is one of `tested`,
  `bounded-checked` and `proved`. `bound` states the bound of a `bounded-checked` entry and is `null`
  otherwise. `VerificationChain` holds the table above in code, and a test keeps the two equal.
  `imported-recovered` is crossed only by code lifted from machine code, `recovered-optimized` only
  when the optimizer changed something; the other four always. An entry names the check that covers
  the boundary for the pipeline, not a run of that check on this output: what this output was run
  and compared on is its `state`.
- the manifest's `functions` gives each function of the output its rung of the fallback ladder,
  `fallbackRung`: `native`, `recovered` (lifted from machine code), `synthesized` (it reaches an
  implementation legalization bound from the runtime library, [ADR 0301](../adr/0301-runtime-synthesis.md)),
  `emulated` or `interpreted`. The rung is read from what the stages did, never from the backend's
  name; no stage emulates or interprets yet.
- the capability report gives each pair `evidenceClass`, the weakest class of the chains of its
  evidence manifests, because a translation is only as strong as its weakest boundary, and
  `fallbackRung`, the weakest rung of their functions, so an emulated function is never reported as
  native. `polypiler capabilities` prints both ([cli/capabilities.md](../cli/capabilities.md)).

## CI and PR requirements

- Documentation-only changes: link/structure review and consistency with the PRD; no fictitious build or test claims.
- Code changes: `dotnet build` and `dotnet test`, required coverage for service/logic code, toolchain-specific jobs and negative tests.
- Performance changes: reproducible benchmark methodology and correctness baseline.
- Every PR: summary, why, test evidence, limitations and at least one human reviewer before merge.
- No direct push to `main`; keep linear history and use branch protection where available.
- Publish generated packages only when authorized and their licenses/dependencies are verified.

## Operational rule

The compiler should emit a machine-readable report for every rejected or accepted transformation: source location, rule, preconditions, facts, proof outcome, target requirement and fallback. Unsupported is a **successful diagnostic outcome**, not a license to generate wrong code.

Related: [PRD and architecture index](../PRD.md#architecture-guides) · [pipeline](../architecture/PIPELINE.md) · [IR](../architecture/IR.md) · [walkthroughs](../architecture/WALKTHROUGHS.md).
