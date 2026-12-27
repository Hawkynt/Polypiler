# PowerBASIC low-level programs

Programs for the low-level constructs of #2358. `PEEKPOKE` reaches memory by segment and offset:
`PEEK` of memory nothing wrote, `POKE` of values outside a byte, `PEEKI` and `PEEKL` of bytes with the
sign bit set, the same byte through two segments, an address past the first megabyte and an offset of
-1, `POKE$` and `PEEK$`, and arrays laid over memory with `DIM ... AT` - of two dimensions, of `SINGLE`,
`QUAD`, `DOUBLE` and `WORD`, erased, and one in a `SUB`. `UNIONS` overlays fields: a `DWORD` with a
record of two `WORD`s, an array of bytes, a fixed string and a `SINGLE`, a union inside a `TYPE`, a
`DOUBLE` with a `QUAD`, an array of unions, a copy and a union passed to a `SUB`. `POINTERS` reads and
writes through `INTEGER`, `BYTE`, `DOUBLE`, `LONG` and record pointers, with an index and a field, takes
`VARPTR` of fields and of the elements of an array of two dimensions, passes a pointer `BYVAL` for a
parameter passed by reference and a variable whose address is taken by reference to a `SUB` and a
`FUNCTION`, grows an array of two dimensions with `REDIM PRESERVE`, and goes to labels by `CODEPTR32`
with `GOSUB DWORD` and `GOTO DWORD`. `MEMMODEL` dimensions `VIRTUAL` arrays, which `FRE(-11)` sees
take expanded memory, and a `HUGE` one past 64 KB that `ERASE` keeps the bounds of, and asks `FRE` the
other ways. `INTRPTS` sets registers with `REG` and asks DOS and the BIOS through `CALL INTERRUPT` for
the version, characters out, keys of `INTRPTS.IN`, the cursor, the date, the time and the timer ticks, a
service neither has and the end. `ASMOPS` runs inline assembler on the registers and on `WORD`, `INTEGER`
and `BYTE` variables: moves, sums and differences with their carry, a loop on `JNZ`, `MUL`, `DIV` and
`IDIV` after `CWD`, the shifts, `PUSH` and `POP`, signed and unsigned jumps, `ADC`, `XCHG`, `NEG`, `NOT`,
`INC` and `INT 21h`. `STRLOC` pushes a string's handle and calls the string manager's `GetStrLoc`, as
PB-Compiler's `DIFF20` does, reads the first character and the length, writes a character through the
pointer and asks `GetStrLen`. Each `.expected` but `STRLOC.expected` is
what the program prints when it is built by the pinned PB-Compiler
(Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with `pbc --platform x64` and
run in an empty directory.
`pbc --platform x64` cannot build `STRLOC`, since `GetStrLoc` is not a symbol of that target: its first line
is what PB-Compiler's `BackendInlineAsmTests.InlineAsm_GivenTheStringManagerAbiCalledByName_ThenTheHandleResolvesToItsCharacters`
asserts for the same block, and the others follow its docs/BACKENDS.md: a write through the pointer
changes the string, and `GetStrLen` answers the length.
