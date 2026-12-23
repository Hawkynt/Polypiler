# x86 executable examples

These examples show the files produced, how their headers and code can be inspected, and which results were observed at runtime.

| Width and platform | Build path | Observed evidence |
| --- | --- | --- |
| 16-bit DOS | Pinned 8086 code and DOS loader fixtures | MS-DOS 6.22 runs COM and MZ files and applies declared relocations |
| 32-bit Linux | Polypiler linked ELF target using Clang and LLD | ELF32 for Intel 80386, exit status 42 |
| 32-bit Windows | Same Polypiler C++17 output, Clang and LLD | PE32 for i386, entry RVA `0x1000` and `ExitProcess` import read by LLVM and Polypiler |
| 64-bit Linux | Polypiler linked ELF target using Clang and LLD | ELF64 for x86-64, exit status 42 |
| 64-bit Windows | Same Polypiler C++17 output, Clang and LLD | PE32+ for x86-64, entry RVA `0x1000` and `ExitProcess` import read by LLVM and Polypiler |

## 16-bit DOS

The loader test boots a licensed MS-DOS 6.22 image in QEMU and runs the same five-byte program as a COM file and as a DOS MZ executable. Both execute `mov ax, 0x4C2A` followed by `int 0x21`. Set `POLYPILER_MSDOS622_BOOT_IMAGE` to the boot image and put the locked `qemu-x86` toolchain on `PATH`. Run from the repository root. [DOS setup](../../tests/fixtures/batch/dos622/README.md)

```bash
dotnet test Polypiler.Tests.Acceptance -c Release \
  --filter 'FullyQualifiedName~VerifyNativeDOSExecutableLoadingFeature'
```

The guest records the process status for each file. The relocation pair uses identical instructions and changes only the declaration of the relocation. [Loader fixtures](../../tests/fixtures/retro/x86-16/loader/README.md) · [MZ reader fixtures](../../tests/fixtures/retro/x86-16/mz-reader/README.md) · [Full DOS trace](../../tests/fixtures/retro/x86-16/loader/TRACE.TXT)

```text
COM=42
MZ=42
RELOC=42
NORELOC=1
```

`ImageBuilder.Load` reads `RELOC.EXE` passively through the DOS MZ codec with the [pinned manifest](../../tests/fixtures/retro/x86-16/mz-reader/manifest.json) at load address `0x1100`. The declared 19-byte load module stays untouched while its relocation is recorded as `SegmentBaseRelative`:

```text
container=mz isa=i8086/real16 section=mz@0x1100 size=19 entry=0x1100 fixup=0x1103 kind=SegmentBaseRelative stored=0x0000
```

### A DOS process status recovered to Python

`DosComExitRecovery` follows a COM program from PSP:0100h through its immediate moves to `AX` up to
`INT 21h` function 4Ch, and recovers the status in `AL` as a function `exit_status`. The Python
backend writes it unchanged; the acceptance scenario loads that module with `runpy` and exits with
what the function returns. For `ES42.COM` (`B8 2A 4C CD 21 90`, the last byte never decoded) it
writes:

```python
def exit_status() -> int:
    return 42
```

and CPython exits with status 42 and no output. A move to another register, another interrupt or
service, or a near return is `PLY3647` with its address. The four
[exit-status fixtures](../../tests/fixtures/retro/x86-16/exit-status/README.md) cover statuses 0, 1,
255 and 42. `DosComExitNativeTests` runs them under the same MS-DOS 6.22 guest and compares the
statuses DOS observes with [`EXPECTED.TXT`](../../tests/fixtures/retro/x86-16/exit-status/EXPECTED.TXT).

```bash
dotnet test Polypiler.Tests.Acceptance -c Release \
  --filter 'FullyQualifiedName~RecoverADOSCOMProcessStatusToPythonFeature|FullyQualifiedName~DosComExitNativeTests'
```

### A Perl process status emitted as a DOS COM program

`DosComExitEmitter.Emit(module, "Run")` emits the declared status of a parameterless entry as the
five bytes `MOV AX,4Cxxh` and `INT 21h` of a COM program, `program.com`, with no header and no
relocation. The Perl input [`RUN.PL`](../../tests/fixtures/retro/x86-16/exit-emit/RUN.PL) under the
contract `Run.return: i32`, imported through the Perl frontend,

```perl
use strict; use warnings; sub Run { return 42; }
```

