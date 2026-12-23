# DOS MZ reader fixtures

These fixtures are original and licensed LGPL-3.0-or-later. They complement
[EXIT42.EXE](../loader/EXIT42.EXE) and [RELOC.EXE](../loader/RELOC.EXE) to
cover the legacy `ZM` signature, exact 512-byte page boundaries and trailing
overlay bytes.

The [manifest](manifest.json) maps `RELOC.EXE` at linear address `0x1100` for
passive static inspection without modifying any load-module byte or applying
relocations.

| Fixture | Size | Declared extent | Header | Load module | Overlay | SHA-256 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| `SWAP.EXE` | 37 | 37 (1 page, rem 37) | 32 (`ZM`) | 5 | 0 | `983f3455df5923a821b3a4a6c31e60ead468c23880a8d96c9fb2cdb416207502` |
| `FULL.EXE` | 512 | 512 (1 page, rem 0) | 32 (`MZ`) | 480 | 0 | `77ec90be07fe2b7aba7ed9d2c2f6ad0b4504fa45e10fc3b1ef7b73da2b5ce323` |
| `PAGE2.EXE` | 513 | 513 (2 pages, rem 1) | 32 (`MZ`) | 481 | 0 | `ceb4e0c4b92d814e94c1382c6af9e7e7a7900e949f48e2ca3ea07c5eafaa03f0` |
| `OVR.EXE` | 53 | 50 (1 page, rem 50) | 32 (`MZ`) | 18 | 3 (`2A 55 AA`) | `a5d7c91eee1d4754c4db8dce3973d66f37e7c232c743302394c81536b00c58fa` |
| `OVRCTRL.EXE` | 53 | 50 (1 page, rem 50) | 32 (`MZ`) | 18 | 3 (`01 55 AA`) | `4e38ec12dc77a86484f2ce85293598012b1e23515ffbdeb47f5744d53261bc1a` |

Each binary is reproduced byte for byte from [loader.asm](loader.asm) with NASM:

```bash
nasm -f bin -DSWAP    loader.asm -o SWAP.EXE
nasm -f bin -DFULL    loader.asm -o FULL.EXE
nasm -f bin -DPAGE2   loader.asm -o PAGE2.EXE
nasm -f bin -DOVR     loader.asm -o OVR.EXE
nasm -f bin -DOVRCTRL loader.asm -o OVRCTRL.EXE
```

`OVR.EXE` and `OVRCTRL.EXE` differ only in the first trailing byte (`0x2A` vs
`0x01`) after the declared 50-byte extent. The passive MZ reader keeps those
three trailing bytes in `Overlay` (and as a nonallocated `overlay` section with
warning `PLY3645`) without attributing active DOS loader memory exposure to the
declared image.
