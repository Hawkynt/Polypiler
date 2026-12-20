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
- `Lowering/PbFileHelpers.cs` and `Lowering/PbLowerer.Files.cs`: the files - the modes of `OPEN`, the
  layout of sequential, `RANDOM` and `BINARY` files, `INPUT #`, `WRITE` and the error numbers - of
  `PortableRuntime.Files.cs`, `PortableRuntime.Fields.cs` and `PortableRuntime.Text.cs`, written again in
  PowerBASIC;
- `Lowering/PbRuntimeHelpers.cs` and `Lowering/PbLowerer.Runtime.cs`: the generator of `RND` and its seeds,
  the clock (`TIMER`, `TIME$`, `DATE$`, `DELAY`, `SLEEP`), `COMMAND$` and the cursor (`CLS`, `LOCATE`,
  `CSRLIN`) of `PortableRuntime.Random.cs`, `PortableRuntime.Clock.cs` and `PortableRuntime.Process.cs`,
  written again in PowerBASIC;
- `Lowering/PbStringHelpers.cs` and `Lowering/PbLowerer.Strings.cs`: `TALLY`, `EXTRACT$`, `REMOVE$`, `VERIFY`,
  `INSTR ANY`, `REPLACE`, `LSET`, `RSET`, the `ASC` statement and the mask of `DIR$` of `PortableRuntime.Text.cs`,
  `PortableRuntime.Strings.cs` and `PortableRuntime.Directory.cs`, written again in PowerBASIC;
- `Lowering/PbLowerer.ArrayStatement.cs`: the insertion sort, the scan and the `FROM`/`TO` window of
  `ARRAY SORT` and `ARRAY SCAN` of `Runtime/Portable/PortableRuntime.Sort.cs` and `Ir/IrLowering.cs`, written again
  as PowerBASIC loops;
- `Lowering/PbLowerer.Errors.cs`: `ON ERROR`, `RESUME`, `ERRCLEAR` and `ERL` as `Ir/IrLowering.cs` and
  `Runtime/DosRuntime.LowLevel.cs` (`rt_raise`) have them;
- `Parsing/powerbasic.pgram` and `Parsing/PbLexer.cs`: the statement forms and the lexical rules (type suffixes,
  radix literals, metastatements) of `PowerBasic.Compiler/Syntax`;
- `tests/fixtures/powerbasic/programs`: the golden programs of `tests` and their expected output, unchanged.
- `tests/fixtures/powerbasic/errors/ERRORS.BAS` and `tests/fixtures/powerbasic/arrays/ARRPARAM.BAS`: the programs of
  `tests/idioms`, unchanged.

Source: https://github.com/Hawkynt/PB-Compiler/tree/0d73acbea185a2597357d53f7ce9acb44758ba76

Copyright Hawkynt. Licensed under GNU Lesser General Public License version 3 or later; see the repository's
`LICENSE`.

## FreeBASIC runtime library — LGPL-2.1-or-later with the static linking exception

Origin: https://github.com/freebasic/fbc/tree/03b4c6d6ee37be65d153d41e52b5888cbedbe0d3
Licence: LGPL-2.1-or-later

The library carries this exception to the GNU LGPL version 2 or later, to allow linking to it statically: "As a special
exception, the copyright holders of this library give you permission to link this library with independent
modules to produce an executable, regardless of the license terms of these independent modules, and to copy and
distribute the resulting executable under terms of your choice, provided that you also meet, for each linked
independent module, the terms and conditions of the license of that module."

- `Lowering/PbUsingHelpers.cs`: `PRINT USING` - the literal text, the string fields and the numeric field of
  `src/rtlib/io_printusg.c` - written again in PowerBASIC;
- `Polypiler.Tests/Frontends/PowerBasic/PowerBasicUsingTests.cs`: formats and expected texts of
  `tests/string/print_using.bas` and of the manual's `PRINT USING` page.

Copyright the FreeBASIC development team.
