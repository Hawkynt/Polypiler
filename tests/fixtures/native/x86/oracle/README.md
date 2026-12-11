# x86 emulator oracle fixtures

The fixtures of the x86 emulator oracle (#941, `tests/features/native/isa-x86-oracle.feature`). Each
`<name>.s` is code under test in the LLVM assembler's Intel syntax; `<name>.mvec.json` beside it holds its
vectors. The expected values were derived by hand from the Intel SDM, volumes 1 and 2, before the oracle
existed (provenance `published` by `hand`), and the oracle has to reproduce them: they are the facts it
is validated against, not its output.

| Folder | Shape | What the vectors fix |
| --- | --- | --- |
| `self-test/` | snippet | a register load, `STC`, `ADC` with carry-in, `ADD`, a byte store, `NOP` with all seven flags clear and set and one byte at the lowest mapped address `0x10000`, `PUSH` as a change of ESP, and the traps of `UD2`, `DIV` by zero, a store to page 0, `INT3`, `OUT` and `HLT` in user mode |
| `abi/` | call | the same addition under `cdecl`, `stdcall` and `fastcall` with ESP unchanged across the call, a third `fastcall` argument on the stack, and a call of the external `ext1` whose scripted result is 9 |
| `invalid/` | snippet | a source that does not assemble and a loop that never falls through; their vectors are never produced |

A call-shaped fixture's routine is the label named like the file with `-` as `_`. To check every fixture
of a folder against the pinned emulator, with `clang`, `ld.lld`, `qemu-i386` and `bwrap` of
`tooling/toolchains.lock` on `PATH`, run from the repository root:

```bash
polypiler-tooling machine vectors --isa x86 --fixture tests/fixtures/native/x86/oracle/self-test
polypiler-tooling machine vectors --isa x86 --fixture tests/fixtures/native/x86/oracle/abi
```

Both report every vector as agreeing. With `POLYPILER_NATIVE_ORACLE=1` on an x86-64 Linux host every
harness program also runs directly; the native and the emulated captures of all of them were identical.
`--write` replaces the expected parts with the emulator's traces and the provenance `reference-run` by
`qemu-user`; it is for fixtures without hand-derived values and is not used on these.
