# Token codec fixtures (#1008)

Each `<name>.txt` is a listing in the text form of the token codec: upper-case keywords and letters,
`{$XX}` for a byte with no printable character, `{pi}` for the token `$FF`. Each `<name>.prg` beside it
is what the independent tokenizer made of it: `petcat -w2 -l 0801` of VICE 3.10 (the `petcat` key of
`tooling/toolchains.lock`), fed the same listing with the case of every letter outside `{…}` swapped,
`{$XX}` in lower case and `{pi}` written `~`, the spellings petcat reads (`Petcat.ToPetcatText`).

| Fixture | What it covers |
| --- | --- |
| `keywords` | every token `$80`-`$CB` and `$FF` once, `DATA` and `REM` at the ends of their lines |
| `strings` | keywords, `:` and π inside strings, control codes, an unclosed quote |
| `rem-data` | keywords, quotes and colons after `REM` and inside `DATA` items, `DATA` with nothing after it |
| `spaces` | blanks kept as stored, keywords inside identifiers, `GO TO` against `GOTO` |
| `graphics` | shifted letters, graphics characters, the pound sign and the arrows inside strings |

Not here, because petcat differs from the ROM on purpose or by design, and the unit tests hold them:
`?` for `PRINT` (petcat keeps the `?`), blanks between the line number and the first statement (petcat
drops them while typing, as the machine does, yet a stored line can start with them), bytes `$80` and
above after `REM` or inside `DATA` (petcat lists them as keywords, as `LIST` does; the codec writes them
as `{$XX}` so that the listing tokenizes back to the same bytes).