is emitted as `B8 2A 4C CD 21`, the bytes NASM assembles from
[`EXIT.ASM`](../../tests/fixtures/retro/x86-16/exit-emit/EXIT.ASM) with `-DSTATUS=42`. The typed
decoder and NDISASM both read them as

```text
mov ax,0x4c2a
int byte 0x21
```

and DOS ends the process with status 42. An entry outside the profile - absent, with parameters, a
result other than `i32`, a status computed at run time or outside 0 to 255, a reachable side effect -
is `PLY3648`, and no file is written.

```bash
dotnet test Polypiler.Tests.Acceptance -c Release \
  --filter 'FullyQualifiedName~EmitAPerlProcessStatusAsAn8086DOSCOMProgramFeature|FullyQualifiedName~DosComExitEmitOracleTests'
```

## Linux ELF with one translation command

The linked ELF target accepts a C# kernel with a parameterless Int32 `Run`. It produces a static
`kernel.elf` and validates it with Polypiler's ELF reader before writing the file.
Put `clang` and `ld.lld` on `PATH` and run the following from the repository root.
[Linked ELF contract](../reference/linked-elf.md)

```bash
polypiler translate tests/fixtures/native/executable/NativeSample.cs \
  --from csharp --to elf --profile linux-i386 --opt none --output elf32
polypiler translate tests/fixtures/native/executable/NativeSample.cs \
  --from csharp --to elf --profile linux-x86_64 --opt none --output elf64

status=0
elf64/kernel.elf || status=$?
printf 'exit=%s\n' "$status"
llvm-readelf --file-header elf64/kernel.elf
```

The sample exits 42 in both profiles. The compiler and linker commands below also show how to
build and inspect the separate C++ artifacts.
## C# input for Linux and Windows

