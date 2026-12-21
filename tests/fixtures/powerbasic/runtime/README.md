# PowerBASIC run-time library programs

Programs for the run-time library's random numbers and screen (#2357). `RANDOM` draws with `RND`, `RND(n)`
and `RND(a, b)` before any seed and after `RANDOMIZE` with a positive, a negative, a zero and a fractional
seed. `CURSOR` moves the cursor with `CLS` and `LOCATE`, reads it with `POS` and `CSRLIN` past the bottom of
the screen and across a line end inside a string, goes by it with `TAB` and the print zones, and runs
`COLOR`, `WIDTH`, `PALETTE`, `DELAY` and `SLEEP`, which uses up a key of `CURSOR.IN`. Each `.expected` is
what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64` and run
in an empty directory with its `.IN` as standard input. The clock and the program's arguments are the
host's, so `TIMER`, `TIME$`, `DATE$`, `RANDOMIZE` without a seed and `COMMAND$` are checked by unit tests
on a fixed host instead.
