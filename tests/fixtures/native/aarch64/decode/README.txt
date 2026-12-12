Original A64 fixture inputs (LGPL-3.0-or-later).
a64.hex.txt holds the words of the test-design table of #915 and four words of each instruction shape of the
fuzz corpus (200 000 random words with seed 13 and two million words biased to the integer classes) that the
decoder and llvm-mc 23.1.5 agreed on. Clang, LLD, llvm-objdump and llvm-mc 23.1.5 (with +crc) produce the
independent recording: llvm-mc the alias text, llvm-objdump the addresses and branch targets.
a64-invalid.hex.txt lists refused words with their features and diagnostic; llvm-mc refuses each of them too.

From the repository root, regenerate it with the locked LLVM tools on PATH.

    python3 tooling/machine/a64-expected.py tests/fixtures/native/aarch64/decode/a64.hex.txt --output tests/fixtures/native/aarch64/decode/a64.expected.json

3618c23c3bb5cdc32d67257a20b7b6b972b6e654708e85de0efbd8dfb0f892b5  a64.hex.txt
ca41a0d10a30d246707f87926a853d3b928becf97b6fa59a065e2e387e0f8d7c  a64.expected.json
483ab835f0282f1de40c83ee4d44073c5f58e6a6ed1588cd8757581f14076beb  a64-invalid.hex.txt
