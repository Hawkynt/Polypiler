# 8086 exit instruction fixtures

`decode.asm` covers all eight register selectors for an immediate word move, the first and last
interrupt vectors, and a near return. The source and fixture are LGPL-3.0-or-later.

Use the `nasm` toolchain in [the lock](../../../../../tooling/toolchains.lock) to regenerate the binary
and its captured disassembly.

```sh
nasm -f bin decode.asm -o decode.bin
ndisasm -b 16 -o 0x100 decode.bin > decode.txt
```

| File | SHA-256 |
| --- | --- |
| `decode.bin` | `96bf83edac721f032110f6cdd873728cf724a878510fe814f0ca47fd60c1155a` |
| `decode.txt` | `b8365a1513901bb30612dc3fe96cec0ea860d1a9107a06ba342f686e10ec9475` |

The acceptance example uses [the native exit witness](../../../batch/dos622/PLYRC.COM) from the
MS-DOS 6.22 loader fixture. NASM reproduces its five bytes from these two instructions with
`cpu 8086`, `bits 16` and `org 0x100`.

```nasm
mov ax,0x4c2a
int 0x21
```
