Original A32 fixture inputs (LGPL-3.0-or-later).
a32.hex.txt holds the words of the test-design table of #920 and one word of each instruction shape on which the
decoder and llvm-mc 23.1.7 agreed in 300 000 fuzzed words (seed 9). Clang, LLD, llvm-objdump and llvm-mc 23.1.7
(-triple=armv7a, -mattr=+hwdiv-arm) produce the independent recording: llvm-mc the text, llvm-objdump the
addresses and branch targets; the flow kind is read from the text and the condition field.
a32-invalid.hex.txt lists refused words with their features and diagnostic; llvm-mc refuses each of them too.

From the repository root, regenerate it with the locked LLVM tools on PATH.

    python3 tooling/machine/arm-expected.py tests/fixtures/native/arm32/decode/a32.hex.txt --output tests/fixtures/native/arm32/decode/a32.expected.json

e9a1fa6d901402ad5e6b40fc11cbac845cd25a949a28ef004b0357da3117e13f  a32.hex.txt
ce0857e3168ead0563381ed783d2457f24cd5d4808a5cd139eb79ace9c4bc576  a32.expected.json
865133592aba5aabf5f68963da1cc77b76b3f935a91d1ffc9e28160c65e5a360  a32-invalid.hex.txt
