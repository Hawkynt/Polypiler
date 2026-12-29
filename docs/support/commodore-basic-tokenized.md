---
name: Commodore BASIC tokenized
table: formats
order: 370
dialect: C64 PRG; VIC-20, C128
reads: planned
writes: planned
sources:
targets:
---

# Commodore BASIC tokenized

C64 PRGs split into lines (#1005);
the BASIC V2 token codec lists a line's bytes as `LIST` shows them and tokenizes the text back as the ROM does,
byte-exact both ways and checked against `petcat` (#1008);
no statements are parsed yet.
