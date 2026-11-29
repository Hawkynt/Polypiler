# DOS COM reader fixtures

These fixtures are original and licensed LGPL-3.0-or-later. The
[manifest](manifest.json) maps the code at linear address `0x1100`,
corresponding to PSP segment `0x0100` and entry offset `0x0100`. The
address is for static inspection. DOS chooses its own segment when
launching the file.

`ORIGIN.COM` checks the PSP exit instruction and the first opcode at
the COM entry. `RET.COM` contains one near return. DOS starts it with
the PSP exit address on the stack.

```asm
org 0x100
cmp word [0], 0x20CD
jne failed
cmp byte [0x100], 0x81
jne failed
mov ax, 0x4C2A
int 0x21
failed:
mov ax, 0x4C02
int 0x21
```

`T26MZ.COM` consists of the bytes `4D 5A B8 2A 4C CD 21` followed
by nineteen zeros. The licensed MS-DOS 6.22 loader reads it as an EXE
header. Truncating it to 25 bytes makes the same prefix execute as
flat COM and return 42.

`NATIVE.BAT` runs the one-byte control before the origin witness and
records its status in `NATIVE.TXT`. Two fresh QEMU 11.1.3 boots with
GNU mtools 4.0.50 produced the pinned trace. The guest setup is the
[existing COMMAND.COM oracle](../../../batch/dos622/README.md).
