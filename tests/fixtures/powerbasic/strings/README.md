# PowerBASIC string, environment and directory programs

`STRINGS` tries the string functions that search a string for another or for the characters of a set at
their edges (#2405): `TALLY`, `EXTRACT$`, `REMOVE$`, `INSTR` and `VERIFY` with an empty match, an empty
set, a start before the string and past it; `REPLACE` into a variable and an array element, `TRIM$`,
`CHR$` of a list, the `ASC` statement outside the string, `LSET` and `RSET` into a dynamic and a
fixed-length string, `DIR$` with masks and its continuation, `ENVIRON$` of a variable that is not set, and
`MKDIR` and `RMDIR` that fail with errors 75 and 76. `STRINGS.expected` is what the program prints when it
is built by the pinned PB-Compiler (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76) for
Linux with `pbc --platform x64` and run in an empty directory.
