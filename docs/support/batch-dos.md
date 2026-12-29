---
name: MS-DOS Batch
table: languages
order: 100
dialect: `dos622`, COMMAND.COM 6.22
reads: partial
writes: partial
sources: batch
targets: batch:dos622
---

# MS-DOS Batch

`--batch-dialect dos622` lifts closed ASCII CRLF scripts with literal and template `SET`,
case-sensitive `IF` string and `ERRORLEVEL` comparisons,
eight-character label lookup,
`CALL` and direct batch transfers over declared companion files,
`%0`–`%9` and unqualified `SHIFT`,
and `ECHO` output.
`--profile dos622` emits standalone pure-ASCII CRLF `COMMAND.COM` 6.22 batch files (zero `cmd.exe` extensions,
zero VBScript/external scripting engines;
`<= 8`-char unique labels,
`<= 127`-byte expanded lines,
`<= 32,768`-byte environment budget) covering 32-bit and 64-bit integer/bitwise/checked arithmetic from the IR's limb library at 4-bit limbs over on-demand nibble lookup tables (ADR 0303),
non-recursive computed `GOTO` calls and register-window save/restore recursion,
flat linear-memory heap and string pool for arrays/structs/classes/properties/inheritance/virtual & interface dispatch/generics/closures/delegates/enums/optionals/collections/restartable iterators/fused LINQ/exceptions & `using`/cooperative `Task`/`async`/`Task.WhenAll`/`Console.WriteLine` stdio/spans/bounded pointers/BMI2 bit permutations,
while keeping eight-digit hexadecimal `PLYRESULT` records and exact `494`/`495`/`496` environment budgeting on parameterless Int32 kernels;
foreign P/Invoke (`[DllImport]`),
`BigInt`,
floating-point types,
and environment overflow are refused with `PLY2851`.
Run generated code in a fresh `COMMAND.COM /E:32768 /C KERNEL.BAT` child with at most 1,024 bytes of inherited environment entries.
