# Third-party notices

## PB-Compiler — LGPL-3.0-or-later

Origin: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76
Licence: LGPL-3.0-or-later

The PowerBASIC frontend converts from Hawkynt's PB-Compiler, commit `0d73acbea185a2597357d53f7ce9acb44758ba76`:

- `Lowering/PbHelpers.cs`: the string functions (`LEFT$`, `RIGHT$`, `MID$` and the `MID$` statement, `INSTR`,
  `UCASE$`, `LCASE$`, `LTRIM$`, `RTRIM$`, `ASC`, the fixed-length store), `VAL`, the text of a number (`STR$` and
  `PRINT`, after `PortableRuntime.Numbers.cs`) and the print zones, `TAB` and `SPC` of
  `PowerBasic.Compiler/Runtime/Portable/PortableRuntime.Strings.cs`, `PortableRuntime.Numbers.cs` and
  `PortableRuntime.Text.cs`, written again in PowerBASIC;
- `Parsing/powerbasic.pgram` and `Parsing/PbLexer.cs`: the statement forms and the lexical rules (type suffixes,
  radix literals, metastatements) of `PowerBasic.Compiler/Syntax`;
- `tests/fixtures/powerbasic/programs`: the golden programs of `tests` and their expected output, unchanged.

Source: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76

Copyright Hawkynt. Licensed under GNU Lesser General Public License version 3 or later; see the repository's
`LICENSE`.
