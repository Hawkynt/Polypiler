# py65 oracle fixtures

The machine vector files (format of #144) the py65 emulator oracle of #1023 runs. Each `.mvec.json`
is read against `spec/machine/mos6502.yaml`, so registers and flags carry that profile's names (`A`,
`X`, `Y`, `SP`, `P`, `PC`; `N V B D I Z C`). Every image is loaded at `$C000` and entered there.

| File | Content | Made by |
| --- | --- | --- |
| `sum8.bin` | the 14 bytes `A9 00 A8 18 71 FB C8 C4 FD D0 F8 85 FE 60`, a copy of `../sum8.bin` | `ld65`, see `../README.md` |
| `sum8.mvec.json` | the vector `four-bytes`: four bytes at `$2000` (`01 02 03 FF`) summed into A and `$FE`, raw mode, 72 cycles | expectation as py65 1.2.0 reports it; the sum and the cycle count also worked out by hand from the MOS programming manual's cycle table |
| `loop-forever.bin`, `.mvec.json` | `4C 00 C0`, a `JMP` to itself under a limit of 1000 cycles | written for this repository |
| `illegal.bin`, `.mvec.json` | `02`, an opcode the NMOS 6502 does not document | written for this repository |
| `extcall.bin`, `.mvec.json` | `A9 41 20 D2 FF 60`: `LDA #$41`, `JSR CHROUT`, `RTS`, run with the platform profile `c64` | written for this repository |

The single-step sample the oracle checks py65 against is `../../singlestep/mos6502.json`, pinned by
`../../singlestep.lock`.
