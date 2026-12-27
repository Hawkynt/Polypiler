# ADR 0304 — Equality saturation: an egg-style e-graph per pure region, the recognizers as its appliers, extraction by the profile's cost

Area: optimization

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#2228](https://github.com/Hawkynt/Polypiler/issues/2228), part of [#2227](https://github.com/Hawkynt/Polypiler/issues/2227) |
| Decides | the engine of [#2229](https://github.com/Hawkynt/Polypiler/issues/2229) (O0602), and how [PRD §19.4](../prd/05-semantics-and-recovery.md#s19-4) "pure-expression e-graphs with limited extraction budgets" is built |
| Evidence | [docs/adr/evidence/0304](evidence/0304/), prototypes on the branch `2228-egraph-prototypes` (not merged) |

## Question

The optimizer rewrites greedily: a rule of the `Rules` stage that proves a rewrite commits to it, and
the next rule sees only the result. Which rewrite pays off depends on the target — `x * 15` is a
multiply on a modern CPU and `(x << 4) - x` on a 6502 — and on the rewrites that come after it. Should
Polypiler keep every proven form in an e-graph and pick the cheapest by `ICostModel`, and if so with
which design: a full egg-style e-graph with rebuilding, Cranelift's acyclic e-graph (aegraph), or no
e-graph at all — within the deterministic work budgets of [PIPELINE.md](../architecture/PIPELINE.md)?

## What was measured

Both designs were written as prototypes in C# over the tree IR (`prototypes/egraph` on the branch
`2228-egraph-prototypes`), from the egg paper (Willsey et al., POPL 2021) and Cranelift's `egraph`
module, and fed the same rules:

- [O0001](../optimizations/O0001-constant-folding.md) constant folding, as a folding applier;
- [O0100](../optimizations/O0100-rotate-recognition.md) rotates: `(x << k) | (x >> (w−k))` with `|`, `^`
  or `+`, and rotate-left ↔ rotate-right;
- [O0102](../optimizations/O0102-popcount-swar-recognition.md) the 32-bit SWAR population count;
- [O0125](../optimizations/O0125-shift-add-multiply-recognition.md) shift ↔ multiply, distribution over
  `+` and `−`, `x + x`, `x·c ± x`;
- commutativity and associativity of `+`, `·`, `&`, `|`, `^`, measured with and without.

