# ADR 1001 — An LR engine beside the PEG generator

Area: languages

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-02 |
| Issue | [#1676](https://github.com/Hawkynt/Polypiler/issues/1676), sub-issue of [#1580](https://github.com/Hawkynt/Polypiler/issues/1580); the speed work [#1701](https://github.com/Hawkynt/Polypiler/issues/1701) |
| Amends | [ADR 1000](1000-grammar-described-frontends.md) decision 1: a grammar may be an LR grammar |

## Question

[ADR 1000](1000-grammar-described-frontends.md) generates every frontend from a PEG grammar. Perl's
generated parser missed the cost bound by an order of magnitude (21.7× cold, 32–38× warm, 433 verdict
differences, #1616), and the question was whether a deterministic LR engine - LALR(1) or minimal LR(1)
tables, GLR only where a conflict is left, a lexer whose mode the parser's state decides - reads such
a language better than a PEG parser does, and when it should be chosen over one.

While the spike ran, the cause of Perl's PEG cost was found elsewhere: backtracking, memo-key churn and
the seam between two lexer modes, not the PEG runtime, which runs Python's generated parser at
0.76–0.88× its hand parser. The hand Perl parser was LL(1) and never backtracked; a committed descent
written in `perl.pgram` was done separately. The question became the general one: LR or committed
PEG, measured on the same grammars against the same hand parsers. The committed descent landed first
(#1686): Perl's frontend is now the parser generated from `perl.pgram`, at 1.26× cold and 1.25–1.31×
warm of the hand parser with no difference, and the hand parser is gone. The LR parser is measured
against that frontend.

## What was built

- **The table builder** (`Polypiler.Core.Syntax.Generator/Lr`): a subset of Bison's `.y` format read as it
  is - tokens with types, `%type`, the four precedence declarations, `%prec`, `%expect`,
  `%glr-parser`, `%dprec`, several start tokens, mid-rule actions, `$$ $n $name @$ @n` - built into
  LALR(1), Pager's minimal LR(1) (weak compatibility) or canonical LR(1) tables, with Bison's
  precedence resolution and default reductions only in consistent states. The tables are comb-packed
  and emitted with the actions into a `*.g.cs` that the build step of ADR 1000 generates when the
  project compiles (#1691), as it does a `.pgram`'s. Rung 3 of the sourcing ladder: the construction
  is the textbook's (Aho, Lam, Sethi, Ullman; Pager 1977; Bison's manual), and no licence-compatible
  C# generator runs inside this toolchain.
- **The runtime** (`LrParser` in `Polypiler.Core.Syntax`): array stacks, a lexer callback that is
  told the state (`Lex(state)`, `Accepts(state, terminal)`), Bison's lookahead correction as
  `Shifts(terminal)`, locations, nested parses, and a graph-structured stack with deferred actions
  where a `%glr-parser` grammar leaves a conflict. Unit tests run the classic grammars: a calculator
  with precedence, the dangling else, a GLR declaration/expression ambiguity decided by `%dprec`.
- **Perl** (`Polypiler.Core.Frontends.Perl/Syntax/perl.y`, `PerlLrParser`).
  - **Source.** The grammar writes perly.y's structure anew. That is rung 2: perly.y is
    GPL-1.0-or-later OR Artistic-1.0-Perl, so the grammar's header records it and no notice ships.
    perlop's precedence table is copied exactly.
  - **Size.** 109 terminals, 216 productions and 422 LALR states. 677 conflicts are resolved by
    precedence and none are left.
  - **Scope.** Statements and expressions only.
  - **Leaves.** Some leaves are read by scanning the text, as perl's toke.c reads them: identifiers
    after `sub`, `package` and `->`, prototypes, attributes, a block guessed against a hash, and a
    handle after `print`. The lexer reads them with `PerlLrParser`'s own routines, kept from the former
    hand parser.
  - **Lexer.** `PerlLrParser` is standalone and shares the frontend's `PerlLexer` unchanged. The lexer
    is in term mode exactly when the state takes a term.
  - **Words.** Words are classified into perly.y's token classes (`LSTOP`, `UNIOP`, `FUNCPAREN`,
    `PRINTOP`, `SORTOP`, `BLOCKSUB`, `METHOD`, …) on the token as it is read.
  - **Scopes.** Scopes, declarations and pragmas run in the reductions. A lookup or a declaration the
    lexer meets waits for its reduction, because the lexer reads a token ahead of a reduction that
    closes a scope (`for … { } my $x`).
- **Go's expressions**, a second grammar small enough to read whole: `goexpr.y` and `goexpr.pgram`
  (a committed descent: a level of binary operators is its operand and a loop of operator and operand)
  beside a precedence-climbing parser written by hand, over the same scanner, into the same nodes.

## Measurements

**Perl.**
- **Timing.** `polypiler-tooling bench parsers --language perl` ran on the bench corpus of #1616 (6395
  files, 65.4 MiB). Each run is one process: a cold round, then warm rounds. The machine was loaded
  (load average 15–25), so the table counts the process's CPU time (`cpuMilliseconds`), not the wall
  clock.
- **Cold rounds are order-sensitive.** The parser that runs first in a process pays the JIT of the
  shared lexer and the runtime. The cold figure compares each parser when it ran first; run second, LR
  cost 0.56× of the PEG.
- **Tree comparison.** `PerlLrTests.OnACorpus_TheLrEngineIsMeasured`, with `POLYPILER_PERL_CORPUS`
  naming the corpus, compares every node, property, line, lexical and pad slot of the frontend's tree,
  and its constants.

| Parser | Cold CPU (run first) | Warm CPU (5 rounds, two runs) | Allocated a round | Ratio to the frontend | Verdict differences | Tree differences |
| --- | --- | --- | --- | --- | --- | --- |
| committed PEG (`perl.pgram`, `PerlGrammarParser`, the frontend) | 9465 ms | 5170–5899 ms | 2859–2887 MiB | 1 | — | — |
| LR (`perl.y`, LALR, `PerlLrParser`) | 12578 ms | 3807–4745 ms | 2524 MiB | **1.33× cold, 0.69–0.87× warm, 0.87–0.88× allocated** | **0** | **0** |

The LR parser accepts the same 5677 of 6395 files as the frontend and builds the same tree for each of
them. Of the 718 files refused, both parsers give the same verdict (invalid or unsupported) on the same
line. 12 messages are worded differently: Bison's `unexpected X` where the frontend names what it
expected.

The same outcome holds for the fixtures' recorded trees and for every Perl source of the other Perl
tests, read as a program and as an expression (`PerlLrTests`).

Before #1686 the same LR parser was measured against the hand parser: 1.07–1.09× warm, 0.78× cold
(run second), 1.03× allocated. The PEG then was the backtracking `perl.pgram`, at 23× cold, 33–34× warm
and 461 verdict differences. The committed PEG's 1.25–1.31× of the hand parser replaces that row.

Go's expressions: `GoExprTests.TheParsers_AreMeasured`, 40000 random expressions (seed 1676), one
cold round and eleven warm; the three parsers build the same trees on a thousand-line corpus and refuse
the same inputs.

| Parser | Cold | Warm minimum | Warm median | Allocated a round |
| --- | --- | --- | --- | --- |
| hand (precedence climbing) | 302 ms | 50 ms | 92 ms | 62.3 MiB |
| LR (`goexpr.y`, LALR) | 219 ms | 77 ms | 126 ms | 62.8 MiB |
| committed PEG (`goexpr.pgram`) | 325 ms | 85 ms | 148 ms | 127.7 MiB |

On a grammar a precedence climber reads in a few lines, both generated parsers stay within ADR 1000's
2×: LR at 1.4–1.5× warm, the committed PEG at 1.6–1.7× with twice the allocation (its loops build a
list of pending operators that a fold turns into the tree; the LR stack holds them). The machine was
shared; the warm medians spread by ±30 %.

## The speed work (#1701)

The owner's target is a generated parser at most 1.0× of the hand-written one, cold and warm. The LR
runtime and generator were reworked against it:

- **Chain rules.** A goto into a state whose only action reduces a unit production without an action
  (`expr: unary`, `unary: primary`) goes on to that production's goto. The generator does it when it
  packs the goto columns, so the parse never visits those states. A GLR grammar keeps every state.
- **One stack of slots.** The state, value and location of an entry are one struct, not three arrays.
  A push is one bounds check and one cache line, and storing a value is a plain store, without the
  covariance check of an `object[]` element.
- **The loop.** The tables, the stack and its top are locals; the top is written back only before a
  call into the hand-written half. The action and goto lookups and the reduction are inline.
- **The actions.** They are the arms of one switch in the generated `Reduce`, a call fewer per
  reduction than one method each. A/B on Perl: 2–3 % less CPU cold, 1–2 % warm.
- **LAC.** `Shifts` answers from the top state when it shifts or refuses the terminal. It copies the
  states only when it has a reduction to simulate.
- **Perl's host.** A comma list the reductions built is handed to its list operator, not copied
  (20 MiB less a round).

Measured on the same loaded machine (load average 20–37) in thread or process CPU time, against the hand
parsers. Go's parsers run in one process, interleaved round by round, and each round's ratio sees the
same load. The Perl hand parser is the one #1686 deleted, built from 9a2a2087 with the same bench, and it
runs at the same time as the LR bench, so both see the same load.

| Grammar | Before #1701 | After, warm | After, cold | The floor under it |
| --- | --- | --- | --- | --- |
| Go expressions (60 rounds) | 1.76× warm | **1.26–1.27×** the hand climber (median round, two runs) | **0.77–1.11×** (each its own process: hand 367–389 ms, LR 300–408 ms CPU) | the scanner alone: 0.77× |
| Perl (6395 files, four paired runs) | 1.07–1.09× warm (#1676) | **1.05×** (rounds 0.97–1.16×) | **1.05–1.10×** | the shared lexer and the GC |

**The target is not reached, and these are the floors as measured.**

- **Go expressions.** The hand climber parses at a quarter of its time over the scanner: a call per
  operand and a loop per level, everything in registers. The LR parser makes 2.3 steps a token (645,857
  tokens: 818,027 reductions, 553,165 of them with an action, and 1,024,119 action lookups). Each step
  reads a state from memory, and each reduction stores its value through the write barrier. That is
  2.2× the climber's parsing work, about 1.26–1.27× in all.
  - **What is left.** Getting below that takes a direct-coded parser: recursive ascent, with the state
    in the program counter and the values in locals. It would give up the lexer's `Accepts(state)`,
    `Shifts`, nested parses on the shared stack and GLR in the same shape, which Perl needs.
- **Perl.** The engine itself is about a tenth of the CPU time: in a profile of the bench, `Parse` and
  `Reduce` are 3–4 % of the samples and the GC more than half. The rest is the lexer, the string
  interpolation and the tree, which both parsers share. The LR parser allocates 2.6 % more than the hand
  parser did (2503 against 2440 MiB a round).
- **The noise.** Single runs spread from 2.6 to 4.7 s warm for the same parser, so a difference under
  5 % is not established by one pair.

## Decision

1. **The LR engine stays, beside the PEG generator.** A grammar may be a `.y`; the toolchain reads,
   generates and checks it as it does a `.pgram`. ADR 1000's gate - at most 2× the parser it replaces,
   no verdict difference - applies unchanged.
2. **LR is preferable to committed PEG where** the language is written as an operator-precedence
   grammar with a lexer that must know the parser's context: the precedence table is the grammar
   (perlop's table is copied, not rewritten into fourteen levels of rules), the state answers the
   lexer's question - term or operator, block or hash, insert a `;` before `}` - without hooks or a
   second token journal, and nothing is ever re-read, so a lexer with side effects (here-documents,
   declarations, pragmas) is driven once. Perl is that language, and so are the others whose
   reference parser is a yacc grammar over a stateful lexer (awk, the shells' arithmetic, C's typedef
   names, Ruby).
3. **Committed PEG stays the default** where a grammar description already exists in pegen's format
   (Python), where a language's reference is a recursive descent (Go, Rust, Kotlin, C++ with its
   scans), and where a dialect overlay is the point (Visual Basic, VBScript): PEG's ordered choice,
   lookahead and overlays have no LR counterpart without restating the grammar, and a committed
   descent costs the same as the LR tables (the Go expressions above).
4. **Perl keeps one engine, the committed PEG.**
   - **The gap.** Warm, LR costs 0.69–0.87× of the frontend: roughly the step from 1.25× to 1.07× of
     the former hand parser. Cold, it costs 1.33×.
   - **The verdict.** That gap is not worth a second production engine for Perl. `perl.pgram` covers
     the whole subset; `perl.y` covers statements and expressions and leans on routines kept from the
     hand parser for the rest. Two Perl grammars that must agree on every tree would double every
     change to the language.
   - **What `perl.y` stays.** It remains in the tree as the LR engine's proving grammar, measured
     beside the frontend by the bench (`lr`) and by the corpus comparison.
   - **When to revisit.** The owner's target is that a generated parser costs at most 1.0× of the
     hand-written one, cold and warm. After #1701, LR costs 1.05× warm and 1.05–1.10× cold of the former
     hand parser. That is short of the target but under the committed PEG's 1.25–1.31×. Perl is
     reopened if a direct-coded LR parser, or the shared lexer, closes the last 5–10 % while the
     committed PEG cannot. `perl.y` would then have to grow to the frontend's whole subset first.
   - **Other frontends.** No other frontend changes engine.

## Consequences

- `Polypiler.Core.Syntax` holds two runtimes, `ParserBase` (PEG) and `LrParser` (LR, GLR at
  conflicts); `polypiler-tooling grammar` and the source generator of the build read both formats.
- A grammar chooses its engine by its format; `docs/architecture/GRAMMARS.md` documents the `.y`
  subset.
- An LR grammar's hand-written half owns the lexer's classification; the deferred lookups of
  `PerlLrParser` are the pattern for any language that declares names while it parses.
- `bench parsers` records each round's process CPU time beside the wall clock.
