# ADR 0062 — The routine-level oracle of the Z80 and the Intel 8080: kosarev's `z80` package behind a driver process

Area: retro

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#1057](https://github.com/Hawkynt/Polypiler/issues/1057) (`ISA-Z80-SPIKE`) |
| Requirements | [PRD §24](../PRD.md) R4 "where individual CPU semantics and toolchains are verified"; PRD §23.1 (an independent oracle) |

The Z80 oracle [#1055](https://github.com/Hawkynt/Polypiler/issues/1055) and the 8080 oracle
[#1042](https://github.com/Hawkynt/Polypiler/issues/1042) wait for this record.

## Question

Which emulator can run a Z80 routine — and, in a separate CPU mode, an Intel 8080 routine — from a scripted
initial state without a display, report final registers, memory, port accesses and cycle count, run as an
external process under a licence acceptable for CI, and agree with the published `SingleStepTests/z80` vectors
(and, for the 8080, with a published 8080 exerciser)?

## Decision

1. **The oracle is the Python package [`z80`](https://pypi.org/project/z80/) 1.2.0** (Ivan Kosarev, MIT,
   [kosarev/z80](https://github.com/kosarev/z80)): a C++ Z80 and i8080 core with Python bindings, two machine
   classes `Z80Machine` and `I8080Machine`, a T-state counter, and input/output callbacks. It runs as an
   **external process**: a driver of a few dozen lines reads the initial state as JSON on standard input (`cpu`
   `z80` or `8080`, the image and its address, registers, memory blocks, the scripted port reads), calls the
   routine with a return address pushed as `CALL` does, steps until `RET` reaches that address or the step budget
   is spent, and writes the final registers, the port accesses in order, the T-states and the outcome as JSON. A
   port read beyond the script ends the run as `Aborted`, never as a guessed `FFh`. The prototype is
   [`evidence/0062/z80-routine.py`](evidence/0062/z80-routine.py).
2. **The toolchain key is `z80-py`** at version `1.2.0`, added to `tooling/toolchains.lock` by #1055, installed
   with `pip install z80==1.2.0` into the BASIC layer's Python next to `py65` (the 6502 oracle of #1023 is
   installed the same way). Its probe is the driver's `--version`, which prints the package version. The 8080 mode is
   the same key with `"cpu": "8080"`; #1042 adds no key of its own.
3. **The 8080 flag byte** is reported as `PUSH PSW` stores it, `(F & D7h) | 02h`: bits 3 and 5 are 0 and bit 1 is 1
   on the 8080, while the core keeps the register as it computed it.
4. **Coverage:** the documented Z80 instruction set agrees with the vectors in registers, memory, T-states and port
   accesses (table below). Not reproduced are flag bits the Zilog manual leaves undefined: bits 3 and 5 (`F3`/`F5`,
   from MEMPTR/`Q`, and from `PC` while a block instruction repeats) of `SCF`, `CCF`, `BIT n,(HL)`/`(IX+d)`/`(IY+d)`
   and `LDIR`/`LDDR`/`CPIR`/`CPDR`, and `S`, `H` and `P/V` of the repeating block I/O instructions
   `INIR`/`INDR`/`OTIR`/`OTDR`. The issue's criterion ("documented opcodes") leaves these out. #1055 compares `F`
   masked with `D7h` for the first group and with `42h` (`Z` and `N`, the bits the manual defines) for the block
   I/O group. The follow-up [named below](#consequences) records the rest.
5. **Rejected:** `z88dk-ticks`, a CP/M-level emulator with a wrapper, and MAME's debugger, for the reasons in the
   table below.

## Options and evidence

Z80 vectors: [`SingleStepTests/z80`](https://github.com/SingleStepTests/z80) at
`ebe1875d48f374bcfd4b505d8eb8ee751568b5f7` (MIT), all 1 604 files of `v1/`, each cut to the whole cases in its first
60 000 bytes ([`evidence/0062/fetch-sample.py`](evidence/0062/fetch-sample.py)). A case agrees when every register
of `final` (`a b c d e f h l i r ix iy sp pc`, the shadow pairs, `iff1 iff2`) and every byte of its `ram` list are
equal after one instruction, its prefixes included; T-states are compared with the length of its `cycles` list and
port accesses with its `ports` list ([`evidence/0062/z80-vectors.py`](evidence/0062/z80-vectors.py)).
8080: the exercisers of [superzazu/8080](https://github.com/superzazu/8080) at
`274ffd700b81baabea99b0963bc1260b67132185`, `cpu_tests/` (SHA-256 below), run as CP/M programs with BDOS functions
2 and 9 trapped at `0005h` ([`evidence/0062/cpm-exerciser.py`](evidence/0062/cpm-exerciser.py)). Times were taken
on a development machine with a load average far above its core count, so they are upper bounds.

| Candidate | (a) Licence, process use in CI | (b) The scenarios from JSON | (c) Z80 vector agreement | 8080 exercisers | Ports scriptable | (d) On the CI image | (e) Wall time per 100 vectors |
| --- | --- | --- | --- | --- | --- | --- | --- |
| **`z80` 1.2.0 behind a driver** | MIT; permitted, even linking | #1055's checksum routine `AF 86 23 10 FC C9` (`HL=9000h`, `B=4`, bytes `01 02 03 FF`): `Returned`, `A=05h`, `B=0`, `HL=9004h`, 113 T-states; #1042's 8080 routine `AF 86 23 05 C2 01 80 C9`: `Returned`, `A=05h`, `HL=9004h`, `F=57h`, 122 T-states | 67 491 of 68 013 cases agree in every register, `F` included, and every memory byte; 67 926 with `F` masked by `D7h`; T-states 68 013 of 68 013; port accesses 68 013 of 68 013 | `TST8080` "CPU IS OPERATIONAL", `8080PRE` complete, `8080EXM` 25 of 25 PASS, `CPUTEST` "CPU TESTS OK" | yes: each read answered from the script, each write recorded; an unscripted read ends the run `Aborted` | PyPI wheel; `pip` in the BASIC layer, beside `py65` | 9.3 ms (68 013 cases in 6.3 s, one Python process) |
| `z88dk-ticks` (z88dk at `54f1c300f1f527ccf5a6265868deeab3ffd4cef1`, Clarified Artistic) | permitted as a process | not run end to end: its debugger script (`-d -script`) can `set` every register pair, half and `i`/`r`/`iff`/`im` except `F`/`AF`, so an initial flag state needs a modified routine; its `reg` dump has no `I` and `R` | not measured | — | only through its Lua hooks | the `z88dk` suite is not in the lock yet | — |
| CP/M emulator with a generated `.COM` wrapper (`iz-cpm`, `RunCPM`, `tnylpo`) | permitted as a process | not built: the wrapper would have to load every register, call the routine and print the state through BDOS, and the emulators give neither a cycle count nor a port trace | not run | the same exercisers would run | no | no package | — |
| MAME debugger script on a minimal driver | GPL-2.0-or-later / BSD-3 mixed; permitted as a process | not built | not run | — | through the driver | no | — |

The prefix handling of the sample runner matters: the core executes a `DD`/`FD` prefix as a step of its own, so the
runner steps until the index prefix state is back to `HL` (at most 16 steps) before it compares; without that,
49 % of the cases (33 524 of 68 013) looked like disagreements.

Exerciser files (SHA-256): `TST8080.COM` `9561c6fb6c99efe3de00eb77e4044fd102151058b39ac2d7bce10483838a08e7`,
`8080PRE.COM` `18eb3c79cba42c0718f160be6a1853cb64cdce7aa47d65780189a57bdd98c4e0`, `8080EXM.COM`
`6e3286e11bb1a8f47b8ee1280b4a067be813193363e3223c99b0d21912f44aeb`, `CPUTEST.COM`
`e61a9a75348c774486c2207080ea4effbf6c2367fdace31b0731081a4144030b`. Their output is in
[`8080exm.log`](evidence/0062/8080exm.log), [`tst8080.log`](evidence/0062/tst8080.log),
[`8080pre.log`](evidence/0062/8080pre.log) and [`cputest.log`](evidence/0062/cputest.log); `8080EXM` took
632 s. None of them comes with a licence that permits redistribution: `TST8080` is "(C) 1980" Microcosm Associates,
`CPUTEST` "(C) 1981" Supersoft Associates, and `8080PRE`/`8080EXM` are Ian Bartholomew's adaptation of Frank
Cringle's GPL-2.0 `zexlax`. #1042 therefore fetches them from the pinned commit above and checks the SHA-256 values,
and does not vendor them.

#1042's mode probe `3E 7F C6 01` (then `C9`) returns the flag byte `92h` with `"cpu": "8080"` and `94h` (parity/overflow
set) with `"cpu": "z80"`, 24 T-states in both.

The 522 cases that differ fall into 22 opcode files, and in each of them only `F` differs:

| Opcodes | Cases | Bits that differ |
| --- | --- | --- |
| `37` `SCF`, `3F` `CCF`, and the same after a `DD`/`FD` prefix | 112 | `F3`/`F5` (`Q`) |
| `CB 46`..`CB 7E` `BIT n,(HL)` | 215 | `F3`/`F5` (MEMPTR) |
| `ED B0`/`B1`/`B8`/`B9` `LDIR`, `CPIR`, `LDDR`, `CPDR` | 86 | `F3`/`F5` (from `PC` while repeating) |
| `ED B2`/`B3`/`BA`/`BB` `INIR`, `OTIR`, `INDR`, `OTDR` | 109 | `F3`/`F5`; in 87 cases also `H` or `P/V`, which the Zilog manual leaves undefined for these instructions |

With `F` masked as decision 4 describes, all 68 013 cases agree.

## Consequences

- #1055 and #1042 can be worked once their other blockers close: emulator `z80` 1.2.0 (PyPI, MIT), toolchain key
  `z80-py`, the driver of decision 1 (its source under
  `Polypiler.Core.Verification/Emulators/Resources/z80-driver/`, installed with the package by the BASIC layer),
  probe `z80-driver --version`. Their issue texts name them.
- #1055 compares `F` masked as decision 4 describes; reproducing the masked bits is the follow-up issue drafted
  with this record.
- `z88dk-ticks` stays a candidate for a second opinion on cycle counts once the `z88dk` key exists (#1052); it is
  not an oracle.

## Reproduce

```sh
python3 -m venv venv && ./venv/bin/pip install z80==1.2.0
python3 evidence/0062/fetch-sample.py SingleStepTests/z80 ebe1875d48f374bcfd4b505d8eb8ee751568b5f7 vz80 "$(paste -sd, evidence/0062/z80-names.txt)" 60000
./venv/bin/python evidence/0062/z80-vectors.py vz80 z80-agreement.json
./venv/bin/python evidence/0062/cpm-exerciser.py 8080 8080EXM.COM
echo '{"cpu":"z80","image":"AF8623 10FCC9","at":32768,"regs":{"hl":36864,"b":4},"memory":{"0x9000":"010203FF"}}' | ./venv/bin/python evidence/0062/z80-routine.py
```
