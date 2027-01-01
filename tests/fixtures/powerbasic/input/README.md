# PowerBASIC keyboard programs

Programs for the keyboard read from standard input (#2353): `INPUT` with a prompt and a semicolon, with a
prompt and a comma and without one, several fields on a line,
quoted fields, a record field, an array element and a fixed-length string as targets, `LINE INPUT`,
`INPUT$` and `INKEY$`, and the end of the input. Each `.IN` is the program's standard input, and each
`.expected` is what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64` and
run in an empty directory with that input. The exception is the quoted field `  "a, b"`: it reads `a, b`, the blanks before the quote skipped, as
PowerBASIC 3.50 PBC.EXE reads a quoted field of a file under DOSBox-X (#3993); the keyboard of PBC.EXE
cannot be fed a quote there, so that is the file's behaviour. Each `INPUT` takes its fields from one line, as PowerBASIC 3.50
PBC.EXE does (#4107), so `KEYS.IN` gives `INPUT p, q` both on one line.
