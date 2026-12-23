# PowerBASIC numbers as the x87 computes them

`NUMERIC` tries the numeric rules of #246:
- **FIX (`@`):** stores rounded to `pbvFixDigits` fraction digits, a tie to the even one. Its value computes as an `EXT`. `CFIX`, `SIZEOF` and a changed `pbvFixDigits` are covered.
- **BCD (`@@`):** an `EXT` that keeps the binary noise of a `SINGLE`.
- **Internal variables:** the screen's internal variables, such as `pbvScrnCols`.
- **Integer arithmetic:** integer `+`, `-` and `*` print as the `SINGLE` or `DOUBLE` PowerBASIC types them (`30000 * 30000` is `9E+8`). Their full value still reaches a store.
- **Division:** the type of `/` follows its operands.
- **QUAD:** prints through the formatter of the reals.
- **Literals:** a float literal is a `DOUBLE` when a `SINGLE` cannot hold its magnitude.
- **`CASE IS`:** `IS` is an ordinary variable, not the keyword.

`NUMERIC.expected` is what the program prints when it is built by the pinned PB-Compiler (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64` and run in an empty directory.
