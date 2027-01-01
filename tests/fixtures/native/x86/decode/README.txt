Original protected32 fixture inputs (LGPL-3.0-or-later).
The Intel SDM volume 2 and the issue's test-design table supply the encodings.
Clang, LLD and llvm-objdump 23.1.3 produce the independent recording.
The string, bit and BMI forms of #933 (ext.*) were recorded by llvm-objdump 23.1.5 with every feature enabled:
--mattr=+popcnt,+lzcnt,+bmi,+bmi2,+movbe; ext-invalid.hex.txt lists refused inputs with their features and diagnostic.

From the repository root, regenerate it with the locked LLVM tools on PATH.

    python3 tooling/machine/x86-expected.py tests/fixtures/native/x86/decode/core.hex.txt --output tests/fixtures/native/x86/decode/core.expected.json
    python3 tooling/machine/x86-expected.py tests/fixtures/native/x86/decode/ext.hex.txt --output tests/fixtures/native/x86/decode/ext.expected.json --mattr=+popcnt,+lzcnt,+bmi,+bmi2,+movbe

a26ed33525be25248ca0825ff991990c078d00780eeb521e9c04799983ada165  core.hex.txt
8fa0c6fe212ba2e7bd7f4791150403144e6fc8ff66d340690bd9963cb097586a  core.expected.json
d8ef1e927a7d93bc7b74b924bb6145e545c7324ff1f7b3549109902e9cd3c9d9  invalid.hex.txt
d81e2158c793fc0b188c52eca289c0fe34a65073e123974ad04c9a8c0a12a65f  discovery.s
c15a6f040bd6d34a2df653473440f1348043bcf6ec62d5828388a6c64fa76266  ext.hex.txt
fa6def1ae9922d274a4c52142df31c97b8e33fd38815c9e79f37ea46b9b33926  ext.expected.json
a91a8b77bc4952981da8f3e486b004779ddee95330ac5183e2faf3816a88f135  ext-invalid.hex.txt
