# Evidence of ADR 0500 — instruction descriptions

- `mos6502.semantics.yaml`: option 2, the meaning of every documented NMOS 6502 instruction as data; with
  `spec/binary/mos6502/instructions.yaml` (option 3) it is the whole description.
- `harness/` and `run.sh`: the experiment, a console program outside `Polypiler.slnx`. It generates a
  decoder, an encoder and MachineIR semantics from the description and compares them with
  `Mos6502Decoder`, `OpcodeTable`, `Mos6502Semantics` and the SingleStepTests vectors.
- `agreement.tsv`: one row per documented opcode, the result of each comparison; `summary.txt`: the totals.
- `singlestep/`: the first 100 cases of each ADC and SBC opcode of `SingleStepTests/65x02` at
  `2f6980a2d95757486c7bee24355c360e40e2a224`, set `6502/v1` (MIT, `LICENSE` beside them). The other 135
  opcodes use the repository's sample in `tests/fixtures/retro/singlestep/6502`.

Run from the repository root:

```bash
bash docs/adr/evidence/0500/run.sh
```

The script writes the project file into a temporary directory: every `*.csproj` of the repository is
subject to the module rules, and the harness is not a module.

The run is deterministic: the random states come from SplitMix64 with a seed per opcode.
