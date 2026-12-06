# Perl frontend

**Status:** implemented for the subset below ([#428](https://github.com/Hawkynt/Polypiler/issues/428): [#435](https://github.com/Hawkynt/Polypiler/issues/435) – [#439](https://github.com/Hawkynt/Polypiler/issues/439); own parser [#1561](https://github.com/Hawkynt/Polypiler/issues/1561), generated from a grammar since [#1616](https://github.com/Hawkynt/Polypiler/issues/1616)); stage 1 of the [pipeline](PIPELINE.md). Related: [grammars](GRAMMARS.md) · [import differences](../reference/import-differences.md).

`Polypiler.Core.Frontends.Perl` imports one Perl 5 file - a module, a script of subs or a
`Test::More` test - into the IR.

```mermaid
flowchart LR
  Source["Perl source"] --> Lexer["PerlLexer<br/>tokens as term or operator"]
  Lexer --> Parser["PerlGrammarParser<br/>(perl.pgram) tree, lexical scopes, pragmas"]
  Parser --> Lowerer["PerlLowerer: IR with perl's meaning"]
  Lowerer --> Verify["IrVerifier"] --> Module["IR module"]
```

```text
polypiler translate Checksum.pm --from perl --to csharp --perl-contract "Checksum::adler32.data: str" --output out
```

No perl has to be installed: the frontend lexes and parses Perl itself and starts no process.

## Lexing: what follows decides what a character is

`Syntax/PerlLexer.cs` reads one token at a time, either where the parser expects a term or where it
expects an operator, which decides what perl's ambiguous characters are: `/` starts a match where a
term belongs and divides where an operator does; `<` reads a line (`<FH>`, `<$fh>`, `<>`, `<<>>`), a
glob (`<*.c>`) or starts a heredoc in term position and compares in operator position; `%`, `&` and
`*` are sigils or operators; `-e` is a file test or a minus; `x` repeats or names a sub; `~~` is two
complements or the smartmatch.

- **Numbers**: decimal with `_`, exponents, `0x`, `0b`, `0o` and legacy octal, hexadecimal (and octal,
  binary) floats with `p` exponents, version strings (`v5.36.0`, `5.36.0`); integers beyond 64 bits
  become binary64, as in perl.
- **Quotes**: `'…'`, `"…"`, `` `…` `` and `q qq qw qx m qr s tr y` with any delimiter: brackets nest,
  `#` needs no space before it, an alphanumeric one does; `s` and `tr` take a second part with a
  delimiter of its own after a bracketed first one; `=>` after the keyword makes it a word.
- **Heredocs**: `<<"X"`, `<<'X'`, `<<X`, `<<\X`, `` <<`X` ``, `<< "X"` and the indented `<<~`, several
  on one line, bodies cut out of the lines after the marker's line; an indented body must start with
  the terminator's indentation.
- **Variables**: `$x`, `${x}`, `${^NAME}`, `$::x`, `$Pkg::x`, `$main'x` (while the apostrophe is a
  package separator, which `use v5.41` and later end), `$1`, `$^W`, the punctuation variables, `$#a`,
  `$#{…}`, `$#$r`, `$#-`, whitespace (and comments) between a sigil and its name.
- **POD** wherever a line starts with `=word`, up to `=cut`; `__END__` and `__DATA__` end the code;
  identifiers take Unicode letters under `use utf8`.

## Parsing: perlop and perlsyn

The source is read by a parser generated from a grammar ([ADR 1000](../adr/1000-grammar-described-frontends.md),
[#1616](https://github.com/Hawkynt/Polypiler/issues/1616)): `Syntax/perl.pgram` writes the productions of
perlsyn, perlop, perldata, perlfunc and perlsub (perl's own parser, `toke.c` and `perly.y`, and PPI are
licensed Artistic/GPL, so no code is taken; perl is the oracle) over the frontend's lexer, and
the build generates `PerlGrammarParser.g.cs` of it. It builds the tree of
`Ast/PerlNode.cs`. The grammar is a recursive descent that commits on its first token: an alternative
fails only on the token it starts with or on a predicate that looks ahead without reading, and what
follows is forced, so nothing is read twice and nothing is memoized. Its position is the lexer's raw
offset, and every read lexes the token there as a term (inside the grammar's `term(...)` hook) or as an
operator. `Syntax/PerlGrammarParser.cs` and its `.Declarations`, `.Expressions` and `.Words` parts are
the hand-written half: the readers that classify a token or a word, the predicates, perl's messages,
the lexical scopes and the pragmas that change the grammar - taken where a construct commits - and the
actions that build the nodes. It replaced the hand-written parser of #1561 with no difference in
verdict, tree or message over the corpus of the perl distribution and CPAN modules, at 1.25–1.31× its
CPU time ([grammars](GRAMMARS.md)).

- **Precedence**: the table of perlop from `**` (right, binding tighter than a unary minus on its left)
  down to `or`/`xor`, with the ternary and the assignments right-associative and `..` non-associative.
- **Builtins** by their prototypes as `prototype("CORE::…")` of perl 5.42.3 gives them, copied into
  `Syntax/PerlBuiltins.cs`: an empty prototype is a term (`time / 2` divides), one argument slot a named
  unary operator whose operand binds tighter than a comparison (`ref $x eq 'HASH'`), more a list
  operator that takes everything up to a low-precedence operator; a builtin with syntax of its own
  (`print`, `sort`, `map`, `grep`, `split`, `defined`, `exists`, `require`, `do`, `eval`, `return`,
  `last`, `goto`, …) is parsed by name. `shift // 0` is a defined-or, `length / 2 /` a match.
- **Blocks or hashes**: a `{` where a statement starts or after `map`/`grep` is a hash when it starts
  with a word or string followed by `=>`, or by a comma unless the word is lower case, and a block
  otherwise; `{}` is a block at a statement and a hash after `map`.
- **Strings**: interpolation of `$x`, `${x}`, `${\ expr}`, `@x`, `@{[ … ]}`, element and slice
  subscripts with `->` chains (a `[` or `{` in a pattern only where it cannot be a character class or
  a quantifier), every escape (`\x{…}`, `\N{U+…}`, `\o{…}`, octal, `\c`), the case escapes
  `\L \U \Q \F \l \u` up to `\E`; source characters beyond ASCII are their UTF-8 bytes without
  `use utf8`, as perl reads them.
- **Lexicals** are resolved while parsing, as perl resolves them: a `my`, `our` or `state` variable
  is visible after its statement, after the condition of the compound statement that declares it,
  in the body of its `foreach`; an inner sub sees the lexicals of the scopes around it.
- **Pragmas** that change the grammar: `use feature` and the feature bundles of `use VERSION`
  (copied from feature.pm: `say`, `state`, `try`, `defer`, `isa`, `signatures`, `fc`, `__SUB__`,
  `bitwise`, the apostrophe as package separator, …), `use experimental`, `use utf8`, `use integer`,
  `use constant`, `use subs`, `use builtin` and the builtin bundle of `use v5.40`.
- **Subs**: declarations and definitions with prototypes, signatures (with the `signatures` feature),
  attributes and `:prototype(…)`; a sub known before a call parses the call by its prototype (`()` a
  term, `($)` a named unary operator, `(&@)` a block first); `AUTOLOAD {…}`, `DESTROY {…}` and the
  phase blocks.
- **Calls a module may define**: the subs `use` imports are known where the parser knows the module's
  exports (Test::More, Carp, Moose, Data::Dumper, …, and explicit import lists) and their prototypes
  where they change the parse (List::Util's `first`, Scalar::Util's `blessed`, …); the subs of perl's
  test harness (`t/test.pl`) where a BEGIN block requires it; the functions perl defines itself
  (`utf8::`, `Internals::`, `re::`, `mro::`, `builtin::`). A bareword whose parse depends on whether
  something the parser cannot see defines it - `foo $x -1` after a `use` of a module whose exports
  are not known - is refused by name.

## Outside the parser

What cannot be decided without running the file is refused with PLY1701 and no verdict: source
filters and keyword plugins (`use Filter::…`, `Syntax::Keyword::…`, `Switch`, …), `format`, the
`class` feature, the `switch` feature, lexical subs, declared references, regex code blocks
(`(?{…})`), `s///ee`, `\N{name}` with a character name, switches of the `#!` line that change the
program (`-n`, `-p`, `-a`, …), and the bareword calls above.

## Lowering

`Lowering/PerlLowerer*.cs` reads the tree and makes perl's compile-time decisions itself: it folds
constant expressions (arithmetic, string, comparison and bitwise operators, the constants of
`use constant` and of constant subs, `chr`, `ord`, `length`, …) as perl does, with IVs, UVs and NVs
and `use integer`; it gives each statement its context (void, scalar, list, or the caller's for the
last statement of a sub) - a postfix increment in void context is a prefix one, an `if` modifier in
void context a branch; and it reads packages, exports (`our @EXPORT`/`@EXPORT_OK`), `@ISA`,
`use parent`/`use base` and Moose's `has`/`extends`/`with`/`requires` from the tree.

No statement is dropped (#1908). At the top level, what compiles to no code is skipped: subs, `use`,
`package NAME;`, empty phase blocks, constant statements such as `1;`, and `my` or `our` without a
value. So is what the frontend reads as a declaration:
- constant values of `@ISA`, `@EXPORT`, `@EXPORT_OK`, `%EXPORT_TAGS` and `$VERSION`;
- Moose's directives and `fieldhash`, where no sub of the file has that name;
- `__PACKAGE__->meta->make_immutable`.

Any other top-level code is refused with `PLY1730` at its line, and so is the code of an `END`,
`INIT`, `CHECK` or `UNITCHECK` block. A `Test::More` file runs its statements in order. Its assertions
throw when they fail, and `diag` and `note` write as Test::More writes them. `is_deeply`, an assertion
missing its arguments and `cmp_ok` with an operator other than `==` are refused.

## Scalars

A scalar whose kind the source does not fix - a parameter or a result without a contract, `$_[N]`, a
signature's scalar, a lexical scalar - is the IR's `variant` (#1595, [ADR 0300](../adr/0300-static-types-first.md)),
holding what perl holds: an IV (`I64`), a UV above the IVs (`U64`), an NV (`F64`), a string, a
comparison's result or `undef`. Arrays, hashes and objects stay typed. Every operator on a variant is a
call of a helper of `Semantics/PerlHelpers.cs` - `PlyPlArith` for `+ - * / % **`, `PlyPlNumCmp` and
`PlyPlStrCmp` for the comparisons, `PlyPlNcmp`/`PlyPlCmp`, `PlyPlConcat`, `PlyPlNeg`, `PlyPlInc` (the
magic string increment), `PlyPlTruthy`, `PlyPlDefined` - and a variant leaves where the source fixes a
kind through `PlyPlIv` (perl's `SvIV`), `PlyPlNv`, `PlyPlStr` or its truth. Typed `i64` arithmetic whose
bounds the lowering cannot prove, and comparisons of two kinds, take the helpers too instead of being
refused. The module carries `DynamicSemantics = "perl"`; `translate` hands it to the shared
de-dynamicization with `Semantics/PerlSemantics.cs`, the table that gives each helper's result, trap and
typed expansion for the kinds of its operands, so every place it proves is typed and the rest keeps perl's
meaning ([O0065](../optimizations/O0065-perl-scalar-specialization.md)). An IV `+ - *` is typed as `i64`
where ranges prove that it stays in the IVs: the ranges of constants, of typed arithmetic and of counted
loops, whose passes the framework counts. `while ($i <= $n) { $acc = $acc + $i; $i = $i + 1 }` with an
`i32` `$n` is therefore all `i64`, without `use integer`. A contract (`--perl-contract`) still fixes a
parameter's or a result's type; a public sub without one keeps a dynamic signature. A sub without a
result contract that returns references - `return [10, 20];`, `return \@a;`, `return \%m;` - is lowered
once to see its returns: where every return gives the same array, list or map type, that type is its
result, and a bare `return` is `undef` only where the type can be null (not a map).

A scalar parameter without a contract that its sub dereferences is a reference rather than a variant,
which cannot hold one. One indexed as an array (`$p->[i]`, `@$p`, `$#$p`, `$$p[i]`) is a list, nested
as deep as the body indexes it. One used as a hash (`$p->{k}`, `%$p`, `$$p{k}`) is a map from strings.
The element type comes from the file's callers, so the file is lowered twice: the first lowering records
what each call passes, and the second applies it.

- A sub only the file calls (main's `_private` subs, a package's unexported ones) takes the type its
  callers pass when they all agree.
- A sub others may call, or one whose callers pass different types, keeps its list or map of variants.
  It gets one private copy per type passed (`first__list_i32`), and each call goes to the copy for its
  argument's type. A hash with fixed keys that became a record passes its class, so the copy reads
  fields.
- When a caller passes something else, such as a variant or a list to a hash parameter, the parameter
  stays a variant and dereferencing it is refused.

An array declared with a list literal holds the type its items share: integers of different widths
share the wider one, and items of different kinds (`('a', 1, 2.5)`) make a list of variants. An array
declared before keeps its element type, and a later list literal holding another kind is refused.

A key of a hash literal is stored as its text, as perl stores it: `(10 => 1, 2.5 => 2)` has the keys
`"10"` and `"2.5"` (#1961).

`push @a, LIST;` and `unshift @a, LIST;` add every value of the list in order, an array among them as its
elements as they were before the statement (#1952); several values or an array as the value of a `push`
are refused with `PLY1720`. No call copies a list or a hash, so aliasing is kept. Reading a missing key from a map of variants gives
`undef`. A map of strings reads the same way (#1947): a string has no optional form, so its element is a
scalar of any kind, the string or `undef`. A number with a fraction stored where only integers are held,
an element of an array of integers that `/=` divides, is refused with `PLY1702` (#1948).

A sub that reads `@_` beyond its unpacking (`scalar(@_)`, `foreach (@_)`, `$_[$i]` next to a `my (...) =
@_` or a leading `shift`) takes one parameter, its `@_` list, and each call packs its arguments into it
(#1765). The unpacked scalars and the leading `shift`s read that list, `undef` where the call passed
fewer, and each `shift` takes its argument off. The list's element type follows the same caller rules as
above: `list<i32>` when every caller passes integers, one private copy per type (`_m__list_str`) when
callers disagree or others may call the sub, and `list<variant>` only where a call mixes types or passes
a variant. A flattened array or hash argument and an `@array` unpacked from such an `@_` are refused.

## Subset

| Perl | IR |
| --- | --- |
| scalars without a contract: IVs, UVs, NVs, strings, `undef`, with perl's arithmetic, comparisons, text and magic `++` | the IR's `variant` and the helpers of Perl's semantics table, typed where proven |
| numeric scalars with contracts (`--perl-contract`), `use integer` regions | the IR's integer and float types; 64-bit shift and overflow rules |
| `if`/`elsif`/`else`/`unless`, statement modifiers, `while`/`until`, C-style `for`, range and array `foreach`, `last`/`next` with lexical labels | the IR's statements |
| arrays, lists, negative indices, `push`/`pop`/`shift`/`unshift`, `join`, byte strings, `substr`, `ord`, `chr`, `vec`, endian-explicit `pack`/`unpack` | lists, arrays and the string intrinsics |
| subs with `@_`, `shift`, `$_[N]`, signatures; closures over lexicals; packages and exports | functions, lambdas |
| constant-key hashes as records, computed-key hashes as maps, `exists`, `delete`, `scalar(keys %h)` | classes and maps |
| `die`, `eval`, `try`/`catch`/`finally` | exceptions |
| blessed-hash, inside-out and Moose classes and roles | classes and interfaces |

## Diagnostics

`PLY1700` for source that is no valid Perl (`Perl syntax error: …`) and for a malformed contract,
`PLY1701` for a construct outside the parser, `PLY1702`–`PLY1743` for constructs outside the subset.

## Checks

`Polypiler.Tests/Frontends/Perl` imports the subset and its refusals and tests the lexer and parser
directly - the term/operator decisions, every quote and heredoc form, interpolation, precedence and
the outline of what a file declares. perl itself is only the oracle of the Perl layer
(`PerlOracleTests`): `Polypiler.Tests.Acceptance/Perl/Oracle/B/PolypilerOutline.pm`, a compiler
backend of the pinned perl, gives perl's verdict on a file and the outline the frontend gives too -
the subs it defines and the lexicals of every pad in order of declaration - on the fixtures of
`tests/fixtures/perl`, on every `t/**/*.t` and `lib/**/*.pm` of the pinned distribution (downloaded
with its SHA-256 and used as input only) and on copies of them cut in the middle or given an extra
closing brace; `Oracle/shape.pl` gives the shape of perl's op tree for a corpus of expressions over
every precedence level. The frontend's verdict, outline and shapes must be perl's wherever it gives
one.

`PerlSemanticsTests` holds every helper to perl 5.42 over a sample of every kind (86,409 cases of the
operators, `tests/fixtures/perl/semantics/golden/operators.golden`), and `PerlTypingGoldenTests` holds
the translations of every fixture of `tests/fixtures/perl/frontend` to C#, JavaScript, Python and Perl
with their type reports, byte for byte (`tests/fixtures/perl/golden/translations`).

## The runner

`PerlRunner` ([#440](https://github.com/Hawkynt/Polypiler/issues/440), `Polypiler.Core.Verification/Runners`)
is the language runner `perl` on the locked `perl`, built on `LanguageRunnerBase` (`ExecuteFunction`,
`RunVectors`, `Record`) and an `IHelperRunner` (a script as `perl <script>`, a module `Name.pm` as
`perl -I. -MName -e 1`). Perl has no separate compilation, so `Compile` is `perl -c -I.` of every
`.pm` and `.pl` file; a rejection is `PLY0030` with one `PLY1791` per message that names a file and
line. A call runs `polypiler_driver.pl` (`PerlDriverGenerator` in front of the driver and image codec
`Runners/Perl/driver.txt`) with `perl -I.` in a process of its own per operation. The driver
`require`s the module of the sub's package (`Div::div` in `Div.pm`), else every module, and calls the
sub inside a block `eval` in the context the profile names: `perl/5;context=list`, scalar by default
(`PerlSignatures.Context`). The signature always comes from the caller: a sub declares neither types
nor context.

The driver maps the images to Perl values: integers and `char16` are integer scalars, `f32` and `f64`
float scalars (packed bit for bit, NaN payloads included), `bool` `1`/`0`, `utf8` and `utf16` character
strings, `bytes` octet strings, `seq` and `tuple` array references, `record` hash references, `opt`
`undef` or the value; `bigint` and `union` have no value here (`PLY1795`). In list context a `seq` or
`tuple` result is the list the sub returns and any other result its one element. Arguments are passed
as variables, so an `inout` or `out` parameter is read back through the alias `@_` gives. A result's
kind is checked with the core module `B`, never coerced: an integer type takes an integer scalar
(IOK, or the canonical text of an integer) inside its range, so `UV_MAX + 1`, which perl continues as
a float, is `!result-type`, as is `undef` where no `opt` is declared. A `die` follows `PerlTrapTable`:
`Illegal division by zero` and `Illegal modulus zero` are divide-by-zero; a message
`Overflow:`, `IndexOutOfRange:`, `NullReference:`, `ContractViolation:` or `Unreachable:` is that kind's
class; an exception object is `other:<ref>`, any other message `other:` with its non-word characters
removed; the native name is the message without the location perl appends. Output of the sub under
test is `PLY1795`; an `exit` inside it or a module that dies while it loads is `PLY1792`. `RunTests`
runs each `t/*.t` with `perl -Ilib -I.` and reads its TAP: the plan, `ok` and `not ok` (with `# SKIP`
and `# TODO`), `Bail out!`, and a missing or unmet plan as a failure; a failure's message is the
diagnostic block `Test::More` printed. `PerlRunner.Explain` adds `PLY1794` with the call's values after
each `PLY0051`/`PLY0052`. The acceptance tests (`PerlRunnerCaseTests`, `PerlRunnerTests`,
`infra-run-pl.feature`) run in the layer `pyperl` against `tests/fixtures/runner-perl`.
