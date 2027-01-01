# Grammars and generated parsers

**Status:** implemented: the runtime, the generator as a build step, and the Python, Go, classic Visual Basic, VBScript, Rust, Perl, Kotlin, Batch and C++ frontends, C's and Java's syntax layers and the x86 assembler text frontend
([ADR 1000](../adr/1000-grammar-described-frontends.md), epic [#1580](https://github.com/Hawkynt/Polypiler/issues/1580)). Planned at the bottom of the table: the parser-library keeps and the un-written frontends — C# and the TypeScript overlay — with the engine or compiler as oracle (ADR 1000 as extended by [#1678](https://github.com/Hawkynt/Polypiler/issues/1678)).

A frontend's parser is a grammar, a token source and a hand-written half of a partial class
([ADR 1000](../adr/1000-grammar-described-frontends.md)). The source generator
`Polypiler.Core.Syntax.Generator` turns the grammar into the other half when the project compiles,
which runs on `Polypiler.Core.Syntax`; nothing generated is committed (#1691). Related: [pipeline](PIPELINE.md) · [Python frontend](PYTHON-FRONTEND.md) · [Go frontend](GO-FRONTEND.md) · [classic Visual Basic frontend](VISUALBASIC-FRONTEND.md) · [VBScript frontend](VBSCRIPT-FRONTEND.md) · [Rust frontend](RUST-FRONTEND.md) · [Perl frontend](PERL-FRONTEND.md).

| Frontend | Grammar | Token source | Hand-written half | Measured against the parser it replaced |
| --- | --- | --- | --- | --- |
| Python | `Syntax/python.pgram`: CPython 3.14.8's `python.gram` with C# actions | `PyLexer` | `PyParser.cs`, `PyParser.Actions.cs` | 0 differences on 76784 parses; 0.98–1.09× ([#1611](https://github.com/Hawkynt/Polypiler/issues/1611)) |
| Go | `Syntax/go.pgram`: the specification's productions with go/parser's decisions | `GoScanner` | `GoParser.cs`, `GoSyntaxCheck.cs` | 0 differences on 72462 parses; 1.54–1.72× at the migration, 1.5× warm and 1.6× in CPU time since #1692 ([#1614](https://github.com/Hawkynt/Polypiler/issues/1614)) |
| Visual Basic (VB6 / VBA) | `Parsing/vba.pgram`: [MS-VBAL] section 5, the dialects as guards | `VbaLexer` | `VbaParser.cs` | 0 differences on 195744 parses; 0.87× cold, 1.37–1.59× warm ([#1612](https://github.com/Hawkynt/Polypiler/issues/1612)) |
| VBScript | `Parsing/vbscript.pgram`: an overlay of `vba.pgram` | `VBScriptLexer` | `VBScriptParser.cs` | 0 differences on 139737 parses; 1.51–1.60× cold, 1.43–1.87× warm ([#1613](https://github.com/Hawkynt/Polypiler/issues/1613)) |
| Rust | `Syntax/rust.pgram`: The Rust Reference's productions for the subset, one edition (2024) | `Lexer` | `RustParser.cs` | 0 differences on 519060 parses; 0.74× cold, 1.26–1.51× warm ([#1615](https://github.com/Hawkynt/Polypiler/issues/1615)) |
| Perl | `Syntax/perl.pgram`: perlsyn, perlop, perldata, perlfunc and perlsub for the imported subset, a recursive descent that commits on its first token | `PerlLexer`, read at its raw position in the mode the parser expects | `PerlGrammarParser.cs`, `.Declarations.cs`, `.Expressions.cs`, `.Words.cs` | 0 verdict, tree and message differences on 6395 parses of the perl distribution and CPAN corpus, byte-equal trees on the 20 goldens; CPU 1.26× cold, 1.25–1.31× warm ([#1616](https://github.com/Hawkynt/Polypiler/issues/1616)) |
| Kotlin | `Syntax/kotlin.pgram`: the Kotlin language specification's productions for the imported subset | `KotlinLexer` | `KotlinParser.cs` | 0 verdict differences on 274 parses of the fixture corpus, byte-equal trees and refusals on 70 goldens; 1.64× cold, 1.36–1.37× warm steady ([#1643](https://github.com/Hawkynt/Polypiler/issues/1643)) |
| Batch | `Syntax/batch.pgram`: the command forms of cmd, one entry per hand-written regular expression | `BatchStageLexer` | `BatchGrammarParser.cs` | 0 verdict differences on 48 parses of the bench corpus, byte-equal IR and refusals on the goldens; 0.60–0.66× cold, 0.62–0.74× warm ([#1644](https://github.com/Hawkynt/Polypiler/issues/1644)) |
| C++ | `Syntax/cpp.pgram`: the productions of the imported subset; where the parser tries a reading and falls back, the lookahead reads a pure scan (`?var_decl`, `?cast_ahead`, `?template_ahead`, `?container_brace`, `?range_for`) | `CppLexer` | `CppGrammarParser.cs` | 0 verdict differences on 191 parses of the bench corpus, byte-equal trees and refusals on the 10 fixture goldens and the 99 probes; 1.44× cold, 1.15–1.33× warm steady ([#1645](https://github.com/Hawkynt/Polypiler/issues/1645)) |
| Java | `Syntax/java.pgram`: the JLS productions of Java SE 17 and 21 (§7-§10, §14, §15), the release a guard of the hand half | `JavaLexer` | `JavaGrammarParser.cs` | 0 verdict differences against javac 21's parse-only phase at `--release 17` and `21` on 218 fixtures, 533 corpus files, Guava's 3,292 files and 1,938 mutants, javac's line and column on every fixture it refuses and on 90 % of the mutants; trees sealed on 50 goldens; 16 MiB/s warm on Guava ([#1683](https://github.com/Hawkynt/Polypiler/issues/1683)) |
| Perl (LR, #1676) | `Syntax/perl.y`: the structure of perly.y, perlop's precedence table; statements and expressions | `PerlLexer`, its mode from the parser's state | `PerlLrParser.cs` | 0 verdict and 0 tree differences with `PerlGrammarParser` on 6395 files; against the committed PEG 0.69–0.87× warm and 1.33× cold in CPU time, 0.87× allocated; against the former hand parser 1.05× warm and 1.05–1.10× cold after #1701 — measured beside the frontend, not used by it ([ADR 1001](../adr/1001-lr-engine.md)) |
| PowerBASIC 3.5 | `Parsing/powerbasic.pgram`: the statements and expressions of the PowerBASIC 3.5 reference, PB-Compiler's parser as the structure reference | `PbLexer`, after `$INCLUDE`, `$IF` and the continuation lines | `PbParser.cs` | written for the grammar, no parser replaced; the golden programs of PB-Compiler and the frontend fixtures ([#2348](https://github.com/Hawkynt/Polypiler/issues/2348)) |
| C | `Syntax/c.pgram`: the phrase structure of ISO/IEC 9899:2018 Annex A (§6.5 to §6.9) for C17; the typedef-name rule (§6.7.8) as predicates over the scopes and declaration frames the hooks keep, the standard headers' typedefs from a table of §7 | `CLexer`: translation phases 1 to 3 (§5.1.1.2) - trigraphs, line splices, comments - with `#include` of the standard headers, `#pragma` and `#line` | `CGrammarParser.cs` | written for the grammar, no parser replaced; 0 verdict differences against `clang -std=c17 -fsyntax-only` on 143 fixtures and 410 snippets, clang's line and column on every refusal, and on 4,762 mutants of the fixtures in six rounds but for 3 - two whose first error clang finds in its semantic analysis, one where clang reads `^` as its blocks extension ([#1681](https://github.com/Hawkynt/Polypiler/issues/1681)) |
| x86 assembler text | `Syntax/asm-x86.pgram`: the NASM manual's chapter 3 (line layout, pseudo-instructions, effective addresses, constants, expressions) for the accepted subset, the mnemonics of the decoder's group table; a recursive descent whose expression levels are loops folded to the left | `AsmLexer`: logical lines joined at a trailing backslash, the columns of a `nasm -l` listing held as tokens | `X86AsmGrammarParser.cs`, `AsmChecks.cs` | 0 verdict and 0 refusal-line differences with nasm 3.02 `-Werror` on the 57 fixtures, byte-equal trees on the 16 goldens and the 42 probes; 11.2–12.0 MiB/s warm, 6.0 MiB/s cold, no hand-written parser to compare ([#1684](https://github.com/Hawkynt/Polypiler/issues/1684)) |
| JavaScript | `Syntax/js.pgram`: ECMA-262's ES2022 productions, scripts and modules | hand-written `JsLexer`/`JsScanner` | `JsParser.cs` | the parser and its tree, compared with Acornima in the tests; the frontend still parses with Acornima until its lowerers read the tree ([#1679](https://github.com/Hawkynt/Polypiler/issues/1679)) |
| C# | planned `Syntax/csharp.pgram`: the imported subset, Roslyn's `csharp.srl` as structure reference | hand-written lexer (planned) | planned `CSharpGrammarParser.cs` | planned — Roslyn stays binder and oracle ([#1680](https://github.com/Hawkynt/Polypiler/issues/1680)) |
| TypeScript | planned `Syntax/ts.pgram`: an overlay of `js.pgram` with the type grammar | planned `TSLexer` | planned `TypeScriptGrammarParser.cs` | planned — tsc is the oracle, blocked by #1679 ([#1682](https://github.com/Hawkynt/Polypiler/issues/1682)) |

No frontend keeps a hand-written parser (ADR 1000 decision 6, revised by [#1642](https://github.com/Hawkynt/Polypiler/issues/1642)); after the six planned migrations no frontend keeps a parser library either, VB.NET excepted until its grammar is ordered ([#1678](https://github.com/Hawkynt/Polypiler/issues/1678)).

```mermaid
flowchart LR
  Grammar["python.pgram<br/>(pegen's format, C# actions;<br/>AdditionalFiles)"] --> Generate["Polypiler.Core.Syntax.Generator<br/>(source generator, at compile time)"]
  Generate --> Generated["PyParser.g.cs<br/>(obj/…/generated, not committed)"]
  Generate --> Errors["PLYG001<br/>(grammar errors as build errors)"]
  Hand["PyParser.cs<br/>(token source, hooks, helpers)"] --> Class["partial class PyParser"]
  Generated --> Class
  Class --> Runtime["Polypiler.Core.Syntax<br/>ParserBase"]
  Lexer["PyLexer<br/>(ITokenSource)"] --> Runtime
```

## The format

The format is pegen's ([PEP 617](https://peps.python.org/pep-0617/), `Tools/peg_generator/pegen/metagrammar.gram`),
so CPython's `Grammar/python.gram` reads as it is: `polypiler-tooling grammar read python.gram --tokens Tokens`
reads and checks it and finds the left-recursive rules pegen finds.

| Written | Means |
| --- | --- |
| `rule[Type]: a b \| c` | a rule with the C# type of its result; alternatives may also start on the following, indented lines with `\|` |
| `rule (memo): …` | the result is memoized per position and hook state |
| `n=item`, `n[Type]=item` | a named item, as the action reads it; the type casts it |
| `{ expression }` | the action, a C# expression taken as written; `{ throw … }` raises |
| `( … )`, `[ … ]`, `e?`, `e*`, `e+`, `s.e+` | group, optional, repetitions, gather (the separators dropped) |
| `&e`, `!e` | lookahead that consumes nothing |
| `~` | cut: once passed, the rule's later alternatives are not tried |
| `&&'x'`, `&&( … )` | forced: the absence is the error `expected 'x'` at once |
| `'if'`, `"match"`, `'+'` | keyword, soft keyword, operator; `NAME` in upper case is a token kind |
| `$` | the end of the input (`ENDMARKER`) |

The semantics are pegen's, including the corners: an alternative is tried at the position the rule
started at; a rule whose matching alternative yields `null` fails; an alternative without action
yields its one item, or `Dummy` where it has several; left recursion is found as pegen finds it
(the nullable rules, the first-name graph, its strongly connected components, one leader per
component) and grown by seed growing at the leader; every rule call, artificial ones included, is
one level of nesting. A rule whose left recursion is direct - of itself alone, at the start of every
alternative that recurses, the rule never matching nothing - hands its body the value grown so far,
which those alternatives take in place of the call that would read it from the memo; the memo is still
kept, and the step enters and leaves one level as the call did, so the trees, the errors and the depth
at which nesting is refused are pegen's (a grammar with `@state` grows through the memo). Rules named `invalid_*`, as the one item of an alternative, are tried only in
the second pass, and a rule whose name ends in `without_invalid` turns them off inside it.

### What ADR 1000 adds

| Written | Means |
| --- | --- |
| `@hooks "a b"`, `a(e)` | `EnterA()` before and `LeaveA()` after `e`, methods of the hand-written half |
| `?name` | a predicate: `bool name()` of the hand-written half, consuming nothing (space before the `?`, a name right after) |
| `@state "a"` | the hook's state is part of the memo key: the hand-written half sets `MemoState` |
| `@axis version`, `@axis dialect` | the axes of the profile the grammar's guards may test |
| `\| @version >= 3.10 items` | an alternative tried only where the profile satisfies the guard |
| `\| @version >= 3.10 @message "…" items` | the alternative matches, then the message is raised where the guard fails (pegen's `CHECK_VERSION`) |
| `@guards runtime` (default), `@guards generate` | guards checked against `Profile` at run time, or evaluated at generation: one parser per `@profile_output "Class axis=value…"` |
| `n=&&(rule)`, `n=&&'x'` | a forced item may be named: its value is never null, as its absence raises at once; a grammar written so that only the first token or two of an alternative may fail is a recursive descent whose errors are the forced items' (Go) |
| `@extends "base.pgram"` | an overlay: the base's rules and metas, then `@replace rule: …`, `@add rule: …` (alternatives appended, or a new rule), `@remove rule`, `@remove rule: alt` |

The version axis compares dotted numbers (`3.9 < 3.10`), every other axis compares text.

### The metas of a generated grammar

`@class`, `@namespace`, `@token_type` and `@token_kind` name the generated class, its namespace, the
token type (an `IToken<TKind>`) and the kind enum; `@token_struct` says the token type is a struct,
which the buffer keeps in its arrays without an object per token, and the parser derives from
`ValueParserBase` instead of `ParserBase`; `@start "a b"` names the start rules, each
generated as a public `ParseA()` (default: the rule `start`). `@tokens` lists the token names, one
per line, as `NAME Kind`, or `NAME - Method Type` where a method of the hand-written half reads the
token (`NAME - Method Type Starts` where its tokens start with one of the characters of `Starts`, at
the next character `@start_char Method` gives: first-character dispatch, below), or
`NAME ~ Method Type` where the method reads one without consuming it (the token at the
position, which an action takes a line or an error's place from). `@literals` maps a literal's spelling to a kind (Go),
`@literals_by_text` says that the hand-written half matches a keyword or an operator by its text alone,
ordinally, and records a miss as the runtime's `Fail` does (Python, Kotlin, Rust, C++: not Batch and
Visual Basic, which ignore case, nor Perl, which records its misses itself), so that first-token
dispatch may test the text, `@soft_keyword "Method Type"` names the
method that reads a soft keyword (Python), `@dummy "Expression Type"` is the value of an alternative
of several items without action (pegen's dummy name; `Dummy` by default), `@readonly_loops` makes a
loop of zero or more (`x*`) an `IReadOnlyList<T>` that is made on its first match and is the shared
`Array.Empty<T>()` where nothing matches, so the empty loop allocates nothing and no action can change
the shared array (a loop of one or more stays a `List<T>`; Perl), `@unexplained "…{token}…"`
is the message of an error no rule explains, `@using` adds namespaces and `@output` names another
output file. A name an alternative gives twice reads as `name_1` the second time, as pegen dedupes
it: the action sees the first.

Only a grammar that declares `@class` generates; its source is named `<class>.g.cs`, and `grammar generate` writes it beside the grammar.

### What the generated code tests

An item is a condition of its alternative only where it can fail: a forced item, an optional item
(`e?`, `[e]`) and a loop of none or more (`e*`) never give null, so the generated code takes their
value without a test - a test that is never false would be a branch no input takes, counted against
the coverage gate - and an alternative of such items alone is written as statements, with nothing
after it. A loop of one or more
(`e+`) makes its list with its first item, so that where nothing matches it fails without allocating.

### First-token dispatch

Before it calls a rule for an alternative, the generated code tests whether the next token can start
it, and where it cannot, records the failure the attempt would have recorded and goes on to the next
alternative: an alternative that cannot match is not tried. The alternatives are still tried in the
grammar's order, one after the other, so PEG's ordered choice is unchanged; what goes is the calls
that would fail on the first token. The start of an alternative is known where its first item must
consume a token of a kind the grammar names - a token of `@tokens` without a method, a literal of
`@literals`, a keyword or operator under `@literals_by_text` - directly or through rules, groups and
loops of one or more whose every alternative starts so. It is not known, and the alternative is
always tried, where the first item may match nothing, is a lookahead, a predicate, a hook, a forced
item or a token a method reads, where the alternative has a guard or belongs to the second pass, and
for left-recursive and memoized rules (an entry may stand for a token another mode of a modeful
source read). An alternative whose first item is itself a token is not tested: the expectation reads
it at once. The test counts the levels of nesting the attempt would enter, and where they would pass
`MaxNesting` the alternative is tried all the same, so that it raises the error it always raised.

A grammar whose tokens a method reads in a mode - Perl's lexer reads `/` as a division or a pattern by
what the parser expects - can still dispatch on the next character, which does not depend on the mode.
`@start_char RawNext` names the method of the hand-written half that gives the next character a token
would start at (Perl's: the first one that is no whitespace, comment or POD), and a token method
declares the characters its tokens may start with: `OP17 - ReadOp17 PerlToken +-.`. Such a token is a
start like a kind, also through a hook (`term(VAR_SCALAR)`), and an alternative is tested on
`this.RawNext() is '+' or '-' or '.'`, beside the kinds and texts where it has both. A literal is not a
start by its first character: Perl's messages name the last literal it missed, which a skipped attempt
would no longer record. A method must read no token at another character and must fail without effect
there. The tests check it: with the switch `Polypiler.Core.Syntax.CheckStarts` on (the test project sets
it), a read at a character the token does not declare throws, so every Perl test and fixture checks the
declarations; off, the check is one test of a field per read.

A literal is a start by its first character where the grammar also names the method that records a
missed literal, `@missed_literal Missed` (Perl). An alternative skipped there calls it with the literal
its attempt would have missed last - of a rule of several, the last one's - inside the hooks it
would have been read in, so the messages that name the last literal missed come out as before. The
method must record what the literal's failed read records, and a token method that declares its
characters must record no miss. The reads of such literals are checked like those of token methods.
A token read through a hook is tested as well, which saves the hook's call.

An optional item (`x?`, `[x]`) and a loop of none or more (`x*`) whose start is known are tested the
same way where they stand, at the position: where the next token cannot start them, they are not
called, give nothing and an empty list (the shared empty array under `@readonly_loops`), and record
the failure and the miss their call would have.

A grammar whose parser sets no nesting limit (Perl's is `int.MaxValue`) declares `@no_nesting_limit`:
its rules and loops then enter and leave no level, which every call otherwise counts. A grammar that
memoizes or recurses on the left is refused the meta, as its rules record the state they enter with.
Counting only the rules on a cycle would be cheaper in general, but it moves the depth at which a
grammar with a limit refuses its input, so it is not done.

Under `@inline_total` a forced call `x=&&(r)` of a rule whose one alternative cannot fail (forced,
optional and none-or-more items only) is that alternative in place: its items as statements, one
level deeper as the call entered, its names given a suffix outside string and character literals, and
its value the forced result, so a null value raises what the call raised. Inlining reaches through
at most eight such rules; a rule of several alternatives, one that throws, is memoized, recurses on
the left or turns the second pass off stays a call.

## LR grammars (`.y`)

A grammar may instead be an LR grammar in a subset of Bison's format ([ADR 1001](../adr/1001-lr-engine.md)):
the same `grammar read` and `grammar generate` take a file ending in `.y`, and a `.y` generates where
it declares `%define api.parser.class`. The tables are built at generation and written into the
`*.g.cs` with the actions; a project lists its `.y` among its `AdditionalFiles` and the build step
below generates it as it does a `.pgram`. Perl's statements and expressions are read this way beside the frontend's generated
parser (`Syntax/perl.y`, `PerlLrParser`, #1676); the frontend parses with `perl.pgram`.

| Written | Means |
| --- | --- |
| `%token <Type> A B`, `%token X "name"` | terminals, with the C# type of their value and a name for the errors |
| `%type <Type> rule` | the C# type of a nonterminal's value |
| `%left`, `%right`, `%nonassoc`, `%precedence` | precedence levels, lowest first, with Bison's resolution of shift/reduce conflicts |
| `%prec X`, `%dprec n` | a production's precedence; its rank where a GLR parse must choose between two |
| `%start`, a first rule `start: A x \| B y` | the start symbol; several start tokens let one table parse several entries (Perl: a file, an interpolated expression) |
| `%expect n`, `%glr-parser` | the conflicts the grammar declares; with `%glr-parser` those left run as GLR |
| `%define lr.type lalr \| pager \| canonical-lr` | LALR(1), Pager's minimal LR(1) (the default) or canonical LR(1) |
| `%define api.parser.class {A.B}`, `%define api.namespace {N}`, `%code imports {…}` | the class (a dotted name nests: `partial class A { partial class B : LrParser }`), its namespace, its usings |
| `{ … }`, mid-rule `{ … }` | an action, C# statements; `$$`, `$n`, `$name`, `$[name]` read and set values, `@$`, `@n` read locations |
| `%empty` | an empty alternative |

The runtime is `LrParser` in `Polypiler.Core.Syntax`: one array stack of slots, each a state, a value
and a location; the actions as the arms of one switch in the generated `Reduce`; unit productions
without an action skipped at their goto (chain-rule elimination, except in a GLR grammar); default
reductions only in consistent states, so a reduction whose action changes the lexer's view
(a scope, a declaration, a pragma) runs before the next token is read wherever the grammar lets it;
`Lex(state, out value)` is the hand-written half's lexer callback and `Accepts(state, terminal)` the
state's question to it, which a context-dependent lexer reads its mode from; `Shifts(terminal)`
simulates the reductions before a shift (Bison's LAC), which is how Perl's lexer inserts the `;` before
a `}`. A conflict a `%glr-parser` grammar leaves splits into a graph-structured stack whose actions
wait until one stack is left; elsewhere the parse stays deterministic. Errors read as Bison's verbose
errors unless the hand-written half overrides `SyntaxError`.

## The runtime

`ParserCore<TToken, TKind>` in `Polypiler.Core.Syntax` - with `ParserBase` above it for tokens that
are objects and `ValueParserBase` for tokens that are structs - keeps the position in a token buffer
filled as far as the rules read, in chunks of 1024 tokens (the end of `Run` leaves those wholly
before its position, up to 256, to the next parse on the same thread, and keeps the rest readable for
its caller); memo tables per rule made on first use; the nesting limit (`MaxNesting`,
default 1000) with `NestingExceeded`; the farthest failure outside lookaheads; and `Run`, the two
passes: the first without the invalid rules, the second, after a failed first only, with them. What
neither explains is `UnexplainedError`, `invalid syntax` at the farthest failure unless the grammar
or the hand-written half says otherwise. The `RaiseSyntaxError…` helpers are pegen's macros.

A lexer that decides a token from what the parser expects (Perl's `/`, #1616) reads the same position
in two modes. The runtime answers with virtuals a single-mode source never notices: every token read
goes through `ReadAt(index)`, the hooks set `Mode`, and `Mark` is a virtual property (#1647). Perl's
half makes the mark the lexer's raw offset and reads the token there in the mode of the read, so a
rewind lands on the same text in either mode and no token is buffered. Its grammar is written so that
nothing needs rewinding over a side effect: an alternative fails on its first token or on a predicate
that only looks, everything after is forced, and the scopes, declarations and pragmas are taken by the
readers and actions where the construct commits. A rule that changes `MemoState` inside its span is
not memoized (#1616).

## The build step

A project whose parser is generated lists its grammar and references the generator as an analyzer:

```xml
<ItemGroup>
  <AdditionalFiles Include="Parsing\vbscript.pgram" />
  <!-- the base of an @extends is read, not generated -->
  <AdditionalFiles Include="..\Polypiler.Core.Languages.VisualBasic\Parsing\vba.pgram" PolypilerGrammar="base" />
  <ProjectReference Include="..\Polypiler.Core.Syntax.Generator\Polypiler.Core.Syntax.Generator.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

Every listed `.pgram` that declares `@class` and is not a base, and every listed `.y` that declares
`%define api.parser.class`, becomes a source named as its file would have been (`<class>.g.cs`, or one
per `@profile_output`). The text is the one
`polypiler-tooling grammar generate` writes; it starts with `// <auto-generated>`, the grammar's name
and its SHA-256, and `Directory.Build.props` turns on `EmitCompilerGeneratedFiles`, so it can be read
under `obj/<configuration>/<tfm>/generated/Polypiler.Core.Syntax.Generator/`. A grammar error is the
build error `PLYG001` at the grammar's file, line and column: the reader's errors at the token, the
checker's at the first character of the rule's or alternative's line. The coverage gate counts the
generated parsers as it counted the committed files they replaced.

The generator targets netstandard2.0, as a compiler host requires; `Polyfills.cs` carries the newer
APIs it uses. It reads only what the project lists, never the file system: an `@extends` base that is
not listed is a `PLYG001` on the overlay.

```bash
# a grammar no project builds, or to diff the generated text by hand
dotnet run --project Polypiler.Tooling -c Release -- grammar generate <grammar.pgram> [--out <file.g.cs>]
dotnet run --project Polypiler.Tooling -c Release -- grammar read <grammar.pgram> [--tokens <file>]
```
