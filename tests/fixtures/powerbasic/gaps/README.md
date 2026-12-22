# PowerBASIC statements of the differential battery

`GAPS` tries what the programs of PB-Compiler's differential battery used and the frontend did not read
(#2408): `BIT SET`, `BIT RESET` and `BIT TOGGLE` on a bit outside the variable, `CVI` and `CVL` at a
position, bounds written with a colon, `DIM HUGE`, `DIM DYNAMIC`, `DIM STATIC` and `DIM VIRTUAL`, records
compared with `=` and `<>` (a negative zero differs from zero), `SIZEOF`, comparison operators written with
a blank or a tab between their characters, and names with a period that name no record. `GAPS.expected` is
what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64`.