Save the following as `NativeSample.cs`. This is the original fixture proposed for direct executable emission. [Fixture source and SHA-256](https://github.com/Hawkynt/Polypiler/issues/1520)

```csharp
public static class NativeSample {
  public static int Add(int a, int b) => unchecked(a + b);
  public static int Run() => Add(20, 22);
}
```

```bash
polypiler translate NativeSample.cs --from csharp --to cpp \
  --profile cpp/cpp17 --opt none --output generated
```

The command produces `generated/native_sample.cpp` and `generated/native_sample.hpp`. Both architectures use those files as generated.

## 32-bit Linux ELF and Windows PE

Use the locked LLVM tools from the `clang` toolchain. The sample can compile freestanding on a host without a 32-bit C++ standard library. Save the two fixed-width aliases used by this generated source as `freestanding/cstdint`.

```cpp
#pragma once
namespace std {
using int32_t = __INT32_TYPE__;
using uint32_t = __UINT32_TYPE__;
}
```

The Linux entry calls a C-linked bridge. Save these two files as `bridge-linux.cpp` and `entry-i386.s`, respectively.

```cpp
#include "native_sample.hpp"

extern "C" int cpp_run() {
  return native_sample::run();
}
```

```asm
.text
.globl entry
.type entry,@function
entry:
  call cpp_run
  movl %eax, %ebx
  movl $1, %eax
  int $0x80
.size entry, . - entry
```

```bash
common=(--driver-mode=g++ -std=c++17 -O0 -ffreestanding -fno-stack-protector \
  -fno-exceptions -fno-rtti -nostdinc++ -isystem freestanding -I generated)
linux=(--target=i386-unknown-linux-gnu -fno-pic -fno-pie)
clang "${common[@]}" "${linux[@]}" -c generated/native_sample.cpp -o add-linux.o
clang "${common[@]}" "${linux[@]}" -c bridge-linux.cpp -o bridge-linux.o
clang --target=i386-unknown-linux-gnu -c entry-i386.s -o entry-i386.o
ld.lld -m elf_i386 -static -nostdlib -e entry -o NativeSample.elf \
  entry-i386.o bridge-linux.o add-linux.o

llvm-readelf --file-header --program-headers NativeSample.elf
llvm-objdump -d --x86-asm-syntax=intel NativeSample.elf
status=0
./NativeSample.elf || status=$?
printf 'exit=%s\n' "$status"
test "$status" -eq 42
```

On a Linux host with i386 execution support, this prints `exit=42`. LLVM reports `ELF32`, `Intel 80386` and entry address `0x4010c0` for the captured build. Polypiler read back the same address in executable `.text` on the ELF reader branch. [ELF reader PR](https://github.com/Hawkynt/Polypiler/pull/1540)

For PE32, save the Windows entry as `entry-win32.cpp` and the import definition as `kernel32.def`.

```cpp
#include "native_sample.hpp"

extern "C" __declspec(dllimport) __declspec(noreturn) void __stdcall ExitProcess(unsigned code);

extern "C" void __cdecl fixture_entry() {
  ExitProcess(static_cast<unsigned>(native_sample::run()));
}
```

```text
LIBRARY KERNEL32.dll
EXPORTS
  ExitProcess@4
```

```bash
win32=(--target=i686-pc-windows-msvc)
llvm-dlltool -m i386 -k -d kernel32.def -l kernel32.lib
clang "${common[@]}" "${win32[@]}" -c generated/native_sample.cpp -o add-win32.obj
clang "${common[@]}" "${win32[@]}" -c entry-win32.cpp -o entry-win32.obj
lld -flavor link /machine:x86 /subsystem:console /nodefaultlib /timestamp:0 \
  /entry:fixture_entry /out:NativeSample.exe entry-win32.obj add-win32.obj kernel32.lib

llvm-readobj --file-headers --coff-imports NativeSample.exe
llvm-objdump -d --x86-asm-syntax=intel NativeSample.exe
```

LLVM identifies `IMAGE_FILE_MACHINE_I386`, optional header magic `0x10B`, entry RVA `0x1000` and the import `KERNEL32.dll!ExitProcess`. This example's Windows evidence is static inspection.

## 64-bit Linux ELF

Save this launcher as `launcher.cpp` and build with the locked `gcc` toolchain. The compiler driver supplies the standard C++ headers and links the generated code.

```cpp
#include "native_sample.hpp"

int main() {
  return native_sample::run();
}
```

```bash
g++ -std=c++17 -m64 -march=x86-64 -O0 -no-pie -Igenerated \
  generated/native_sample.cpp launcher.cpp -o native-sample-elf64

llvm-readelf --file-header --symbols native-sample-elf64
llvm-objdump -d --x86-asm-syntax=intel native-sample-elf64
status=0
./native-sample-elf64 || status=$?
printf 'exit=%s\n' "$status"
test "$status" -eq 42
```

LLVM reports `ELF64` and `Advanced Micro Devices X86-64`. The captured disassembly shows `native_sample::run` passing 20 and 22 in `edi` and `esi` to `native_sample::add`. The program exits 42, with empty stdout and stderr.

## 64-bit Windows PE

The Windows x64 ABI uses undecorated C import names for this entry. Save the launcher as `entry-win64.cpp` and the definition as `kernel64.def`.

```cpp
#include "native_sample.hpp"

extern "C" __declspec(dllimport) __declspec(noreturn) void ExitProcess(unsigned code);

extern "C" void fixture_entry() {
  ExitProcess(static_cast<unsigned>(native_sample::run()));
}
```

```text
LIBRARY KERNEL32.dll
EXPORTS
  ExitProcess
```

```bash
win64=(--target=x86_64-pc-windows-msvc)
llvm-dlltool -m i386:x86-64 -d kernel64.def -l kernel64.lib
clang "${common[@]}" "${win64[@]}" -c generated/native_sample.cpp -o add-win64.obj
clang "${common[@]}" "${win64[@]}" -c entry-win64.cpp -o entry-win64.obj
lld -flavor link /machine:x64 /subsystem:console /nodefaultlib /timestamp:0 \
  /entry:fixture_entry /out:NativeSample-x64.exe entry-win64.obj add-win64.obj kernel64.lib

llvm-readobj --file-headers --coff-imports NativeSample-x64.exe
llvm-objdump -d --x86-asm-syntax=intel NativeSample-x64.exe
```

LLVM identifies `IMAGE_FILE_MACHINE_AMD64`, optional header magic `0x20B`, entry RVA `0x1000` and the import `KERNEL32.dll!ExitProcess`. The observed result comes from static inspection.

## Read back the Windows images

From the repository root, save this .NET 10 file as `ReadPe.cs` and pass both generated
executables to it. `ImageBuilder.Load` selects the PE reader from each file's signature.

```csharp
#:project Polypiler.Core.BinaryFormats/Polypiler.Core.BinaryFormats.csproj
using System;
using System.Linq;
using Polypiler.Core.BinaryFormats;

foreach (var path in args) {
  var result = ImageBuilder.Load(path, null);
  if (!result.Succeeded)
    throw new InvalidOperationException(string.Join("\n", result.Problems));
  var image = result.Value!.Image;
  var entry = image.Entries.Single();
  var import = image.Imports.Single();
  Console.WriteLine($"{image.ObjectType} {image.Isa}/{image.Mode} entry RVA=0x{image.EntryPointRva:X} "
    + $"section={image.SectionAt(entry)!.Name} import={import.Library}!{import.Symbol} slot=0x{import.SlotAddress:X}");
}
```

```bash
dotnet run --file ReadPe.cs -c Release -- NativeSample.exe NativeSample-x64.exe
```

```text
PE32 x86/protected32 entry RVA=0x1000 section=.text import=KERNEL32.dll!ExitProcess slot=0x402030
PE32+ x64/long64 entry RVA=0x1000 section=.text import=KERNEL32.dll!ExitProcess slot=0x140002038
```

## Direct emission and read-back

Direct Polypiler executable targets and typed recovery are tracked for [DOS COM and MZ](https://github.com/Hawkynt/Polypiler/issues/1047), [Linux ELF32 and ELF64](https://github.com/Hawkynt/Polypiler/issues/1520), [Windows PE32 and PE32+](https://github.com/Hawkynt/Polypiler/issues/1521), and [native x86 lifting](https://github.com/Hawkynt/Polypiler/issues/1522). CPU profile work is tracked for [80286, 80386 and Pentium](https://github.com/Hawkynt/Polypiler/issues/1523) and [x86-32 extensions](https://github.com/Hawkynt/Polypiler/issues/1528). The existing [x86-64 ISA level reference](../reference/x64-isa-levels.md) documents the cumulative v1 through v4 feature sets.

## Read back a Linux x86-64 ELF function

The fixture below is a freestanding ELF64 with three sized function symbols. Select the
parameterless `polypiler_run` symbol. Polypiler decodes its actual instructions, follows the local
direct calls, and writes the recovered Int32 functions to `recovered/RecoveredElf.cs`.
[Fixture and build commands](../../tests/fixtures/native/elf-x64-scalar/README.md)

```bash
polypiler translate tests/fixtures/native/elf-x64-scalar/scalar.elf \
  --from elf --export polypiler_run --to csharp --opt none --output recovered
```

The fixture computes `42`. The acceptance test builds the recovered source on .NET 10 and checks
that `RecoveredElf.Run()` returns that value. The same command works with a freestanding ELF64
carrying the same symbol and a supported call chain. Lifting admits straight-line Int32 moves and
addition with local calls and returns. Process startup, dynamic loading and other instructions are
outside this profile.

The .NET SDK can build a small console driver for the recovered file.

```bash
dotnet new console --framework net10.0 --output readback-app
cp recovered/RecoveredElf.cs readback-app/
printf 'System.Console.WriteLine(RecoveredElf.Run());\n' > readback-app/Program.cs
dotnet run --project readback-app --configuration Release
```

## Read back a Linux i386 ELF function

The same command reads a static ELF32 for i386 whose functions pass their Int32 arguments on the
cdecl stack. The fixture is the linked writer's image of `NativeSample.cs` for `linux-i386`:
`polypiler_run` calls `ply_kernel::run()`, which stores 20 and 22 at `[esp]` and `[esp+4]` and
calls `ply_kernel::add(int, int)`, which reads them from `[ebp+8]` and `[ebp+12]`.
[Fixture and build commands](../../tests/fixtures/native/elf-i386-scalar/README.md)

```bash
polypiler translate tests/fixtures/native/elf-i386-scalar/native-sample.elf \
  --from elf --export polypiler_run --to csharp --opt none --output recovered
```

`RecoveredElf.Run()` returns `42`, the exit status of the native process. The x86 decoder supplies
the instructions; the lifter admits `push ebp; mov ebp, esp` frames, the eight-byte outgoing area
of a caller (`sub esp, 8` … `add esp, 8`), up to two parameters, and straight-line `mov`, wrapping
`add` and direct `call` on EAX, ECX, EDX and those stack dwords. Any other access, such as the
saved EBP, the return address, a third argument or a misaligned dword, is refused with `PLY4091`
and the native address, and no C# file is written. The full-width fixture `cdecl-values.elf`
returns `-33` and `Int32.MinValue` from its two entries in both the native process and the
recovered C#.
