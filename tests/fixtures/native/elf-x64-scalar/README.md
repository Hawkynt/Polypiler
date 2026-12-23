# Linux x86-64 scalar ELF

The original `scalar.s` source describes the instruction sequence in the frozen `scalar.elf` test
fixture. The fixture uses a minimal ELF64 ET_EXEC container with one read-only executable load
segment and four sized function symbols. The process entry calls `polypiler_run` and passes its
result to the Linux exit system call. The bridge calls `run_values`, which passes 20 and 22 to
`add_values`. The two Int32 inputs arrive in EDI and ESI.

| File | SHA-256 |
| --- | --- |
| `scalar.s` | `7f36c1ab8e91858155b35dad06e18126544f73f457fa6d004f20aa06f77edcaa` |
| `scalar.elf` | `17a2a0e4c738c76e27627b2d13e81937b9c34a4dbe1b77d6555b853091266655` |

```bash
readelf --wide --file-header --program-headers --symbols scalar.elf
objdump -d -Mintel scalar.elf
```

The acceptance tests pass the file bytes to Polypiler, compile the recovered C#, and invoke
`RecoveredElf.Run()`. The numeric expectation is 42. A separate Clang and LLD 23.1.3 artifact
from the linked ELF writer work, SHA-256 `b7827269406f61e2d3040a64380a27e4a0146f193a3294a47df4064ada18a18b`,
was observed returning status 42 on Linux x86-64 and in QEMU 11.1.3. See the native showcase for
the CLI and C# driver. [Read-back example](../../../../docs/showcase/native-executables.md#read-back-a-linux-x86-64-elf-function)
