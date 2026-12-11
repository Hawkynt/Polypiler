# ADR 0061 — The routine-level oracle of the 65C816: the m65c816 core behind a driver process

Area: retro

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#1037](https://github.com/Hawkynt/Polypiler/issues/1037) (`ISA-65C816-SPIKE`) |
| Requirements | [PRD §24](../PRD.md) R4 "where individual CPU semantics and toolchains are verified"; PRD §23.1 (an independent oracle) |

The 65C816 oracle [#1035](https://github.com/Hawkynt/Polypiler/issues/1035) and, through it, the
65C816 emitter [#1034](https://github.com/Hawkynt/Polypiler/issues/1034) wait for this record.

## Question

Which 65C816 emulator can run a routine from a scripted initial machine state without a display,
report final registers, memory and cycle count, be invoked as an external process under a licence
that allows it in CI, and agree with the published `SingleStepTests/65816` vectors?

## Decision

1. **The oracle is [`m65c816`](https://crates.io/crates/m65c816) 0.2.4** (Michael Harrow,
   `MIT OR Apache-2.0`, [harrowm/m65c816](https://github.com/harrowm/m65c816)), a cycle-counting
   65C816 core, run as an **external process**: a driver program of a few dozen lines that reads the
   initial state as JSON on standard input, calls the routine with a return address pushed as `JSR`
   does, steps until the `RTS` reaches that address or the step budget is spent, and writes the final
   registers, the touched memory, the cycle count and the outcome as JSON. The prototype of that
   driver is [`evidence/0061/m65c816-routine.rs`](evidence/0061/m65c816-routine.rs).
2. **The toolchain key is `m65c816`**, added to `tooling/toolchains.lock` by #1035 at version
   `0.2.4`, built with the pinned `rust` toolchain from the crate of that exact version
   (`cargo install` of the driver with `m65c816 = "=0.2.4"`), and installed by the Rust layer
   (`tooling/ci/layers/rust.yaml`), which already has the compiler. Its probe is the driver's
   `--version`, which prints the crate version it was built with. The core is linked into the driver,
   which stays a test-time process: no part of it enters a `Polypiler.*` project or an output.
3. **The emulator coverage file of #1035** records, per opcode and mode (`<opcode>.e` / `<opcode>.n`),
   the cases of the vendored `SingleStepTests/65816` sample the driver reproduces. In the sample below
   511 of the 512 files agree in every case; the exception, one case of `44.n` (`MVP`), is due to
   the vector format, not the core (see "Evidence"); #1035 runs a block move as a routine to its end
   and marks the two block moves as checked by routine, not by single step.
4. **Rejected:** VICE `xscpu64`, the `py65816` fork of py65, the Lua runner of Mesen 2 and the
   bsnes/higan cores, and synthesising routine-level expectations from single steps (option 4), for
   the reasons in the table below.

## Options and evidence

The sample is the first 60 000 bytes of each of the 512 files of
[`SingleStepTests/65816`](https://github.com/SingleStepTests/65816) at
`307c63f5673c8c6b861c52f71ddb89212a227480` (MIT), cut to whole cases: **58 752 cases**, between 90 and
160 per file, both modes, all 256 opcodes
([`evidence/0061/fetch-sample.py`](evidence/0061/fetch-sample.py)). A case agrees when every register
of `final` (`pc s p a x y dbr d pbr e`) and every byte of its `ram` list are equal after one
instruction; the cycle count is compared separately with the length of the case's `cycles` list.
Times were taken on a development machine with a load average far above its core count, so they
are upper bounds.

| Candidate | (a) Licence, process use in CI | (b) The 14-byte scenario of #1035 from JSON | (c) Vector agreement | Cycles | (d) On the CI image | (e) Wall time per 100 vectors |
| --- | --- | --- | --- | --- | --- | --- |
| **`m65c816` 0.2.4 behind a driver** | MIT OR Apache-2.0; permitted, even linking | `Returned`, `c = 0x8000`, `e = 1`, 25 cycles | **58 751 / 58 752** (99.998 %); 511 of 512 files complete | 58 751 / 58 752 | crates.io; built with the locked `rust` in the Rust layer | 14.8 ms (one process for all cases) |
| `py65816` ([tmr4/py65816](https://github.com/tmr4/py65816) at `530658b4fd848c69bfb2065f8e9bb5e70ef5d2a9`), a py65 fork | BSD-3-Clause of py65 for the code it took; the repository states no licence of its own for the rest (GitHub: `NOASSERTION`) | not tried: (c) already disqualifies it | 55 427 / 58 752 (94.3 %); emulation mode 91.9 %, native 96.9 %; 417 of 512 files complete | 33 535 / 58 752 (57 %) | not on PyPI; a git checkout | 11.6 ms (in process) |
| VICE `xscpu64` (SuperCPU, GPL-2.0-or-later, key `vice`) | permitted as a process | not run | not measured case by case: the SuperCPU's memory map puts the 6510 port, the BASIC and KERNAL ROMs and the I/O area into bank 0 and ROM into banks `$F6`–`$FF`, and **10 174 of the 58 752 cases (17.3 %)** touch one of those addresses, so they cannot even be loaded as RAM | — | yes (`vice` in the BASIC layer) | — |
| Mesen 2 Lua test runner (GPL-3.0), bsnes/higan cores | permitted as a process | not run | not run | — | no package; a SNES system around the core, whose memory map has the same problem as `xscpu64` | — |
| Option 4: chained single-step vectors | — | — | — | — | — | — |

Option 4 was rejected in advance by the issue unless options 1–3 all failed; they did not.

`py65816`'s numbers are with its emulation-mode stack pointer read as `$01xx`; read as it stores it,
without the page, its emulation-mode agreement is 0.5 %
([`evidence/0061/py65816-vectors.py`](evidence/0061/py65816-vectors.py),
[per-file table](evidence/0061/py65816-agreement.txt)).

The one case `m65c816` does not reproduce is `44 n` (`MVP`) number 1: `SingleStepTests` stops a block
move after a fixed number of cycles, in the middle of the move, while a driver that steps one whole
instruction runs it to the end ([per-file table](evidence/0061/m65c816-agreement.txt): file, cases,
agreeing, cycle counts agreeing, first differing field). The crate's own suite
([README](https://github.com/harrowm/m65c816#readme)) runs the full 5.08 million cases with the
cycle-by-cycle bus trace and states agreement on all of them.

## Consequences

- #1035 can be worked once its other blockers, [#1036](https://github.com/Hawkynt/Polypiler/issues/1036) and [#1033](https://github.com/Hawkynt/Polypiler/issues/1033), close: emulator `m65c816` 0.2.4, toolchain key
  `m65c816`, the driver of decision 1 (its source under `Polypiler.Core.Verification/Emulators/Resources/m65c816-driver/`, where #1035 puts the driver, built by the Rust layer),
  probe `m65c816-driver --version`. Its issue text names them.
- No follow-up issue for uncovered opcodes is needed: the core covers all 256 opcodes in both modes.
  The block moves are checked by routine (decision 3).
- `py65816` may serve as a second opinion for native mode only; it is not an oracle.

## Reproduce

```sh
python3 evidence/0061/fetch-sample.py SingleStepTests/65816 307c63f5673c8c6b861c52f71ddb89212a227480 v65816 "$(python3 -c "print(','.join(f'{i:02x}.{m}.json' for i in range(256) for m in 'en'))")" 60000
cargo build --release --manifest-path evidence/0061/Cargo.toml
./target/release/m816run v65816 > m65c816-agreement.txt
echo '{"image":"18 FB C2 30 A9 FF 7F 18 69 01 00 38 FB 60","at":32768,"e":1}' | ./target/release/routine
```
