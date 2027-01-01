---
name: C
table: languages
order: 40
dialect: C11 / C17 / C23
reads: partial
writes: planned
sources: c
targets:
---

# C

Parse only,
no import yet (#1681):
`translate --from c` parses C17 with the frontend's own lexer and a parser generated from the ISO C grammar (`c.pgram`, [ADR 1000](../adr/1000-grammar-described-frontends.md)),
with no clang installed.
Every source that parses is refused naming the lowering,
which comes with the FE-C issues.
`clang -std=c17 -fsyntax-only` is the oracle:
the verdicts agree,
to clang's line and column,
on all 143 fixtures and 410 snippets.
Typedef names are tracked through scopes and the typedefs of the standard headers.
Refused by name (`PLY1301`):
C23 spellings,
GNU extensions,
preprocessor directives other than `#include`,
`#pragma` and `#line`,
headers the standard does not name,
K&R definitions and `_Complex`.
