# PowerBASIC error programs

Programs written for the error handling of the PowerBASIC frontend (#2355): `ON ERROR GOTO` with
`RESUME`, `RESUME NEXT` and `RESUME label`, `ON ERROR RESUME NEXT`, `ON ERROR GOTO 0`, `ERROR`, `ERR`,
`ERL` and `ERRCLEAR`, in the main program, in a `SUB` and in a `FUNCTION`, inside blocks and loops and
around a `GOSUB`. `EXITFAR` leaves recursive and nested procedures with `EXIT FAR` (#2358), past a
procedure's own handler, to the label of `EXIT FAR AT` in the main program and in a `SUB`. `CHECKS` switches on `$ERROR OVERFLOW`, `BOUNDS` and `STACK` (#2465) and handles the errors 6, 9 and 201 they raise. `ERRORS` is PB-Compiler's `tests/idioms/ERRORS.BAS`, copied unchanged (LGPL-3.0). Each
`.expected` is what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64` and
run in an empty directory.
