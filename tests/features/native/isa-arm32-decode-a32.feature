@Layer.native
Feature: ARM (A32) decoder

  Scenario Outline: An A32 word decodes with condition, operands and shift
    Given the word <word> at address 0x00008000 in mode arm
    When ArmDecoder decodes it
    Then the instruction is "<text>"

    Examples:
      | word       | text                    |
      | 0xE0800001 | add r0, r0, r1          |
      | 0xE0900001 | adds r0, r0, r1         |
      | 0x00800001 | addeq r0, r0, r1        |
      | 0xE1B000A1 | lsrs r0, r1, #1         |
      | 0xE1800401 | orr r0, r0, r1, lsl #8  |
      | 0xE4D03001 | ldrb r3, [r0], #1       |
      | 0xE92D4010 | push {r4, lr}           |
      | 0xE6BF0F30 | rev r0, r0              |
      | 0xE12FFF1E | bx lr                   |
      | 0xEF000000 | svc #0                  |

  Scenario: A rotated immediate is reported as its value
    Given the word 0xE3A00C01 in mode arm
    When ArmDecoder decodes it
    Then the instruction is "mov r0, #256"

  Scenario: A branch target includes the pipeline offset
    Given the word 0xEAFFFFFE at address 0x00008000 in mode arm
    When ArmDecoder decodes it
    Then the instruction is a Jump with target 0x00008000

  Scenario Outline: Undefined and unpredictable words are rejected
    Given the word <word> in mode arm
    When ArmDecoder decodes it
    Then decoding fails with <code>

    Examples:
      | word       | code    |
      | 0xE1000010 | PLY3800 |
      | 0xF0000000 | PLY3800 |
      | 0xE00F0090 | PLY3803 |

  Scenario: A floating-point instruction is decoded into its group
    Given the word 0xEE300A20 in mode arm
    When ArmDecoder decodes it
    Then the group is "float-simd" and the lifter will keep it opaque with PLY3802

  Scenario: Three bytes are not an instruction
    Given the bytes "01 00 80" in mode arm
    When ArmDecoder decodes them
    Then decoding fails with PLY3801 reporting 3 of 4 bytes