A region is a maximal straight-line run of a function in which a local assigned from a pure integer
expression is substituted forward; its roots are the returned, stored, tested and indexed values and
the locals still read later. Everything else is an opaque leaf. Each function has the budget of
PIPELINE.md, 64 work units per node plus 10 000; a work unit is one node a matcher looks at, never
time. Both engines extract the cheapest form under the Balanced objective (4 · latency + size) of a
profile: [wide.yaml and narrow.yaml](../../tests/fixtures/optimize/cost/) and a third,
[slowmul.yaml](evidence/0304/slowmul.yaml), in which multiplication is an expensive helper as on a
CPU without a multiplier (its numbers are invented for the comparison; #2201 brings the real ones).
The baseline is today's optimizer, the greedy fixpoint with the recognizers proof-gated by Z3.

Fixtures: the 24 prototype fixtures, `recognize/RecognizeRotate`, `RecognizePopCountSwar`,
`RecognizeMultiply`, `bits/XxHash32` and `bits/SipHash24`. Every extracted form was run against the
input by `IrInterpreter` on 16 inputs per root; each run was repeated 20 times and the extraction
hashed.

## Results

Full tables: [saturation](evidence/0304/saturation.md) (nodes, classes, work units, stop reason,
hashes, mismatches per fixture and engine), [extraction cost](evidence/0304/extraction-cost.md),
[recognized forms](evidence/0304/recognized-forms.md), [budget boundary](evidence/0304/budget-boundary.md),
[algebra](evidence/0304/algebra.md).

1. **Both engines are deterministic and sound.** One hash over 20 runs for every fixture and engine;
   no `IrInterpreter` mismatch anywhere.
2. **The aegraph is 2.5–6× cheaper and finds less.** Work units, egg-style against aegraph: Operators
   20 082 / 6 623, OperatorsWide 40 125 / 15 505, RecognizeMultiply 20 279 / 3 015, PopCountSwar
   52 158 / 12 207. It applies a rewrite when a node is inserted and never revisits it when an operand
   later turns out equal to something else, so chains of rewrites stop after the first step:

   | Fixture (profile) | Original | Greedy | egg-style | aegraph |
   | --- | ---: | ---: | ---: | ---: |
   | RecognizeMultiply (wide) | 300 | 160 | **150** | 300 |
   | RecognizeMultiply (slowmul) | 300 | 3 007 | **290** | 300 |
   | SipHash24 (slowmul) | 691 | 691 | **370** | 691 |
   | StatementsWide (slowmul) | 1 312 | 1 312 | **991** | 1 312 |
   | XxHash32 (narrow) | 550 | 550 | **490** | 490 |
   | Library (narrow) | 195 | 195 | **165** | 165 |
   | Tables (wide) | 260 | 235 | **225** | 225 |

3. **Greedy rules lose where the best form depends on the profile.** O0125 turns shifts into
   multiplies whatever they cost; with an expensive multiply RecognizeMultiply goes from 300 to 3 007,
   ten times worse than the input. Extraction never chooses a form dearer than one it holds, and the
   input is always among them.
4. **Pattern rules lose to the semantic recognizers.** On RecognizeRotate (greedy 440, egg-style 775)
   and RecognizePopCountSwar (greedy 640, egg-style 1 260) the greedy recognizers win: they recognize
   by the weighted bits of an expression, through conversions and widened operands, and prove the
   candidate with Z3; a syntactic pattern sees only the shapes written into it (14 rotates against 6,
   6 population counts against 2).
5. **Commutativity and associativity cost 2.6–8× the work for 0–12 % of cost:** RecognizeRotate
   20 289 / 7 777 work for 775 / 800, RecognizeMultiply 20 222 / 5 819 for 150 / 170, PopCountSwar
   51 931 / 6 414 for no gain, XxHash32 18 833 / 3 723 for 440 / 450.
6. **The budget holds and degrades gracefully.** With the standard budget every fixture saturates but
   three (Library, XxHash32 and SipHash24 stop on the budget with algebra on, and still extract the
   best form of the table above). On the largest fixture a budget of 2 000 stops both engines in every
   function, a budget of 79 632 or 50 000 000 saturates; the extracted cost is 1 260 in all three
   cases, because every union made before the stop is valid. (The work column sums all functions, the
   budget applies per function.)

## Decision

**Option 1: an egg-style e-graph with rebuilding, one per maximal pure expression region, run in the
`Rules` stage after the single-rule fixpoint, extracting by the profile's `ICostModel`.** O0602
(#2229) builds it as follows.

1. **Engine.** Union-find, hash-consing and deferred rebuilding (egg), converted from
   `egraphs-good/egg` (MIT) under rung 1 with its notice. Classes are kept in ordered maps, the
   smaller id stays the root of a union, matches are applied in class, node and rule order; no
   iteration depends on hashing, so a translation extracts the same form on every machine.
2. **Regions.** A maximal region of pure operations (no effect per #2216, no trap unless every form of
   it traps the same way). Loads, calls with effects and checked operations are leaves; the counter
   example of #2229 (checked multiplication must not become a wrapping shift) is a leaf by
   construction.
3. **Rewrites.** Two kinds of applier: the registered proven rules as patterns, each carrying its
   proof class; and the semantic recognizers (O0100, O0102, O0125 and later ones) as appliers that
   are offered a class, propose a candidate and add it only once the prover has proved it equal, as
   they do today. The recognizers are not rewritten as patterns: result 4 shows that they find what
   patterns miss.
4. **Algebra.** Commutativity and associativity are rules like any other, bounded by the budget; they
   are what lets a later rule see `a + b` as `b + a`, and result 6 shows the budget contains them.
5. **Budget.** The existing per-function budget of the stage, counted in nodes looked at. The engine
   stops at saturation, at the budget, at 10 000 e-nodes per region or after 30 iterations, whichever
   comes first, and extracts from the graph as it stands; a region stopped early reports
   [PLY0352](../errors/PLY0352.md) with the remark detail `budget`, else `saturated`.
6. **Extraction.** Bottom-up, the cheapest node per class under the objective of the profile; ties go
   to the smaller node key, so the choice is deterministic. Because the e-graph runs after the greedy
   fixpoint, the greedy result is in the graph and extraction is never worse than today. Where the
   choice depends on facts known only at selection, the candidates leave as an `IrAlternative`
   (#2194) for #2195.
7. **Proof class.** The union of the proof classes of the applied rewrites; extraction adds none.

## Consequences

- #2229 is specified by this record and stays blocked by #2194 and #2201 only.
- The recognizers get a second entry point (offered an e-class, return a candidate), beside their
  greedy use; a recognizer must not assume it sees the only form of its input.
- A rule added to the catalogue becomes a rewrite of the e-graph without phase ordering against the
  others; the order of the greedy fixpoint matters less as rules grow (35 of 294 implemented).
- Work grows with the region: the budget, not the engine, bounds compile time, and the stop is
  reported.

## As implemented (#2229)

- **Regions.** A region is a maximal expression tree within one statement whose nodes are wrapping
  integer operations of 32 or 64 bits (`+ - · & | ^`, shifts, negation, complement, a wrapping
  conversion, rotates, population count) over constants and locals. It is stricter than decision 2:
  every operation that can trap - checked arithmetic, division, remainder - ends the region, so no
  extracted form can trap where the region did not. Values are not substituted forward across
  statements: writing a region that spans statements back needs the DIR of #2212.
- **Recognizers.** A recognizer is offered a class as one expression, its operand classes shown by
  their first node to six levels and below that as locals standing for the class; it is offered each
  shown form once. The forms it proves are added with its own proof class.
- **Replacement.** A region is replaced only where its cheapest form costs less, and keeps the region
  as the original part of an `IrAlternative` (ADR 0400).
- **Stop.** A function with a region stopped at a limit is reported as PLY0352 for the stage
  `saturation`, whose message says the regions keep the cheapest form found so far.
- **Verification.** The identities are checked for every 16-bit low part and 32 768 random values at
  32 and 64 bits against an evaluator of their own, and the fixtures of `recognize/` and `bits/`
  compute the same with and without O0602 on both test profiles. The test profiles `narrow` and `wide`
  price the 32-bit multiplication (a helper call on `narrow`, native on `wide`); before, both priced
  it at the default and the profile dependence of the issue could not show.
- **Reach.** `translate` passes no cost model yet, so O0602 runs only where the optimizer is given
  one; #2323 brings the measured profiles of #2201 to the command line.

## Rejected alternatives

- **Cranelift's acyclic e-graph.** Cheaper (result 2) and deterministic, but it misses every
  multi-step rewrite, and multi-step rewrites are what the profile-dependent forms are made of:
  RecognizeMultiply, SipHash24 and StatementsWide stay at the input's cost. Its strength, building the
  graph during one pass of a compiler without a separate fixpoint, matters less in a compiler whose
  budget is already counted per function.
- **No e-graph: more greedy rules, plus the alternative node of #2194.** Cost-blind commitment makes
  a correct rule a pessimization on another target (result 3, ten times the cost), and every added
  rule adds phase-ordering losses. The alternative node keeps one alternative per recognized
  operation, not the combinations of several rewrites.
- **Pattern versions of the recognizers.** Simpler to feed an e-graph, but they lose half the
  recognized forms (result 4).
- **Algebra off.** Saves 2.6–8× work but loses up to 12 % of cost where a later rule needs an operand
  order; the budget already bounds it.
- **Extraction by integer programming (DAG-optimal).** Bottom-up tree extraction already reached the
  costs above; an ILP solver would add a nondeterministic-time dependency for gains not yet measured.
  It can be revisited with the real cost profiles of #2201.
