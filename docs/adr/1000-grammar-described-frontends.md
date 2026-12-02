# ADR 1000 — Grammar-described frontends

Area: languages

| | |
| --- | --- |
| Status | accepted; the runtime, the generator and eight frontends generated — see [grammars](../architecture/GRAMMARS.md) |
| Index | [decision records](README.md) |
| Date | 2026-11-28 |
| Revised | 2026-11-29 — decision 6 retracts its Batch and C++ exemptions; Batch, C++ and Kotlin join the migrations ([#1642](https://github.com/Hawkynt/Polypiler/issues/1642)) |
| Revised | 2026-12-02 — decision 6 retracts the parser-library keeps: the parse of every frontend is its grammar, whether it replaces hand-written code or a parser library; C#, JavaScript, C, TypeScript, Java and the x86 assembler text frontend join the migrations and the engines become oracles ([#1678](https://github.com/Hawkynt/Polypiler/issues/1678)) |
| Issue | [#1578](https://github.com/Hawkynt/Polypiler/issues/1578) |
| Evidence | [`evidence/1000`](evidence/1000): the spike's generator, grammar, harnesses and recorded output |
| Implemented by | epic [#1580](https://github.com/Hawkynt/Polypiler/issues/1580) |

## Question

Should the frontends' lexers and parsers be generated from grammar descriptions, so that a new
language version or dialect is a grammar change, the parser stays reviewable against its
specification and the frontend works on a typed tree as early as possible? With which generator, and
what becomes of the parsers written by hand?

## What exists

Two frontends use the reference compiler's own parser: C# and VB.NET (Roslyn, MIT). JavaScript uses
Acornima (BSD-3-Clause, a port of acorn). Every other frontend has its own, and the best of them
are conversions of the reference implementation, rule by rule, measured against it:

| Frontend | Parser | Lines | Measured against |
| --- | --- | --- | --- |
| Python | `Syntax/PyLexer.cs`, `PyParser*.cs`: CPython's pegen parser converted from `Grammar/python.gram` | ~7,000 | CPython: 1870 files × 7 versions and 84068 snippets, 0 disagreements (#1560) |
| Go | `Syntax/GoScanner.cs`, `GoParser.cs`: `go/scanner` and `go/parser` converted | 2,270 | `go/parser`: 11494 files, 0 disagreements (#1557) |
| Perl | `Syntax/PerlLexer.cs`, `PerlParser*.cs` | 3,700 | perl (#1563) |
| Rust | `Syntax/Lexer.cs`, `Parser.cs` | 2,370 | — |
| Classic Visual Basic | `Parsing/VbaParser.cs` | 1,170 | LibreOffice Basic (ADR 2600) |
| VBScript | `Parsing/VBScriptLexer.cs`, `VBScriptParser.cs` | 1,190 | — |
| C++ | `Syntax/CppTokens.cs`, `CppParser.cs` (a subset) | 1,540 | — |
| Batch | `BatchFrontend.Parser.cs` | 640 | the DOS command oracle |

A hand conversion is exact but has to be redone by hand for each new language version, and every
dialect is an `if` in the code rather than a difference between two grammars.

## Grammar descriptions by language

The licence decides the rung of the sourcing ladder (AGENTS.md): rung 1 may be converted, rung 2
only read as a specification; constants and keyword tables are copied on every rung.

| Language | Normative grammar | Other grammar descriptions (licence) | Rung of the best one |
| --- | --- | --- | --- |
| C# | ECMA-334 grammar; Roslyn's `csharp.srl` grammar-kit description (MIT) | grammars-v4 `csharp/v7` (MIT), `v6` (EPL-1.0), `v8-spec` (no notice) | 1 (#1680); Roslyn stays the binder and the oracle |
| VB.NET | Roslyn (MIT) | — | keep Roslyn — no grammar ordered; the only library keep after #1678 |
| JavaScript | ECMA-262 grammar | grammars-v4 `javascript` (MIT), acorn (MIT) | 1 (#1679); Acornima stays the oracle |
| TypeScript | none (the specification is retired); `parser.ts` of the compiler (Apache-2.0, structure reference) | grammars-v4 `typescript` (MIT), tree-sitter-typescript (MIT) | 1 (#1682, an overlay of the JavaScript grammar) |
| Python | `Grammar/python.gram`, PEG, the parser CPython is generated from (PSF-2.0) | grammars-v4 `python3_14` (MIT) | 1, normative |
| Rust | the Reference's grammar notation (MIT/Apache-2.0) | grammars-v4 `rust` (MIT), tree-sitter-rust (MIT) | 1 |
| Go | the specification's EBNF (code BSD-3-Clause); `go/parser` (BSD-3-Clause) | grammars-v4 `golang` (BSD) | 1, normative |
| Kotlin | the ANTLR grammar of the Kotlin specification (Apache-2.0) | grammars-v4 `kotlin` (derived from it) | 1, normative |
| Perl | none: `perly.y` and `toke.c` are the language (GPL-1.0-or-later or Artistic-1.0) | tree-sitter-perl (MIT); grammars-v4 has none | 2 for perl, 1 for tree-sitter-perl |
| PHP | `zend_language_parser.y` (PHP-3.01) | grammars-v4 `php` (MIT), tree-sitter-php (MIT) | 1 (MIT grammars), 2 for php-src |
| VBA, VB6 | [MS-VBAL] grammar in ABNF (Open Specification Promise) | grammars-v4 `vba/vba7_1` (MIT), `vb6` (MIT), `vba/vba6` (GPL-3.0, rung 2) | 3, normative |
| VBScript | none published; Microsoft's language reference | — | 3 (an overlay of the VB grammar) |
| Batch | none normative: the command forms are documented (the cmd and `COMMAND.COM` references); `cmd.exe` parses in phases (percent expansion, delayed expansion, special characters) — phase work for the token source, as Perl's context-sensitivity is (#1644) | — | 3 |
| x86 assembler text | none: the NASM documentation's syntax of directives and Intel operands is normative for the accepted subset; the Intel SDM's tables decide mnemonic and operand legality (copied, not re-derived); nasm is the oracle (#1684) | — | 3 |
| C | ISO C Annex A | grammars-v4 `c` (BSD); this repository's `cpp.pgram` as the neighbour (#1681) | 3 |
| C++ | ISO C++ Annex A, ambiguous without name lookup; the supported subset refuses what needs lookup, and that boundary is the grammar's predicates (#1645) | grammars-v4 `cpp` 14/20/23 (MIT) | 1 for the subset |
| Java (source) | JLS chapter 19 | grammars-v4 `java/java20` (MIT) | 3 (#1683); javac is the oracle |
| Lua | the manual's §9, complete syntax in EBNF (MIT) | grammars-v4 `lua` (MIT) | 1, normative |

grammars-v4 was read at `antlr/grammars-v4@5ed230f528feb62b45e17880d9fb0af8ca2ef7c9`; every licence is
the notice at the head of the grammar file, as grammars-v4 has no licence of its own.

## Options

| Option | Generator | Tree | Dialects | Exact verdicts and messages | Verdict |
| --- | --- | --- | --- | --- | --- |
| 1. ANTLR 4, C# target | Java tool at development time, generated code committed; runtime `Antlr4.Runtime.Standard` (BSD-3-Clause) | an untyped parse tree, a visitor per language to our tree | one grammar file per dialect, or predicates | ANTLR's own messages, adaptive LL(\*) decides differently from the reference parser | rejected: measured below |
| 2. Our own PEG generator | `polypiler-tooling grammar generate`, C#, generated code committed | typed nodes declared in the grammar | overlays per version and dialect | ordered choice reproduces a recursive-descent reference; a second pass with `invalid_*` rules gives its messages, as pegen does | **chosen** |
| 3. tree-sitter | grammar in JavaScript, tables and external scanners in C | an untyped concrete tree | one grammar per dialect | built for editors: it recovers and accepts more than the compiler | rejected: a native runtime per platform, no compiler verdicts |
| 4. Keep converting by hand | — | ours | `if`s in the code | exact | rejected (#1642 leaves no frontend on it) |

## Spike: the Go grammar, generated both ways

Both parsers were generated and run on every `.go` file of the pinned Go distribution's `src/`
(go1.27.4, 8088 files, 88.4 MiB), against the hand-written parser (`GoParser.ParseFile`), in one
process, Release build, .NET 10, after a cold round and three warm rounds:

| Parser | Source | Generated | Warm time | Throughput | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`go/parser` converted) | — | — | 4.0–5.2 s | 17–22 MiB/s | 1× | — |
| ANTLR 4.13.2, grammars-v4 `golang` | `GoLexer.g4`, `GoParser.g4`, `GoParserBase.cs` | 7,560 lines | 103–112 s (cold 377 s) | 0.8–0.9 MiB/s | **22–28× slower** (77× cold) | **44**: 41 files it refuses (among them `builtin/builtin.go`, `fmt/example_test.go`), 3 it accepts |
| PEG generator of the spike | `go.pgram`, 95 lines from the Go specification, over the existing scanner | 1,870 lines | 7.9–8.3 s | 10.7–11.2 MiB/s | **1.5–1.8× slower** | **5**, all in `testdata/` |

ANTLR's two-stage strategy (SLL, then full LL) fell back to LL on 4650 of the 8088 files: the
grammar's semantic predicates defeat SLL. The largest file, `ssa/opGen.go` (3.8 MiB), took 2.0 s
against 0.27 s by hand. Of the five files the PEG parser accepts and `go/parser` refuses, four fail
checks `go/parser` makes on a parsed construct (more than two `range` variables, mixed named and
unnamed parameters, a `go` or `defer` of something that is not a call); they belong to a post-parse
check, as `PyCompileCheck` is Python's. The fifth (`expected type, found 1`) is the spike grammar
taking an expression where a type argument must be a type. Two first-run
differences were the grammar's (`const _ int` and a unary `~`, which `go/parser` accepts and
`go/types` refuses) and were fixed in the grammar, which is the point: the fix was one line of
grammar each. The PEG parser builds a generic tree and the hand parser `go/ast` nodes; it allocated
4.97 GiB against 4.56 GiB, untuned (three memoized rules, a copied child array per node). Commands and
the full output are in [`evidence/1000`](evidence/1000).

## Decision

1. **Frontends are generated from grammar descriptions by our own PEG generator** wherever a
   grammar exists. The generator is `polypiler-tooling grammar generate`; the runtime it targets
   (token buffer, memo tables, positions, error collection) is a new project `Polypiler.Core.Syntax`
   in layer 1, which frontends reference. The generated C# is committed beside the grammar, so
   diffs are reviewed, debugged and counted by the coverage gate like any other code; the CI job
   `grammar drift` regenerates every grammar and fails on any difference.
2. **The grammar format is pegen's**, so CPython's `python.gram` is read as it is: ordered choice,
   lookahead (`&`, `!`), cuts (`~`), forced tokens (`&&`), gathers (`s.e+`), left recursion by seed
   growing, memoization per rule (`(memo)`), and named items with typed actions that build the
   frontend's own nodes (`if_stmt[IfStmt]: 'if' c=named_expression ':' b=block { new IfStmt(c, b) }`).
   Two things are added: **hooks**, named parser state a hand-written partial class supplies (the
   spike's `nolit(…)`, `lit(…)` and `?litok` carry Go's composite-literal rule of control clauses),
   and **overlays**: a grammar `@extends` another and replaces, adds or removes rules or
   alternatives, and an alternative may be guarded by the profile (`@version >= 3.10`,
   `@dialect vbscript`), which is how pegen's `feature_version` checks, Visual Basic's dialects and
   C# language versions are written.
3. **Lexers stay hand-written token sources where the language needs them.** Python's
   `INDENT`/`DEDENT` and line joining, Go's semicolon insertion and Perl's context-dependent lexing
   (`/` as division or a pattern, here-documents, quote-like operators, prototypes that change the
   parse) are not regular, and the scanners that do them are already exact. A grammar may declare
   its tokens as patterns for a language whose lexer is regular (Lua, VBScript). Perl therefore cannot
   be described by a grammar alone: its hand lexer stays, driven by parser hooks, and only the
   statement and expression layer above it is generated.
4. **Errors come in two passes, as in pegen.** The first pass is the fast one. On failure the parser
   runs again with the `invalid_*` rules enabled, which produce the reference compiler's message for
   the error; what neither pass explains is reported at the farthest token reached. Recovery after the
   first error is not needed: every frontend's verdict is decided by its first error (#1557, #1560).
5. **Performance gate.** A generated parser may take at most **2×** the time of the parser it
   replaces on that language's oracle corpus (the spike's untuned 1.5–1.8×), measured by
   `polypiler-tooling bench`; above it the migration does not merge.
6. **What is kept.** After the 2026-12-02 revision this ADR keeps exactly one parser library: Roslyn
   for VB.NET, until a grammar for it is ordered. The former keeps of the parse side — Roslyn for C#
   and Acornima for JavaScript — no longer hold: the parse of every frontend is its grammar, whether
   it replaces hand-written code or a parser library, and the engine stays on as the oracle and (for
   C#) the binder it already is for evidence. A parser the product does not describe cannot be
   bounded, profiled or dialected by this repository, and an engine's behaviour change would be a
   product defect this repository could not fix. The C++-style evidence applies unchanged: the golden
   trees of the current engine, the differential at full width, the bench budget, and the engine kept
   as the differential oracle in tests. Neither former keep survives its migration — C#
   ([#1680](https://github.com/Hawkynt/Polypiler/issues/1680)) and JavaScript
   ([#1679](https://github.com/Hawkynt/Polypiler/issues/1679)) migrate like the hand-written parsers
   did (#1642, #1678). Nothing is exempt besides the one un-ordered VB.NET keep: every hand-written
   parser is replaced by a generated one and retired (#1642). The Batch parser's phase objection is
   token-source work, which decision 3's hooks answer as they answer Perl's, and the C++ subset
   parser's ambiguity is confined to constructs outside the supported subset, so its boundary becomes
   the grammar's predicates; Batch ([#1644](https://github.com/Hawkynt/Polypiler/issues/1644))
   and the C++ subset ([#1645](https://github.com/Hawkynt/Polypiler/issues/1645)) migrated like the rest.
7. **What migrates, in this order**, each in its own pull request that deletes the hand parser it
   replaces and keeps the language's oracle comparison at its current count of disagreements (0
   for Python and Go), the trees identical and the showcase unchanged:
   1. Python, from `python.gram` itself, every version 3.8 to 3.14 as overlays: the existing parser
      is already its hand-made output, and each CPython release becomes a grammar update.
   2. Classic Visual Basic from the [MS-VBAL] grammar, the profiles `vb6`, `vba6`, `vba7` and
      `vba7-64` as overlays; then VBScript as an overlay of the same grammar.
   3. Go, from the specification's EBNF, with the post-parse checks of `go/parser` in a check pass.
   4. Rust, from the Reference's grammar.
   5. Perl's statements and expressions, over the hand lexer.
   6. Kotlin, from the Kotlin specification's grammar; then Batch's command layer over a token source
      that runs the expansion phases, and the C++ subset with its refusal boundary as predicates
      (#1643, #1644, #1645 — added with the exemptions retracted, #1642).
   7. The parser-library keeps and the un-written frontends, each with the engine or compiler as its
      oracle (#1678): JavaScript's `js.pgram` over the imported subset (#1679, Acornima demoted to
      oracle), C#'s `csharp.pgram` over the imported subset with Roslyn kept as binder and oracle
      (#1680), then C (#1681, clang as oracle), Java (#1683, javac), the x86 assembler text frontend
      (#1684, nasm), and TypeScript last as the overlay of the JavaScript grammar (#1682).
   New languages — Lua, PHP, Dart — start on the generator.

## Implementation

The runtime (`Polypiler.Core.Syntax`), the generator (`polypiler-tooling grammar generate`, `read` and
`check`), the drift job, overlays and guards, the second pass and the parser benchmark are in place
([grammars](../architecture/GRAMMARS.md)); Python is the first frontend generated from its grammar.
Measured on CPython 3.14.8's `Lib/` (1870 files, 35.1 MiB, Release, .NET 10), against the
hand-written parser it replaced, after a cold and three warm rounds:

| Parser | Cold | Warm | Throughput | Allocated | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`PyParser*.cs`) | 16.1 s | 13.8–14.1 s | 2.5 MiB/s | 12.6 GiB | 1× | — |
| generated from `python.pgram` | 15.8 s | 15.0–15.3 s | 2.3 MiB/s | 9.3 GiB | **0.98–1.09×** | **0** |

Before the hand parser was deleted, both ran side by side on every file of `Lib/` and `Lib/test/` at
every version from 3.8 to 3.14 (13069 parses), on the 60452 distinct string constants of `Lib/test/`
as sources and on the 3263 syntax cases of `tests/fixtures/python/syntax`: the trees, the error
classes, the messages and every position were the same in all of them, so the Python oracle table of
#1560 stands at 0 disagreements.

Go followed (#1614): `Syntax/go.pgram` writes the specification's productions with go/parser's
look-ahead decisions over the existing scanner, and replaced the conversion of go/parser. Measured on
go1.27.4's `src/` (8088 files, 88.4 MiB) as above:

| Parser | Cold | Warm | Throughput | Allocated | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`GoParser.cs`, go/parser converted) | 5.4 s | 4.7 s | 16.5–19.0 MiB/s | 4.5 GiB | 1× | — |
| generated from `go.pgram` | 8.3 s | 7.9–8.0 s | 10.7–11.2 MiB/s | 5.9 GiB | **1.54× cold, 1.69–1.72× warm** | **0** |

Side by side before the deletion - the whole tree with every position, or the error with its message
and offset - on every `.go` file of `src/` and `test/` and four mutants of each, the 388 checker cases
and the fixtures with thirty mutants each, and 1883 sources nested from 180 to 1009 levels: 72462
parses, 34335 of them refused, 0 differences; the Go oracle table of #1557 stands at 0
disagreements.

Classic Visual Basic followed (#1612): `Parsing/vba.pgram` writes [MS-VBAL] section 5 over the
lexer of the hand-written parser, which stays the token source (decision 3: line continuations, date
literals, type characters, keywords that are names), and replaced the hand-written parser. Measured on
24386 modules that both parsers accept (6.6 MiB: the fixtures, the tests' modules, the Visual Basic
backend's output for the C# fixtures and generated modules; no public VBA corpus has a licence that
allows it), ten warm rounds after a cold one:

| Parser | Cold | Warm | Throughput | Allocated | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`VbaParser.cs`) | 1.02 s | 236–278 ms | 23.7–27.9 MiB/s | 377 MiB | 1× | — |
| generated from `vba.pgram` | 0.89 s | 360–424 ms | 15.5–18.3 MiB/s | 501 MiB | **0.87× cold, 1.37–1.59× warm** | **0** |

Side by side before the deletion, on those modules and every other source the corpus started from, with
mutants of each, and on modules nested up to 3000 levels in eighteen forms: 195744 parses, 135390 of
them refused, 0 differences in the tree or the error; the LibreOffice oracle of ADR 2600 is unchanged.

VBScript followed as an overlay of that grammar (#1613): `Parsing/vbscript.pgram` `@extends` `vba.pgram`,
replaces each rule VBScript has under its name, removes what it lacks and adds classes; its hand lexer
stays the token source (`Rem` only at the start of a statement, doc comments as tokens). On the tests'
scripts, the VBScript backend's output for the C# fixtures and 3000 generated scripts with 30 mutants
each, and on nesting up to 3000 levels: 139737 parses, 0 differences in the tree or in any diagnostic;
1.51–1.60× cold and 1.43–1.87× warm against the hand-written parser on 4497 of the scripts (3.0 MiB).

Rust followed (#1615): `Syntax/rust.pgram` writes the productions of The Rust Reference for the
subset the frontend imports over the frontend's lexer, which stays the token source, and replaced the
hand-written recursive-descent parser `Syntax/Parser.cs`. Measured on 21433 sources both parsers accept
(6.6 MiB: the fixtures, the tests' Rust strings, the Rust backend's output for the C# fixtures, the
Reference's code examples and generated sources), ten warm rounds after a cold one:

| Parser | Cold | Warm | Throughput | Allocated | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`Parser.cs`) | 1.43 s | 430–477 ms | 13.9–15.4 MiB/s | 504 MiB | 1× | — |
| generated from `rust.pgram` | 1.05 s | 597–684 ms | 9.7–11.1 MiB/s | 643 MiB | **0.74× cold, 1.26–1.51× warm** | **0** |

Side by side before the deletion, on those sources and every other the corpus started from (the
tests' strings alone and inside a function, the 574 examples of The Rust Reference, the fixtures),
thirty mutants of each, and 28 forms nested up to 3000 levels: 519060 parses, 0 differences in the
tree with every position or in the error with its message and position; rustc 1.100's verdict
(`--emit=metadata --crate-type lib`) on the fixtures and the Reference's examples and the frontend's
diagnostics on each are unchanged. The only crashes were the lexer's, the same for both parsers (a
lone surrogate in a character literal, a `\u{…}` escape that is no hexadecimal number).

Perl followed (#1616): `Syntax/perl.pgram` writes perlsyn, perlop, perldata, perlfunc and perlsub for
the imported subset over the frontend's lexer, which decides a token from what the parser expects
(decision 3), and replaced the hand-written recursive descent `Syntax/PerlParser*.cs`. A first grammar
that backtracked over two token journals - one per lexing mode, with a translation between them and a
journal of the scope and pragma changes to replay on a memo hit - stayed 22–38× the hand parser's time:
its memo keys turned over with every such change, so it re-ran what it had backtracked over, and the
runtime itself was not the cost (the Python grammar runs at 0.76–0.88× its hand parser on the same
runtime). The grammar that replaced it commits on its first token, as perl does: an alternative fails
only on the token it starts with or on a predicate that looks ahead without reading, and the rest is
forced; the position is the lexer's raw offset, each read lexes in the mode it asks for, and nothing is
memoized. Measured by CPU time on 6395 files (65.4 MiB: the perl 5.42 distribution's source tree,
the core and vendor modules of a system perl, and the fixtures), two warm rounds after a cold one:

| Parser | Cold | Warm | Throughput | Allocated | Against the hand parser | Verdicts that differ |
| --- | --- | --- | --- | --- | --- | --- |
| hand-written (`PerlParser*.cs`) | 7.3 s | 4.5–4.6 s | 14.2–14.4 MiB/s | 2.3 GiB | 1× | — |
| generated from `perl.pgram` | 9.3 s | 5.8–5.9 s | 11.0–11.4 MiB/s | 2.7 GiB | **1.26× cold, 1.25–1.31× warm** | **0** |

Side by side before the deletion, on every file of the corpus: 0 differences in the verdict, in the
tree with the constants, or in the message of a refusal; the 20 tree goldens and the Perl oracle of
#1563 - perl's verdicts and outlines on the distribution, the shapes of its op trees - are unchanged.

Where this record was silent, the implementation decided:

- **Left recursion** is found as pegen finds it (the nullable rules, the first-name graph, its
  strongly connected components, one leader per component that every cycle passes); nothing needs a
  mark. `unmarked left recursion` is the error of a component without such a leader, which pegen
  refuses too.
- **The value of an alternative** is pegen's: one item gives its value, several give the dummy
  (`@dummy`), a rule whose action gives `null` fails without trying its later alternatives and
  without giving its position back. Every rule call, the artificial ones of groups, loops and
  gathers included, counts one level against the nesting limit, so that Python's `MAXSTACK` of 6000
  refuses what CPython refuses.
- **What no rule explains** is reported at the farthest token a rule expected and did not find,
  lookaheads left out; a grammar that reports as pegen does overrides it, as Python reports at the
  last token the first pass read.
- **Python's version checks stay in the actions** (`Version(minor, what, node)`, pegen's
  `CHECK_VERSION`), where `python.gram` writes them: the oracle is `ast.parse(feature_version=…)` of
  one CPython, whose single grammar checks the version as it builds the node. The guards and
  overlays of decision 2 are for dialects that differ in their rules: Visual Basic's profiles,
  VBScript, language versions that remove syntax.
- **Dead alternatives are left out of the grammar, not out of coverage**: `python.pgram` has no
  start rules but `file` and none of the alternatives that need a `TYPE_COMMENT` token, which the
  tokenizer never gives; the generated parser is counted by the coverage gate like any other code.
- **Go is a recursive descent written as a grammar.** go/parser decides with one token of look-ahead
  and stops at its first error with a message of its own, so `go.pgram` lets an alternative fail only
  over its first token or two and forces (`&&`) what follows: a forced item that does not match is
  go/parser's `expect`, `expected type, found …` at that token, by the name of the rule. Forced items
  may therefore be named (`x=&&(Type)`), and the generator no longer tests forced items and `e*` loops
  for null, which they never are.
- **go/parser's checks run where go/parser makes them**, not in a pass after the parse: the calls of
  `go` and `defer`, conditions, type switch guards (`GoSyntaxCheck.cs`) and parameter lists are
  checked as their construct ends, so that a file with two errors reports go/parser's first; more
  than two `range` variables are refused after the loop's body, where go/parser refuses them.
- **go/parser's state is in hooks**: `exprLev` (`lev`, `nolev`), `inRhs` (`lhs`, `rhs`), the
  parameter list being read (`params`, `results`, `tparams`) and the nesting it counts (`nest`, and a
  predicate per pass of the loops it counts each pass of), with the limit of 1000 levels at the same
  places as before; the runtime's count of rules is no limit of Go's.
- **The benchmark's schema** is `spec/schemas/parser-bench.schema.json`, beside the other schemas, and
  a missing corpus exits 66, sysexits' `EX_NOINPUT`, as the exit codes of ADR 0003 have no code for a
  missing input.
- **Visual Basic's dialects are guards of one grammar checked at run time** (`@axis dialect`,
  `@dialect != "vba7-64"`), not four generated parsers: `vb6`, `vba6`, `vba7` and `vba7-64` differ in the
  type `LongLong` and its type character, and one parser that the tests cover is cheaper than four. The
  type character is the lexer's, told the dialect; what is outside the frontend's subset on every
  dialect (`Declare`, so `PtrSafe`; `LongPtr`) is refused as it was.
- **An optional item is no condition either** (#1612): like a forced item and a loop of none or more it
  never fails, so its value is taken without a test, and an alternative of such items alone is written
  as statements; `PyParser.g.cs` and the spike parser are regenerated, `ParserBase.Optional` is gone.
- **A loop's no-progress test is left out where its element always consumes a token** (#1612): a
  token, a literal and a rule all of whose alternatives consume one never match empty, so the test
  `Mark == _mark` would be a branch no input takes. A token a method reads without consuming it is
  declared `NAME ~ Method Type`. Every loop of `PyParser.g.cs` and all but six of `GoParser.g.cs` lose it.
- **Rust has one edition** (#1615): the frontend reads Rust 2024 and takes no edition (`--profile` and
  `--rust-version` are the Rust backend's), so `rust.pgram` has no edition guards and reads
  `fn async() {}` as the hand-written parser did; the guards come with an edition of the frontend.
- **Rust's skipped constructs are token trees, its decisions on what was read predicates** (#1615):
  an item, a body or an attribute outside the subset is skipped as the Reference's token trees, a
  trait or an impl whose head is refused is skipped whole (`?head_refused`, from the refusal its head's
  action pushed), and a macro call or a struct expression is told by the path just read
  (`?known_macro`); the struct-expression restriction of the heads of `if`, `while`, `match` and `for`
  is the hooks `nostruct` and `structs`. `CLOSE` gives up the first half of a `>>` that closes generic
  arguments by changing the token at the position, as the hand-written parser changed its list; no
  alternative fails after a type, so the change is never read twice.
- **VBScript goes on after an error, as its parser always did** (#1613), where decision 4 needs only
  the first: its diagnostics list every error, so a missing item is a rule whose last alternative
  records the error at the position and consumes nothing, and an alternative is committed to before
  any error is recorded.

## Consequences

- A frontend's parser is a grammar, a token source and a hooks class; a dialect is an overlay.
- The generator and the runtime are code of ours with the coverage rules of every other project;
  the generated parsers are covered by each frontend's syntax tests.
- ANTLR, tree-sitter and grammars-v4 remain reading material: a grammars-v4 grammar under MIT or BSD
  may be converted into our format (rung 1), the others are specifications (rung 2).

## Follow-up issues

In the order they can be taken (epic [#1580](https://github.com/Hawkynt/Polypiler/issues/1580)):

- [#1605](https://github.com/Hawkynt/Polypiler/issues/1605) infra: Polypiler.Core.Syntax — the runtime of generated parsers — done
- [#1606](https://github.com/Hawkynt/Polypiler/issues/1606) infra: polypiler-tooling grammar generate — pegen-format grammars to C# parsers with typed actions — done
- [#1607](https://github.com/Hawkynt/Polypiler/issues/1607) infra: grammar drift CI job — regenerate every grammar and fail on any difference — done
- [#1608](https://github.com/Hawkynt/Polypiler/issues/1608) infra: grammar overlays — @extends, rule replacement and version or dialect guards — done
- [#1609](https://github.com/Hawkynt/Polypiler/issues/1609) infra: the invalid-rule second pass and farthest-token errors of generated parsers — done
- [#1610](https://github.com/Hawkynt/Polypiler/issues/1610) infra: parser benchmarks — generated against hand-written parsers on each oracle corpus — done
- [#1611](https://github.com/Hawkynt/Polypiler/issues/1611) frontend(python): generate the Python parser from CPython's python.gram — done
- [#1612](https://github.com/Hawkynt/Polypiler/issues/1612) frontend(visualbasic): generate the classic Visual Basic parser from the MS-VBAL grammar with profile overlays — done
- [#1613](https://github.com/Hawkynt/Polypiler/issues/1613) frontend(vbscript): VBScript as an overlay of the Visual Basic grammar — done
- [#1614](https://github.com/Hawkynt/Polypiler/issues/1614) frontend(go): generate the Go parser from the specification's grammar, with go/parser's post-parse checks in a check pass — done
- [#1615](https://github.com/Hawkynt/Polypiler/issues/1615) frontend(rust): generate the Rust parser from the Reference's grammar — parser done; the edition guards wait for an edition option of the frontend
- [#1616](https://github.com/Hawkynt/Polypiler/issues/1616) frontend(perl): generate Perl's statement and expression layer over the hand lexer — done
- [#1679](https://github.com/Hawkynt/Polypiler/issues/1679) frontend(javascript): js.pgram owns the parse and Acornima becomes the oracle
- [#1680](https://github.com/Hawkynt/Polypiler/issues/1680) frontend(csharp): csharp.pgram owns the parse and Roslyn becomes the oracle
- [#1681](https://github.com/Hawkynt/Polypiler/issues/1681) frontend(c): c.pgram parses the C subset; libclang becomes the oracle
- [#1682](https://github.com/Hawkynt/Polypiler/issues/1682) frontend(typescript): ts.pgram parses the TypeScript subset as a JavaScript overlay — blocked by #1679
- [#1683](https://github.com/Hawkynt/Polypiler/issues/1683) frontend(java): java.pgram parses the Java subset from the JLS grammar
- [#1684](https://github.com/Hawkynt/Polypiler/issues/1684) frontend(x86): asm-x86.pgram parses Intel-syntax listings; nasm is the oracle

Related: [ADR 0300](0300-static-types-first.md), the other half of the frontend direction ·
[the Python frontend](../architecture/PYTHON-FRONTEND.md) · [the Go frontend](../architecture/GO-FRONTEND.md) ·
[the classic Visual Basic frontend](../architecture/VISUALBASIC-FRONTEND.md) · [the Rust frontend](../architecture/RUST-FRONTEND.md).
