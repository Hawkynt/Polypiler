# PowerBASIC array programs

Programs for arrays passed to procedures and the array fields of a `TYPE` (#2356): arrays of numbers,
strings and records passed by reference, two dimensions, forwarded on, resized and erased by the callee,
a shared array and a `STATIC` array passed on, and array fields with constant and variable subscripts,
records as elements, copies, `SWAP`, `PUT` and `GET`. `SORTSCAN` tries `ARRAY SORT` and `ARRAY SCAN`
over integers, words, doubles and strings: a start element, `FOR`, `DESCEND`, `TAGARRAY`, a `FROM ... TO`
window of characters and every relation. `SHARRAY` resizes a shared dynamic array in a procedure, keeps `STATIC`
dynamic arrays of numbers and strings between calls, passes both to a procedure that resizes them
and `REDIM`s a shared array of two dimensions in a procedure. `ARRPARAM` is PB-Compiler's
`tests/idioms/ARRPARAM.BAS`, copied unchanged (LGPL-3.0). Each `.expected` is what the program prints
when it is built by the pinned PB-Compiler (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e)
for Linux with `pbc --platform x64` and run in an empty directory.
