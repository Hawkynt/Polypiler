# DOS COM exit-emission fixtures

The inputs and references of the 8086 DOS COM exit emitter (#1652), `DosComExitEmitter`. The sources
are original and licensed LGPL-3.0-or-later.

| File | What it is |
| --- | --- |
| `RUN.PL` | The Perl input: `sub Run { return 42; }` under `use strict; use warnings;`. |
| `RUN.CONTRACT` | Its explicit contract, `Run.return: i32`. |
| `EXIT.ASM` | The NASM source of the exit stub, with the status as the compile-time define `STATUS`. |
| `golden/nasm-statuses.txt` | One line `<status> <bytes>` for every status from 0 to 255: what NASM 3.02 (`nasm` in [the lock](../../../../../tooling/toolchains.lock)) assembles from `EXIT.ASM`. |
| `NATIVE.BAT` | Runs `S0.COM`, `S1.COM`, `S254.COM`, `S255.COM` and `S42.COM` under the licensed MS-DOS 6.22 guest of the [COMMAND.COM oracle](../../../batch/dos622/README.md) and writes each status `ERRORLEVEL` reports to `TRACE.TXT`. |
| `EXPECTED.TXT` | The trace that run must produce. |

The NASM reference was made with

```sh
for s in $(seq 0 255); do
  nasm -f bin -DSTATUS=$s EXIT.ASM -o EXIT.COM
  printf '%d %s\n' $s "$(od -An -tx1 -v EXIT.COM | tr -s ' ' | sed 's/^ //; s/ $//' | tr a-f A-F)"
done > golden/nasm-statuses.txt
```

and NASM refuses `EXIT.ASM` without `-DSTATUS`. For status 42 the bytes are `B8 2A 4C CD 21`, the
pinned [`PLYRC.COM`](../../../batch/dos622/PLYRC.COM) (SHA-256
`ef892afebf7fabb6142f6f024536a9c51bc48f3b2158a060c7ba1eae0dcaa956`).

The `EndToEnd` tests of the BASIC layer assemble `EXIT.ASM` with NASM for every status, disassemble
the emitted program with NDISASM and run the emitted programs in DOSBox-X. The `ExternalInterop` test
`DosComExitEmitOracleTests.NativeDos_ExitsWithTheEmittedStatuses` boots the genuine guest when
`POLYPILER_MSDOS622_BOOT_IMAGE` names the boot floppy and compares the whole trace with
`EXPECTED.TXT`.
