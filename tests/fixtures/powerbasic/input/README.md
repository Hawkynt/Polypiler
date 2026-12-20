# PowerBASIC keyboard programs

Programs for the keyboard read from standard input (#2353): `INPUT` with a prompt and a semicolon, with a
prompt and a comma and without one, several fields on a line and a field that waits for the next line,
quoted fields, a record field, an array element and a fixed-length string as targets, `LINE INPUT`,
`INPUT$` and `INKEY$`, and the end of the input. Each `.IN` is the program's standard input, and each
`.expected` is what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76) for Linux with `pbc --platform x64` and
run in an empty directory with that input.
