# Linked Linux ELF executables

On Linux, the `elf` target links freestanding Int32 kernels into static executables.
It uses the C++17 emitter, Clang, and LLD. Put `clang` and `ld.lld` on `PATH`.
The repository runs its native checks with the versions in [the toolchain lock](../../tooling/toolchains.lock).

## Translate and run

```bash
polypiler translate tests/fixtures/native/executable/NativeSample.cs \
  --from csharp --to elf --profile linux-i386 --opt none --output out-i386
polypiler translate tests/fixtures/native/executable/NativeSample.cs \
  --from csharp --to elf --profile linux-x86_64 --opt none --output out-x64
```

Each output directory contains an executable `kernel.elf` and a translation manifest.
Run `out-i386/kernel.elf` or `out-x64/kernel.elf` on a Linux system that can execute the selected
architecture. The sample returns 42 with empty stdout and stderr. The two profiles select an
i386 or baseline x86-64 instruction set. The default is `linux-x86_64`.

```bash
status=0
out-x64/kernel.elf || status=$?
printf 'exit=%s\n' "$status"
llvm-readelf --file-header --program-headers out-x64/kernel.elf
```

LLVM identifies the container as ELF64 for x86-64 with a mapped executable entry. The corresponding
i386 artifact is ELF32 for Intel 80386. Polypiler reads each linked file back through `ElfCodec`
before publishing it. The acceptance test compares the reader's sections, symbols and entry with
LLVM and compares the process exit status with the original C# under .NET.

## Kernel contract

The public entry is `static int Run()`. Functions, arguments, locals and results are Int32.
The target accepts literals, locals, unchecked addition, direct calls and returns.
The generated executable forwards the low eight bits of `Run` to Linux process exit.
For example, 256 yields status 0 and −1 yields 255. The program requires neither a C library
nor Polypiler at runtime.

A wrong entry signature or an unsupported construct reports `PLY4080`. A missing compiler or
linker reports `PLY0021`. A failed build or invalid linked image reports `PLY0030`.
The named function `polypiler_run` remains in the linked image as the scalar bridge.

`polypiler targets` lists both profiles and identifies their external linker dependency.
The default generated translation showcase covers reproducible host-independent targets.
The dedicated ELF executable and machine recovery work remains tracked separately.
[Native NASM-backed ELF target](https://github.com/Hawkynt/Polypiler/issues/1520) · [Executable recovery](https://github.com/Hawkynt/Polypiler/issues/1522)
