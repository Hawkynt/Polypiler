# PowerBASIC file programs

Programs written for the files of the PowerBASIC frontend (#2352): sequential, `RANDOM` and `BINARY`
access, `WRITE` and `INPUT #`, `FREEFILE`, `KILL`, `NAME`, the older form of `OPEN` and the bytes of
`MKI$` to `CVD`. Each `.expected` is what the program prints when it is built by the pinned
PB-Compiler (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76) for Linux with
`pbc --platform x64` and run in an empty directory, except `RND.expected`: PB-Compiler builds no
`GET` or `PUT` of a whole record for that platform, so its output is worked out from the layout a
record has in memory (two bytes of an `INTEGER`, four of a `LONG`, … in the order of the fields) and
the rules of `RANDOM` access, and checked by hand.
