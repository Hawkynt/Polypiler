---
name: Java
table: languages
order: 130
dialect: JDK 17 / 21
reads: planned
writes: planned
sources: java
targets:
---

# Java

Syntax layer only (#1683):
`translate --from java` parses Java SE 17 or 21 (`--java-release`,
21 by default) with the frontend's own lexer and a parser generated from the JLS grammar (`java.pgram`,
[ADR 1000](../adr/1000-grammar-described-frontends.md)) - no JDK installed;
javac's parse-only phase is the oracle,
and the verdicts agree on every fixture and on Guava's 3,292 files.
A source javac's parser refuses is `PLY2000` at javac's line and column;
a module declaration is `PLY2001`.
Nothing is imported yet:
a source that parses is refused with `PLY2001` naming the lowering,
which the FE-JAVA issues bring.
