---
name: ELF
table: formats
order: 260
dialect: ELF32 and ELF64 for i386, x86-64, ARM and AArch64; `linux-i386\|linux-x86_64` for emission
reads: partial
writes: partial
sources: elf
targets: elf
---

# ELF

Lift a named symbol and its direct callees to Int32 functions,
from little-endian ELF64 for x86-64 ([read-back example](../showcase/native-executables.md#read-back-a-linux-x86-64-elf-function)) and from static ELF32 for i386 with cdecl stack arguments ([i386 read-back example](../showcase/native-executables.md#read-back-a-linux-i386-elf-function)).
The binary reader parses sections,
load segments,
symbols,
relocations,
dynamic import slots and entry points for i386,
x86-64,
ARM and AArch64;
ARM mapping symbols distinguish ARM code,
Thumb code and embedded data.
On Linux,
the [linked ELF target](../reference/linked-elf.md) emits and reads back static i386 and x86-64 executables for parameterless Int32 kernels with locals,
addition and direct calls through Clang and LLD.
