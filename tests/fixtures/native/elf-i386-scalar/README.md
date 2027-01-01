# Linux i386 scalar ELF

Two static ELF32 `ET_EXEC` executables for `EM_386`, the inputs of the i386 cdecl read-back (#1654).

| File | SHA-256 | What it is |
| --- | --- | --- |
| `native-sample.elf` | `b65ecdac15b7bbf5c10b4ee4fc01da8081472d5896d7afd87287ed2b312f48fb` | The linked ELF writer's image of [`NativeSample.cs`](../executable/NativeSample.cs) for `linux-i386` |
| `cdecl-values.s` | `bc7ff61636ea90741f711231927a4f0f9889fec17585f7ffc8b2c1a394760aa5` | Original full-width oracle source |
| `cdecl-values.elf` | `6a484edc7fa41f19ecbab86fb443db329b588cdaa1a0df79230ddd92d5308c4f` | `cdecl-values.s` assembled and linked |

`native-sample.elf` was written by

```bash
polypiler translate tests/fixtures/native/executable/NativeSample.cs --from csharp --to elf \
  --profile linux-i386 --opt none --output native
```

with Clang and LLD 23.1.5. Its function extents equal those recorded with LLVM 23.1.3 in #1654:

| Function | Address | Bytes | Body |
| --- | --- | ---: | --- |
| `_start` | `0x4010C0` | 17 | `and esp, -16`; `call polypiler_run`; exit through `int 0x80` |
| `ply_kernel::run()` | `0x4010E0` | 31 | Reserves eight bytes, stores 20 and 22 at `[esp]` and `[esp+4]`, calls `0x401100` |
| `ply_kernel::add(int, int)` | `0x401100` | 17 | `mov eax, [ebp+12]`; `mov eax, [ebp+8]`; `mov eax, [ebp+8]`; `add eax, [ebp+12]` |
| `polypiler_run` | `0x401120` | 16 | Reserves eight bytes, calls `0x4010E0` |

Its bytes differ from the 23.1.3 image recorded in the issue (`fafa16c0…`), at least in the toolchain
identification of `.comment`; the code and symbols above are the recorded ones. It exits with status 42 and writes
nothing.

`cdecl-values.elf` is built by

```bash
clang --target=i386-unknown-linux-gnu -c cdecl-values.s -o cdecl-values.o
ld.lld -m elf_i386 -static -nostdlib --entry=_start --build-id=none -o cdecl-values.elf cdecl-values.o
```

LLD 23.1.5 writes `Linker: LLD 23.1.5` into `.comment`; with `23.1.3` there, as the locked LLD writes it, the bytes
are the pinned image above, which is the committed file. Run natively, it exits 0 with empty stderr and writes the
eight bytes `dfffffff00000080` (SHA-256 `ba78a403b2d21959223eb447d159f631585474fe6daa1f20399b705ae57c4bf7`): the
EAX results `-33` of `polypiler_run_signed` (`-40 + 7`) and `Int32.MinValue` of `polypiler_run_wrapping`
(`Int32.MaxValue + 1`).

```bash
llvm-readelf --file-header --symbols native-sample.elf
llvm-objdump -d --x86-asm-syntax=intel native-sample.elf
```

The acceptance feature `mach-bin-elf-i386-scalar-lift.feature` translates both files back to C#, compiles the
result and compares it with the native process where the host runs i386 Linux code, and with the observations above
elsewhere. [Read-back example](../../../../docs/showcase/native-executables.md#read-back-a-linux-i386-elf-function)
