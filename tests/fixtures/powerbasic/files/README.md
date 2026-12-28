# PowerBASIC file programs

Programs written for the files of the PowerBASIC frontend (#2352): sequential, `RANDOM` and `BINARY`
access, `WRITE` and `INPUT #`, `FREEFILE`, `KILL`, `NAME`, the older form of `OPEN` and the bytes of
`MKI$` to `CVD`, and `FIELDS`: `FIELD` windows filled with `LSET` and `RSET`, a bare `PUT` and `GET`, a
window cut at the end of the record, a record past the end of the file, a `FIELD` variable read in a `SUB`
that shares it, and `SETEOF` cutting and lengthening a file. Each `.expected` is what the program prints when it is built by the pinned
PB-Compiler (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e) for Linux with
`pbc --platform x64` and run in an empty directory, except `RND.expected`: PB-Compiler builds no
`GET` or `PUT` of a whole record for that platform, so its output is worked out from the layout a
record has in memory (two bytes of an `INTEGER`, four of a `LONG`, … in the order of the fields) and
the rules of `RANDOM` access, and checked by hand.

`PRINT #` and `WRITE #` end a line with a carriage return and a line feed, as PowerBASIC 3.50 PBC.EXE
writes it under DOSBox-X (#4080); the x64 build writes a line feed alone. `LEG.expected` is captured from
PBC.EXE, the program's `PRINT` sent to a file. `SEQ.expected` is captured from PBC.EXE too; the program
no longer asks for `EOF` of the file opened `FOR APPEND`, which is error 54 (#4104).

`WRT.expected` is captured from PowerBASIC 3.50 PBC.EXE under DOSBox-X (#3993), the program's `PRINT` sent
to a file and `s2$` in its `DIM` list written `s2 AS STRING`, which PBC.EXE requires: a field without quotes
keeps its trailing blanks (`plain field  `), the blanks before a quoted field are skipped (` q, x `), the
text after a closing quote is the next field (`tail`, so `l` is 0), and the `7` left on that line is what
the `LINE INPUT` after it reads.

`MKCV.expected` is captured from PowerBASIC 3.50 PBC.EXE under DOSBox-X, the program's `PRINT` sent to
a file: `MKE$` is the ten bytes of an x87 extended real (#4088).

`FIELDS.expected` is captured from PowerBASIC 3.50 PBC.EXE under DOSBox-X, the program's `PRINT` sent to
a file. Its record is 15 bytes, the width of its three windows: a window past the end of the record is
error 50 (#4103). It does not print the windows before the first `PUT`, which PBC.EXE leaves as whatever
the buffer held.

`RND.expected` is the x64 output with `LOC` after the `PUT #1, , a` that follows `GET #1, 1` as PBC.EXE
3.50 prints it: 2, the record the `PUT` wrote (#4105).

`BIN.expected` is captured from PowerBASIC 3.50 PBC.EXE under DOSBox-X, the program's `PRINT` sent to a
file. The program seeks to 0 rather than -5 (error 63, #4102), reads with `GET$` rather than `INPUT$`
(error 54 of a BINARY file, #4106) and asks `GET$` for 0 bytes rather than -1 (error 15, #4116).
