# DOS COM exit-status fixtures

Four COM programs that end through DOS interrupt 21h function 4Ch, whose status is `AL`
([MS-DOS Encyclopedia, Interrupt 21H Function 4CH](https://msarchive.pcjs.org/mspl13/msdos/encyclopedia/section5/)).
`DosComExitRecovery` recovers each one to a function `exit_status`. The sources and binaries are
original and licensed LGPL-3.0-or-later.

| File | Bytes | Status | What it covers | SHA-256 |
| --- | --- | --- | --- | --- |
| `ES0.COM` | `B8 00 4C CD 21` | 0 | the lowest status | `f4ee8102c22efb02332d679649d248c5a6e88d5e31dbd774fb045af1dc28a2d6` |
| `ES1.COM` | `B8 FF 4C B8 01 4C CD 21` | 1 | the last `AX` write wins | `a15209b71d81ed5d1babfae75626ca761fe8204a3515d712798548833b83b8e4` |
| `ES255.COM` | `B8 FF 4C CD 21` | 255 | the highest status | `f59c9af2570ead1a4a4407d46b91351b5538df36908de184f9c8119b363c8b0e` |
| `ES42.COM` | `B8 2A 4C CD 21 90` | 42 | a byte after the exit is never decoded | `e0544bceab8fe6f1f2b7d70023e30d724daa9e419732363d4529a3453145b2a8` |

Each `ESn.ASM` assembles to its COM file with the `nasm` toolchain in
[the lock](../../../../../tooling/toolchains.lock):

```sh
nasm -f bin ES42.ASM -o ES42.COM
```

Each `ESn.json` is the manifest: the explicit `com` container at linear address `0x1100`, which is
PSP segment `0x0100` and entry offset `0x0100`.

`NATIVE.BAT` runs the four programs under the licensed MS-DOS 6.22 guest of the
[COMMAND.COM oracle](../../../batch/dos622/README.md) and writes each status it observes through
`ERRORLEVEL` to `TRACE.TXT`. `EXPECTED.TXT` is the trace a run must produce, statuses 255, 0, 1 and 42
in that order. The `ExternalInterop` test `DosComExitNativeTests` boots the guest when
`POLYPILER_MSDOS622_BOOT_IMAGE` names the boot floppy and compares the whole trace with it.
