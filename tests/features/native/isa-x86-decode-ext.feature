@Layer.native @EndToEnd
Feature: x86 decoder, string and bit-manipulation groups

  Scenario Outline: Extension instructions decode under their feature
    Given the bytes "<bytes>" in mode protected32 with the features "<features>"
    When X86Decoder decodes one instruction
    Then the instruction is "<text>" with length <length>

    Examples:
      | bytes             | features | text                 | length |
      | 0F C8             |          | bswap eax            | 2      |
      | F3 A4             |          | rep movsb            | 2      |
      | F2 AE             |          | repne scasb          | 2      |
      | F3 0F B8 C1       | popcnt   | popcnt eax, ecx      | 4      |
      | F3 0F BD C1       | lzcnt    | lzcnt eax, ecx       | 4      |
      | C4 E2 60 F2 C1    | bmi1     | andn eax, ebx, ecx   | 5      |
      | C4 E2 62 F5 C1    | bmi2     | pext eax, ebx, ecx   | 5      |
      | C4 E3 7B F0 C1 08 | bmi2     | rorx eax, ecx, 0x08  | 6      |

  Scenario: F3 0F BD without the lzcnt feature is BSR
    Given the bytes "F3 0F BD C1" in mode protected32 with no features
    When X86Decoder decodes one instruction
    Then the instruction is "bsr eax, ecx" with length 4 and the F3 prefix recorded as ignored

  Scenario: POPCNT without its feature is rejected
    Given the bytes "F3 0F B8 C1" in mode protected32 with no features
    When X86Decoder decodes one instruction
    Then decoding fails with PLY3705 naming "popcnt"

  Scenario: A 256-bit VEX length on a BMI instruction is undefined
    Given the bytes "C4 E2 64 F2 C1" in mode protected32 with the features "bmi1"
    When X86Decoder decodes one instruction
    Then decoding fails with PLY3700

  Scenario: An unknown feature name is rejected before decoding
    Given a manifest with cpuFeatures "bmi3"
    When X86Features.Parse runs
    Then it fails with PLY3705 and the message lists the known features
