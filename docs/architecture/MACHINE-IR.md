# MachineIR: the machine level

**Status:** implemented in `Polypiler.Core.MachineSemantics` and `Polypiler.Core.BinaryFormats`; no CPU
decoder, lifter or emitter uses it yet. See [IR](IR.md), [semantic recovery](SEMANTIC-RECOVERY.md) and
PRD §17.2, §18.2, §21.4, §23.1.

The structured, typed tree IR of `Polypiler.Core.IR` is the IR of source-level code. Machine code is
the one exception: lifters produce **MachineIR**, a separate level whose vocabulary is registers,
sub-registers, flags and machine memory. It is lowered to and raised from the tree IR; it is never a set
of extra opcodes in the tree IR. In the terms of [ADR 0009](../adr/0009-structured-tree-ir.md), MachineIR is the working form of
a lifter, an assembler and a machine oracle: what a lifter delivers to the pipeline is the tree, and no
pass between import and emission sees MachineIR. [ADR 0015](../adr/0015-ir-levels.md) keeps MachineIR
unchanged as the level MIR and lets a lifter deliver the data-flow IR (DIR) instead of a tree once
[#2222](https://github.com/Hawkynt/Polypiler/issues/2222) lands.

```mermaid
flowchart LR
  Bytes["Binary image<br/>BinaryImage"] --> Decode["IDisassembler"]
  Decode --> Expand["IInstructionSemantics"]
  Expand --> MIR["MachineIR<br/>registers, flags, memory"]
  MIR --> Verify["MachineVerifier"]
  MIR --> Norm["MachineNormalizer<br/>root registers"]
  Norm --> Raise["raise to the tree IR<br/>(planned)"]
  MIR --> Interp["MachineInterpreter"]
  Interp --> Trace["ObservableTrace"]
  Emu["IEmulatorOracle"] --> Trace
```

## Machine profiles

`spec/machine/<isa>.yaml` (family `machine`, schema `spec/schemas/isa-profile.schema.json`) declares the
address width, byte order, interrupt vectors, registers and flags of one ISA. A register is a root or a
sub-register naming bits `offset .. offset+bits-1` of its parent with a write policy: `preserve` (the
other bits of the root keep their value: x86 `AL`, `AX`) or `zero-extend` (the write replaces the root:
`EAX` in 64-bit mode). A flag stands alone or names a bit of a status register. The profiles today are
`test-m32`, `test-m64` and `mos6502`; the x86 sub-register fixtures live in
`tests/fixtures/native/mach-ir/profiles`. A broken profile is `PLY4003`. `IsaProfile` is the one
implementation of the port `IMachineStateModel`: a CPU declares its registers by shipping a profile.

## Instructions

A module names its profile (`machine test-m32`); functions are control-flow graphs of blocks.

```text
machine test-m32

@addc {
entry:
  %a = RegRead.u32 @r0
  %b = RegRead.u32 @r1
  %r = Add.u32 %a, %b
  RegWrite.u32 @r0, %r !at(0x00401000, "01 C8")
  %c = ULt.u32 %r, %a
  FlagWrite @c, %c
  Ret
}
```

- **Values** (`%x`) are typed `bool` or `u1`..`u64`, assigned once and local to their block. A register
  keeps the machine width and no signedness; each operation chooses how it reads the bits.
- **Storage** (`@r0`, `@c`) is read and written in program order by the machine operations `RegRead`,
  `RegWrite`, `FlagRead`, `FlagWrite`, `FlagUndef`, `Load`, `Store` (in the profile's byte order),
  `IndirectJump` and `MachineTrap`. Storage carries state from block to block.
- **Pure operations:** `Const`, `Add`, `Sub`, `Mul`, `UDiv`, `URem`, `SDiv`, `SRem` (a zero divisor raises
  `divide-error`), `And`, `Or`, `Xor`, `Shl`, `LShr`, `AShr`, `Not`, `Neg`, the comparisons `Eq` … `SLe`,
  `ZeroExtend`, `SignExtend`, `Truncate`, `ExtractBits`, `InsertBits`, `Select`.
- **Terminators:** `Jump`, `Branch`, `IndirectJump %a -> L1, L2` or `-> unresolved`, `Ret`, and a
  `MachineTrap` that does not resume.
- **Origins:** `!at(0x00401000, "0F C8")` keeps the address and bytes an instruction came from, also in a
  module without a profile (`isa wasm`); every rewrite keeps it.

`MachineSyntax` prints and parses the text with an exact round trip (`PLY4006` for bad text).

### No SSA in MachineIR, by decision

Registers and flags stay storage; MachineIR builds no SSA form and has no phis. The raise to the tree IR
maps every root register and flag to a mutable local, which the tree IR has, so phis would only be
undone again. SSA over registers and flags is the business of the next level up: under
[ADR 0015](../adr/0015-ir-levels.md) the lifter of [#2222](https://github.com/Hawkynt/Polypiler/issues/2222) turns MachineIR into DIR, where registers and
flags become SSA values; MachineIR itself stays as it is. `MachineInterface.Of` states what a routine exchanges with its caller: the root registers
and flags it may read before writing them (inputs) and those it writes (outputs). A flag is an explicit
tri-state value: set, cleared, or undefined after `FlagUndef`; nothing undefined is ever given a value.

### Recovery levels

MachineIR is level 1 of the six [recovery levels](RECOVERY-LEVELS.md): explicit state transitions over
registers, flags and memory. Level 2 lifts it into the data-flow IR with registers and flags as SSA
values ([#2222](https://github.com/Hawkynt/Polypiler/issues/2222)); `FlagUndef` becomes the DIR value `undef.bool`, never a chosen value, and a
register or flag read before any write becomes a parameter of the routine. Each level states what it
may assume and falls back to the level below; that guide also separates `undef`, `poison` and `freeze`
from the immediate undefined behaviour of the `[undefined]` contract.

### Verifier

`MachineVerifier.Verify` reports: storage the profile lacks (`PLY4000`), an access of the wrong width
(`PLY4001`), a flag read that only a `FlagUndef` reaches on every path (`PLY4002`), machine operations
without a profile (`PLY4003`), a sub-register in a function normalized to root registers (`PLY4004`), and
malformed structure — terminators, labels, undefined or redefined values, operand types (`PLY4005`).

### Normalization to root registers

`MachineNormalizer.ToRootRegisters` rewrites every sub-register access into one of its root: a read
becomes `RegRead` of the root, `ExtractBits` and `Truncate`; a preserving write `RegRead`, `ZeroExtend`,
`InsertBits` and `RegWrite`; a write that replaces the root `ZeroExtend` and `RegWrite`. The function gets
the attribute `root-registers`. The interpreter gives the same final state before and after.

## Effects and traps

`MachineEffects.Of` gives each instruction its channels — `Machine.Registers:<isa>/<root>`,
`Machine.Flags:<isa>/<flag>`, `Memory.Unknown` or a region channel, `Trap` — and `Interferes` decides
whether two instructions must keep their order. `MachineTrap[kind=…, vector=…, resumes=…, id=…]` covers
the nine kinds `software-interrupt`, `system-call`, `undefined-instruction`, `privileged-instruction`,
`breakpoint`, `halt`, `divide-error`, `overflow-trap` and `access-fault`. A service contract
(`service("dos.write-char") reads(ah, dl) writes(al)`) narrows a resuming trap to its registers;
without one the trap reads and writes everything (`PLY4026`). A vector outside the profile is `PLY4025`.
A trap that does not resume ends its block and observes every earlier effect. Conditional faults are
trapping divisions, linked to the canonical traps through `TrapLabels` (`divide-error` →
`DivideByZero`). The effect document is `spec/effects/machine-trap.yaml`.

## Memory regions

`RegionClassifier` gives every `Load` and `Store` a `MemoryClass` from evidence only. An address that is
constant, or that has a proven range, is checked against the `IAddressMap` byte by byte across every range
it touches: an `Mmio` range makes it a device access (`Device:mmio.<range>`), a write to an executable
range `ExecutableMemory`, an unmapped byte `UnknownMemory` (with `PLY4010` for a constant), every other
range `ProvenShared` (`Memory:<range>`); an access spanning several ranges takes all their channels and the
strongest class. Otherwise the provenance of the address (`IProvenanceFacts`) decides: a private
allocation is `ProvenLocal`, a global one `ProvenShared`, a caller buffer `ExternalMemory`, runtime-owned
storage `RuntimeState`, anything else `UnknownMemory`. `AddressMap` refuses overlapping ranges
(`PLY4009`) and ranges outside the address space (`PLY4011`).

## Interpreter and traces

`MachineInterpreter.Run` executes MachineIR on a `MachineState` (root registers, tri-state flags, sparse
memory, optional address map and trap model) and returns an `ObservableTrace`: the final registers, flags
and memory, the ordered events (`MemoryWrite`, `DeviceAccess`, `ExternalCall`, `Trap`, `Return`) and the
outcome `Returned`, `Trapped`, `Aborted` or `BudgetExceeded`. Reading an uninitialized register, an
undefined flag or unwritten memory aborts (`PLY4035`); an access the map does not cover traps
(`access-fault`); an indirect jump outside its targets aborts (`PLY4038`); a resuming trap without a model
aborts (`PLY4034`); the step budget is `PLY4039`. Diagnostics are returned, never thrown. The fixtures of
`tests/fixtures/native/mach-interp` are checked against a C reference compiled by gcc.

A fixture declares what counts in a `TraceProjection`. `TraceComparer.Compare` checks outcome, registers,
flags, observed bytes, events and cycles in that order and reports the first difference; in `Semantic`
mode memory writes count only through the final bytes, in `Raw` mode they are part of the event sequence.
Machine vector files (`*.mvec.json`, `spec/schemas/machine-vector.schema.json`) hold vectors and expected
traces; `MachineVectorFile` loads them against a profile (`PLY4030`, `PLY4032`) and saves the canonical
form; `MachineVectorCodec` turns them into the bytes of the general `TestVector`. Every emulator oracle
implements `IEmulatorOracle`.

The NMOS 6502 oracle is `Py65Oracle` (`Polypiler.Core.Verification.Emulators`, #1023): py65's
`mpu6502.MPU`, an emulator that shares no code with Polypiler, executes the routine under the `py65`
toolchain - a Python with the py65 package, `tooling/toolchains.lock` - through the cross-language
runner. Its driver, `Resources/drive.py`, holds no CPU semantics:
- It loads the image, applies a vector's initial state over it (the vector's bytes win), and pushes the
  stop address - 1 as the return address. The stop address is `$FFF8`, or the first address after an
  image that covers it.
- It steps the MPU until the routine returns there (`Returned`), meets `BRK` or an opcode py65 does not
  implement (`Trapped`, trap `breakpoint` or `undefined-instruction`), or passes `limits.maxCycles`
  (`BudgetExceeded`, never retried with a larger limit).
- With a platform profile, a `JSR` or `JMP` to one of its external routines is an `ExternalCall` with the
  registers the profile says it reads, then returned from as `RTS` would. An access to one of its `mmio`
  ranges is a `DeviceAccess`; every other store is a `MemoryWrite`.
- The cycles are py65's count from the first instruction through the final `RTS`; an external routine
  takes none.

Before its first run the oracle replays the vendored sample of SingleStepTests/65x02
(`tests/fixtures/retro/singlestep`, pinned by `singlestep.lock`) and fails with `PLY0050` if py65
disagrees with one case. A fixture of another ISA or mode, or a vector whose `SP` leaves no room for the
return address, is `PLY3450`. `Py65EmulatorOracle` is the same machine as an `IVerificationOracle`, and
`EmulatorOracles.ForIsa` finds the oracle registered for an ISA.

### x86-64 snippet oracle

The Linux QEMU user-mode oracle runs a bounded raw `long64` snippet through the isolated
cross-language runner. It loads the initial integer registers and modeled flags from a
`MachineVectorFile`. It captures the projected state after the snippet reaches its declared
fall-through, before the capture code writes its result. The native acceptance fixture records
EAX zero-extension, preserved RDI and R8, and the carry and direction flags.
[Fixture and commands](../../tests/fixtures/native/x64/qemu-snippet/README.md)

The snippet starts at guest address `0x500000` and can contain up to 512 bytes. The wrapper owns
the stack and instruction pointer. The supported projection covers full-width general-purpose
registers other than RSP, and the seven modeled flags. ABI calls, memory and event observations,
and instruction or cycle limits are outside the profile.

### x86 emulator oracle

`X86EmulatorOracle` (#941) is the x86 reference of PRD §23.1: the original bytes run by `qemu-i386 -cpu
max` (toolchain `qemu-i386`, the same pinned QEMU package as `qemu-user`) in the isolated runner, one
process per vector. It is an `IEmulatorOracle` for a `protected32` image and, bound to a fixture with
`Bind`, the `emulator` verification oracle of that fixture. `X86OracleHarness` writes the program of a
vector - a freestanding i386 Linux executable assembled by `clang` and linked by `lld` with a linker
script - and reads its capture back; nothing in it computes an expected value.

- The code under test is assembly text in the LLVM Intel syntax, included as it is at `0x7E000000`, or an
  image placed at its load address and entered at its entry. Shape `Snippet` jumps to it and captures when
  it falls through; shape `Call` calls it under `cdecl`, `stdcall` or `fastcall` (`X86CallContract`) with
  the vector's integer arguments and captures when it returns.
- Before the code: the vector's memory is mapped with `mmap2` in whole pages, its initial bytes copied,
  the seven modelled flags set with `PUSH imm32`/`POPFD` and EAX, ECX, EDX, EBX, EBP, ESI and EDI with
  `MOV`. After it: the registers are stored and EFLAGS taken with `PUSHFD` on the harness's own stack
  before anything else changes; ESP is reported as its change, after the caller's cleanup under `cdecl`.
- A trap reaches a handler on an alternate stack that exits with 128 + the signal: SIGILL is
  `undefined-instruction`, SIGTRAP `breakpoint`, SIGFPE `divide-error`, SIGSEGV `access-fault` (which a
  page fault and a general protection fault, `OUT` and `HLT` among them, both deliver).
- An external call the vector's expected trace names with a convention and a result is a stub that logs
  its arguments and returns that scripted result; the log becomes the `external` events.
- A projection of device events, memory writes as events, cycles, instruction counts or a register other
  than the general registers and their 16- and 8-bit views is `PLY3730`; memory below `0x10000`, over the
  harness at `0x7E000000..0x7FFFFFFF` or over the code under test is `PLY3731`. A build failure, a time-out
  or a missing toolchain is `PLY0050` with the cause.
- With `POLYPILER_NATIVE_ORACLE=1` on an x86 or x64 Linux host each program also runs directly, and any
  difference of outcome, exit status or capture is `PLY3732`.

`polypiler-tooling machine vectors --isa x86 --fixture <dir>` checks every `*.mvec.json` of a folder
against the emulator, and with `--write` records the produced traces with the provenance `reference-run`
by `qemu-user`. [Fixtures and commands](../../tests/fixtures/native/x86/oracle/README.md)

## Binary input

A binary enters as a `BinaryImage` (sections with permissions, symbols, relocations, imports, entries,
ISA, mode, byte order) that implements `IMachineCodeSource`. An `IBinaryCodec` reads it, chosen by
`BinaryCodecRegistry` from the manifest's `container` or the file's magic; a known magic without a reader
is named in `PLY4059`, and a blob is raw only when the manifest says so. The manifest
(`spec/schemas/binary-manifest.schema.json`) states the hash, machine, mode, load address, entries with
their ABI and buffer parameters, code and data ranges, relocations, imports, stack, memory map and
projection. `ImageBuilder.Load` checks the SHA-256 (`PLY4056`), merges container and manifest and refuses
contradictions (`PLY4057`) and entries outside executable code (`PLY4058`). Relocations are recorded,
never applied. The `--manifest` option of `recover` follows with the `recover` command.

`ElfCodec` reads ELF32 and ELF64 relocatable objects, executables and shared images on i386, x86-64,
ARM and AArch64. It validates file extents before parsing the tables with LibObjectFile. The image
preserves section contents and allocation flags, function symbols and the entry address. A file
without section headers uses its load segments. ARM mapping symbols set the mode of each code
range and identify embedded data. Undefined dynamic symbols with supported GOT relocations
produce import slots. Thread-local sections keep their stored layout and do not occupy the ordinary
process address map. Unsupported relocation records remain in the image with `PLY4063`.

`PeCodec` reads native PE32 and PE32+ files on x86, x86-64, ARM and AArch64. It records the
preferred image base, entry RVA, section flags, import table slots and export addresses. An
ARM Thumb entry keeps its raw RVA and exposes the aligned instruction address. Local function
exports provide entry points, data exports provide data symbols, and forwarded exports record
their DLL target. Standard x86 and x86-64 COFF objects keep section-relative symbols and
relocations. Managed assemblies use the MSIL frontend. Unsupported relocation records remain
in the image with `PLY4067`.

A DOS COM manifest names `container: com`, `isa: i8086`, `mode: real16` and an explicit linear
`loadAddress` for PSP:0100h. The address is paragraph aligned and the image stays inside the 20-bit
address space. The reader maps the original bytes into one readable, writable, executable section
with its entry at that address. The portable profile accepts 1 to 65,278 bytes and reserves room
for the PSP and mandatory stack word. A 26-byte or larger file beginning with MZ or ZM goes through
the EXE header path on MS-DOS 6.22 and is refused as COM. Recovering instructions requires a
separate machine-profile and decoder path.

`MzReader` and `MzCodec` (`Polypiler.Core.BinaryFormats.Dos`, `spec/binary/dos-mz/format.yaml`)
read DOS `MZ` and legacy `ZM` executables passively without modifying load-module bytes. `MzReader`
validates the 28-byte fixed header, 512-byte page extents, header paragraph bounds, relocation
table extent and 16-bit target words (`PLY3640` for malformed headers or extents, `PLY3641` for an
out-of-module relocation word, `PLY3644` for recognized PE/NE/LE/LX stubs, and warning `PLY3645`
when trailing overlay bytes follow the declared extent). `MzCodec` registers container `mz` with
the DOS-family classifier, requires `isa: i8086`, `mode: real16`, overlay number 0 and a
paragraph-aligned `loadAddress` inside the 20-bit address space, maps the load module into one
readable, writable, executable section with entry `loadAddress + CS*16 + IP`, keeps trailing bytes
as a nonallocated `overlay` section, and records each relocation in order as
`RelocationKind.SegmentBaseRelative` with its stored 16-bit word as `Addend`. The bounded fuzz
target `dos-mz-read` exercises both the typed reader and the codec.

`CbmBasicPrgLoader` (`Polypiler.Core.BinaryFormats.CbmBasic`,
[#1005](https://github.com/Hawkynt/Polypiler/issues/1005)) splits a Commodore BASIC PRG into its lines
(`spec/binary/c64-basic-v2/format.yaml`).
- **Layout.** A load address, then lines of link, line number, tokens and a terminating `00`, then the
  end marker `00 00`. The bytes after the end marker are kept as the trailer, with their address.
- **Dialect.** It comes from the load address (`CbmBasicDialects`: `$0801` is `c64-basic-v2`), or the
  caller passes it.
- **Links.** The walk follows the terminators, as the machine's relink does, so a stale link is the
  warning `PLY3902`.
- **Warnings.** A line number that is not above its predecessor, or is above 63999, is the warning
  `PLY3904`.
- **Errors.** A file shorter than four bytes is `PLY3900`. A load address of no known dialect is
  `PLY3901`. An unterminated line is `PLY3903`. A file that ends where a link or line number is
  expected is `PLY3905`.
- **Diagnostic positions.** Diagnostics carry the byte offset plus one as their column.
- **Contract.** Content bytes are returned untouched, and nothing is repaired.
- **Checks.** `petcat` of the `vice` toolchain lists the same line numbers in the same order for the
  fixtures of `tests/fixtures/retro/cbmbasic/load`. The fuzz target `cbmbasic-load` checks that any
  input gives a program or a diagnostic.

The token codec (`CbmBasicV2Dialect`, an `ITokenizedBasicDialect`, and `CbmBasicListing`,
[#1008](https://github.com/Hawkynt/Polypiler/issues/1008)) turns a line's content bytes into the text `LIST`
shows and that text back into the bytes the machine stores when the line is typed.
- **Token table.** `spec/binary/c64-basic-v2/tokens.yaml` holds the 76 keywords `$80` `END` to `$CB` `GO`
  in ROM order, and `$FF`, π, listed as `{pi}`. A second dialect is a second document.
- **Text form.** The PETSCII codes `$20`-`$5F` are the ASCII character of the same code (`\` for the
  pound sign, `^` and `_` for the arrows); every other byte is `{$XX}`. A listing line is the line
  number, one blank, then the content with no blank added or removed.
- **Tokenizing.** The ROM's CRUNCH (`$A579`): inside quotes, after `REM` and in `DATA` items up to a
  colon outside quotes everything is copied. Elsewhere `?` is `PRINT`, and at every other position the
  first keyword in table order whose text follows is taken, also inside an identifier (`TOTAL` starts
  with `TO`). Lower-case letters are the unshifted keys, the upper-case letters of the listing.
- **Detokenizing.** A byte the tokenizer would read differently as text is written as `{$XX}`, so any
  content lists and tokenizes back to exactly its bytes. Such bytes are letters that spell a keyword,
  a `?`, a keyword that runs on into another (`GO` before `TO`), or a byte of `$80` and above after
  `REM` or in `DATA`.
- **Errors.** A byte outside literals that is no token is `PLY3910` and is still listed as an escape.
  A character with no PETSCII code is `PLY3911`. A malformed escape, `{$00}` among them, is `PLY3912`.
  A listing line without a line number from 0 to 63999 is `PLY3913`.
- **Checks.** `petcat` lists and tokenizes the fixtures of `tests/fixtures/retro/cbmbasic/tokens` as the
  codec does. Its README names where petcat differs on purpose: it keeps `?`, drops blanks before the
  first statement, and lists keyword bytes after `REM` and in `DATA`. The fuzz target
  `cbmbasic-tokens` checks the round trip of any content.

A 6502 image is loaded under a machine profile ([#1024](https://github.com/Hawkynt/Polypiler/issues/1024)).
The profile (`MachineProfile`, `Polypiler.Core.MachineSemantics.Profiles`) states what a byte file does not.
- **Profile document.** JSON as `spec/schemas/machine-profile.schema.json` describes it: `id`, `cpu`, the
  optional `loadAddress`, `entryPoints`, `regions`, `initial` (stack pointer and decimal flag at entry),
  `externals` and `freeZeroPage`. Addresses are strings in decimal, `0x…` or `$…`.
- **Regions.** They become the `AddressRange`s of an `AddressMap` over the 16-bit address space.
  Overlapping regions are refused, naming both; the first is never picked. A `ram` region without an
  `executable` key is executable exactly when the image has bytes in it.
- **Built-in profiles.** `MachineProfiles.BuiltIn` has two. `c64` gives the default memory map with
  BASIC and KERNAL ROM and I/O visible, load address `$0801`, the KERNAL routines `CHROUT`, `CHRIN` and
  `GETIN`, and the free zero-page cells `$02` and `$FB`–`$FE`. `mos6502-bare` is RAM around the stack,
  with no load address.
- **Loaders.** Each returns a `MachineImage`, segments of bytes at their addresses that implement
  `IMachineCodeSource` (`Polypiler.Core.BinaryFormats.Mos6502`).
  - `RawImageLoader` places the bytes at the profile's `loadAddress`, which it requires and never
    defaults.
  - `PrgImageLoader` reads a PRG's two-byte header; a profile that states another load address is
    `PLY3401`.
  - `ListingLoader` reads the listing `ca65 -l` prints. It takes the bytes from the hex columns and never
    parses the mnemonics. It keeps each line's text, white space collapsed, as the source text of the
    line's first address.
- **Listing details.** Lines relocatable before an `.org` carry no bytes and are skipped; a relocatable
  line with bytes is `PLY3403`. Bytes `.res` reserved (`xx`), and bytes past the assembler's
  `.listbytes` limit, are not in the image. Addresses that are not consecutive start a new segment.
- **Diagnostics.**
  - `PLY3400`: a malformed profile, a profile of another CPU, or one without entry points.
  - `PLY3402`: an empty or truncated image, one beyond `$FFFF`, or an entry point outside the image.
  - `PLY3404`: an Intel HEX, Motorola S-record or o65 file.
- **Contract.** An address no segment covers has no byte, never a zero.
- **Checks.** `ca65` and `ld65` of the `cc65` toolchain assemble the fixtures of
  `tests/fixtures/retro/mos6502` again in the BASIC layer, and the loaded bytes must equal the linked
  ones.

`Mos6502Decoder` (`Polypiler.Core.MachineSemantics.Mos6502`, [#1018](https://github.com/Hawkynt/Polypiler/issues/1018))
is the `IDisassembler` of the ISA `mos6502`, mode `nmos`.
- **Table.** `OpcodeTable` is `spec/binary/mos6502/instructions.yaml`, embedded in the assembly at build
  time: 256 rows, 151 of them the documented instructions of the MCS6500 programming manual (1976) with
  mnemonic, mode, length, base cycles and the flags written. `Lookup(byte)` gives a row, `Find(mnemonic,
  mode)` the opcode, so decoder, encoder and cycle model share one table.
- **Decoding.** `Decode` turns the bytes at an address into a `Mos6502Instruction`: mnemonic, one of the
  13 addressing modes, operand (immediate byte, page-zero or 16-bit address, the raw offset of a branch)
  and length, with a branch's target modulo 65536. Operand bytes past `$FFFF` are read from `$0000`, as the
  CPU reads them. `Sweep` decodes one instruction after another over a range and stops at the first
  diagnostic; it does not decide which bytes are code.
- **Port.** `Disassemble` maps `JMP abs` to `Jump`, the branches to `ConditionalJump`, `JSR` to `Call`,
  `RTS` and `RTI` to `Return`, `JMP (ind)` to `IndirectJump`, `BRK` to `Trap` and everything else to
  `Sequential`; another mode than `nmos` is `PLY3400`.
- **Text.** `DisassemblyFormatter` writes `C004  71 FB     ADC ($FB),Y`.
- **Diagnostics.** `PLY3410`: one of the 105 undocumented byte values, never decoded as `NOP`.
  `PLY3411`: operand bytes missing. `PLY3412`: no byte at the address.
- **Checks.** `ca65` assembles `all-documented.s`, every documented opcode once; the decoder's mnemonics
  and operands must match the source and the listing of `da65`, line by line. `da65 --cpu 6502X` decodes
  all 256 rows of the table to the same mnemonic, mode and length. The matrix also equals PB-Compiler's
  (`pb-compiler-matrix.txt`), and the fuzz target `mos6502-decode` checks that any bytes give
  instructions or one decoder diagnostic.

`Z80Decoder` (`Polypiler.Core.MachineSemantics.Z80`, [#1052](https://github.com/Hawkynt/Polypiler/issues/1052))
is the `IDisassembler` of the ISA `z80`, mode `nmos`.
- **Table.** `Z80OpcodeTable` is `spec/binary/z80/instructions.yaml`, embedded in the assembly at build
  time: the 698 documented encodings of Zilog's UM0080 (unprefixed 252, `CB` 248, `ED` 58, `DD` and `FD`
  39 each, `DD CB` and `FD CB` 31 each) with mnemonic, operands in Zilog syntax, mode, length and the flags
  affected, and 102 undocumented rows (`SLL`, the `IXH`/`IXL`/`IYH`/`IYL` forms) that are named only to be
  refused.
- **Decoding.** `Decode` turns the bytes at an address into a `Z80Instruction`: its bytes, the
  `Z80Mnemonic` and up to two typed `Z80Operand`s (`Reg8`, `Reg16`, `Imm8`, `Imm16`, `MemReg16`,
  `MemIndexed`, `MemAbs`, `Port8`, `PortC`, `Condition`, `BitIndex`, `RstVector`, `InterruptMode`), with
  the target of `JR` and `DJNZ` modulo 65536. A `DD` or `FD` prefix turns `HL` into `IX` or `IY` and `(HL)`
  into `(IX+d)` with a signed displacement, which in `DD CB d op` precedes the last opcode byte. `Sweep`
  decodes one instruction after another and stops at the first diagnostic.
- **Port.** `Disassemble` maps `JP nn` and `JR e` to `Jump`, their conditional forms and `DJNZ` to
  `ConditionalJump`, `CALL` and `RST` to `Call`, `RET`, `RETI` and `RETN` to `Return` (a conditional `RET`
  may fall through), `JP (HL)`/`(IX)`/`(IY)` to `IndirectJump`, `HALT` to `Trap` (an interrupt resumes after
  it) and everything else to `Sequential`.
- **Text.** `Z80Formatter` writes `LD (IY-$03),$2A`, `DJNZ $8000`, `EX AF,AF'`.
- **Diagnostics.** `PLY3501`: an undocumented encoding, by its bytes. `PLY3502`: the bytes end inside an
  instruction. `PLY3503`: a `DD` or `FD` prefix before another prefix or before an opcode it does not
  change. `PLY3412`: no byte at the address.
- **Checks.** `z88dk-z80asm` assembles `all-documented.asm`, every documented encoding once; the decoder's
  text must match the source and the listing of `z88dk-dis`, line by line (with the `A,` z88dk-dis leaves
  out of 8-bit `ADD`, `ADC` and `SBC` put back). `z88dk-dis` also decodes every undocumented row to the same
  text and length, and the fuzz target `z80-decode` checks that any bytes give instructions or one decoder
  diagnostic.

A machine profile of a CPU with a port address space names its ports: `ports` is a list of named ranges
up to `$FFFF` (`PortRange`), each name once.

`Mos6502Semantics` ([#1027](https://github.com/Hawkynt/Polypiler/issues/1027)) is the `IInstructionSemantics`
of `mos6502`. It gives 54 of the 56 documented mnemonics their meaning in MachineIR; `ADC` and `SBC` with the
decimal mode are [#1026](https://github.com/Hawkynt/Polypiler/issues/1026) and are `PLY3415` here.
- **State.** Only the names of `spec/machine/mos6502.yaml`: the registers `A X Y SP` as `u8`, and the
  flags `N V D I Z C`, each read and written on its own. An instruction writes only the flags it defines,
  and never makes one undefined.
- **Memory.** Every memory operand is a `Load.u8` or `Store.u8` at a computed `u16` address, in bus order:
  pointer low byte, pointer high byte, operand, store. Whether the address is RAM, ROM or a device is the
  region classifier's decision, not this one's. Dummy bus accesses are not modelled.
- **Addresses.** `EffectiveAddress` computes all 13 modes. Page-zero indexing and the pointer fetches of
  `(zp,X)` and `(zp),Y` stay inside page zero, absolute indexing wraps at 65536, and `JMP (p)` keeps the
  NMOS defect: its high byte comes from `(p & 0xFF00) | ((p + 1) & 0xFF)`.
- **Stack.** A push stores at `0x0100 + SP` and then decrements `SP`; a pull increments first. `PHP` and
  `BRK` push `N V 1 1 D I Z C`, and `PLP` and `RTI` ignore bits 4 and 5 (`StatusByte` packs and unpacks the
  byte). `JSR` pushes its own address + 2, high byte first, and `RTS` adds one to what it pulls.
- **Fragment.** A fragment has no terminator; `Flow` and `Targets` are the decoder's. Where the successor
  is computed, the last value of the fragment names it: the condition of a branch (taken when true), the
  address of `JMP (p)`, the return address of `RTS` and `RTI`, or the handler `BRK` reads from `0xFFFE`.
  `BRK` ends with `MachineTrap[kind=breakpoint, resumes=false]`. Value names carry the instruction's
  address (`%mC000_0`), so fragments can be joined without renaming.
- **Checks.** The vendored sample of SingleStepTests/65x02 (`tests/fixtures/retro/singlestep/6502`, 200
  cases for each of the 135 opcodes, pinned by `singlestep.lock`) is run through the machine interpreter.
  Each case must reach the published registers, flags, `PC` and RAM bytes.

## Discovery

`Polypiler.Core.BinaryFormats.Discovery` finds functions, blocks and code bytes by recursive traversal
([#942](https://github.com/Hawkynt/Polypiler/issues/942); Schwarz, Debray and Andrews, WCRE 2002).
Only bytes proven reachable are decoded, through the `IDisassembler` port.

- **Seeds** (`Proven`): the manifest's entries (evidence `manifest`), the container's entries (`entry`)
  and its function symbols (`symbol`). `LoadedBinary.Hints` are heuristic candidates (`Heuristic`,
  evidence `hint`), traversed only with `DiscoveryOptions.AcceptHeuristic`, which the caller sets from
  the manifest's `acceptHeuristicFunctions`.
- **Jumps.** A jump or conditional jump adds its target to the function. A jump to the entry of another
  known function is a tail call.
- **Calls.** A call makes its target a function (`Derived`, `call from <address>`). Its fall-through is
  traversed only once the callee is known to return on some path. A callee returns through a return
  instruction, or through a tail call to a function or an import that returns, computed to a fixed
  point. So mutually recursive calls that come before every return never continue.
- **Path ends.** A return or a trap ends a path.
- **Indirect flow.** An indirect jump asks the `IJumpTableResolver`. Its validated targets join the
  function and its table bytes become `Data`. Without a resolver the block ends `Unresolved` with
  `PLY4070`. An indirect call continues after the call, its callee unresolved.
- **Findings.**
  - Bytes control flow reaches that do not decode (invalid, or running past the section) end the path,
    make the function incomplete, and give `PLY4071`.
  - A byte decoded as part of two instructions is a `Conflict` (`PLY4072`), and both functions are
    incomplete.
  - A target outside the executable sections and code ranges is external: no finding for an import
    slot, `PLY4073` otherwise.
  - The instruction budget (`DiscoveryOptions.MaxInstructions`) ends discovery with `PLY4074`.

Blocks start at the entry, at every target and after a gap. A jump, conditional jump, indirect jump,
return or trap ends a block; a call does not. Functions and blocks are listed by address, so the
result is deterministic. `DiscoveryReport` writes it as the canonical JSON of the fixtures
`tests/fixtures/native/mach-bin-discovery/*.expected.json`. Those files are derived by hand from the
toy ISA of the tests (`Polypiler.Tooling/Fuzz/ToyIsa.cs`), and the fuzz target `discovery-toy`
checks termination and determinism.

The protected32 x86 decoder wraps Iced and produces an `X86Instruction` with the raw bytes, typed
operands, operand and address widths, legacy prefixes, and direct targets. The decoder implements
`IDisassembler`, so discovery can consume it from a machine-code source. The embedded
[instruction group table](../../spec/binary/x86/instructions.yaml) distinguishes integer and
control-flow forms from opaque system, segment, atomic, and floating-point forms. The
[x86 register profile](../../spec/machine/x86.yaml) records sub-registers, EFLAGS bits, and
the protected32 stack layout. The decoder accepts an explicit mode and records errors for
undefined, truncated, overlong, or mode-mismatched encodings.

## Ports

`Polypiler.Core.MachineSemantics.Ports` declares, once for every CPU: `IMachineCodeSource`,
`IDisassembler` (→ `DisassembledInstruction`), `IInstructionSemantics` (→ `MachineFragment`),
`IMachineStateModel`, `IAssemblerEmitter` (→ `GeneratedFile`) and `IBinaryWriter` (→ `BinaryArtifact`).
Stack machines (MSIL, JVM, WebAssembly) are deliberately outside MachineIR: their frontends deliver the
tree IR directly and use only `MachineOrigin`.

The typed 8086 decoder reads immediate word moves, software interrupts, and near returns from any
`IMachineCodeSource`. Each fetch wraps the instruction offset to 16 bits and the resulting physical
address to 20 bits. It returns the original bytes and typed operands at the supplied segment and
offset. The NASM formatter matches the pinned NDISASM fixture.
