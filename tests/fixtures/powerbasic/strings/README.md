# PowerBASIC string, environment and directory programs

`STRINGS` tries the string functions that search a string for another or for the characters of a set at
their edges (#2405): `TALLY`, `EXTRACT$`, `REMOVE$`, `INSTR` and `VERIFY` with an empty match, an empty
set, a start before the string and past it; `REPLACE` into a variable and an array element, `TRIM$`,
`CHR$` of a list, the `ASC` statement outside the string, `LSET` and `RSET` into a dynamic and a
fixed-length string, `DIR$` with masks and its continuation, `ENVIRON$` of a variable that is not set, and
`MKDIR` and `RMDIR` that fail with errors 75 and 76. `ASCIIZ` tries `ASCIIZ * n` strings (#2358): a
value cut to n - 1 characters and at its first NUL, `LEN` and `SIZEOF`, a field of a `TYPE` written with
`PUT` as its characters and NULs and read back with `GET`, a field whose bytes hold no NUL, and a variable
passed to a `STRING` parameter. Each `.expected` is what the program prints when it is built by the pinned
PB-Compiler (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with
`pbc --platform x64` and run in an empty directory.

`ASCIIZ` writes and reads its records at byte 0 of a BINARY file, where PowerBASIC 3.50 counts the position
of `GET` and `PUT` from (#4116).
