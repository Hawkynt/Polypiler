# Linux x86-64 register and flags snippet

The original `register-flags.s` fixture places four guest bytes at `0x500000`. They move EDI into
EAX, set carry, and set the direction flag. The capture uses flag-neutral stores before reading
RFLAGS. Native Linux and QEMU user-mode both produced the same 32 bytes with exit status 0 and no
standard error.

With locked Clang, LLD and QEMU user-mode on `PATH`, run the following from this folder.

```bash
clang --target=x86_64-unknown-linux-gnu -c register-flags.s -o register-flags.o
ld.lld -m elf_x86_64 -static -nostdlib --entry=_start --build-id=none \
  --section-start=.snippet=0x500000 -o register-flags.elf register-flags.o
./register-flags.elf > native.out
qemu-x86_64 -cpu max register-flags.elf > emulated.out
cmp native.out emulated.out
```

| Original evidence | SHA-256 |
| --- | --- |
| `register-flags.s` | `eb9bfdf7fed1469ff92ee45cd903edf342f1a50639fdece37227eeaff8db697e` |
| `register-flags.elf` | `f8ab720d9d4667437b895572954bf21b64c77e41657c09e77f0b2a959f37f3c1` |
| `native.out` and `emulated.out` | `4c76b6d7786f973820d43821d35643270024c404822a496668faec573921cc27` |

The four little-endian qwords are RAX `0x80000001`, RDI `0x1234567880000001`, R8
`0x1122334455667788`, and RFLAGS `0x603`. The acceptance test compares the selected GPRs
and the seven modeled flags with the values in `register-flags.mvec.json`.
