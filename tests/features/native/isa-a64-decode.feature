@Layer.native
Feature: A64 decoder integer core

  Scenario Outline: An A64 word decodes to its preferred disassembly
    Given the A64 word "<word>" at address "00400000"
    When the A64 decoder reads it
    Then its A64 text is "<text>", its canonical mnemonic is "<mnemonic>", and its flow is "<flow>"

    Examples:
      | word     | text                    | mnemonic | flow            |
      | 8B020020 | add x0, x1, x2          | Add      | Sequential      |
      | EB01001F | cmp x0, x1              | Subs     | Sequential      |
      | 910003E0 | mov x0, sp              | Add      | Sequential      |
      | D2A00020 | mov x0, #65536          | Movz     | Sequential      |
      | D3441C00 | ubfx x0, x0, #4, #4     | Ubfm     | Sequential      |
      | 9A9F17E0 | cset x0, eq             | Csinc    | Sequential      |
      | 9B017C00 | mul x0, x0, x1          | Madd     | Sequential      |
      | F8408C20 | ldr x0, [x1, #8]!       | Ldr      | Sequential      |
      | A9408420 | ldp x0, x1, [x1, #8]    | Ldp      | Sequential      |
      | D503201F | nop                     | Hint     | Sequential      |
      | D503233F | hint #25                | Hint     | Sequential      |
      | D65F03C0 | ret                     | Ret      | Return          |
      | D4000021 | svc #0x1                | Svc      | Trap            |

  Scenario: A branch target is relative to the instruction's own address
    Given the A64 word "54800000" at address "00400000"
    When the A64 decoder reads it
    Then its A64 branch target is "00300000"

  Scenario Outline: An instruction of a group that is not lifted is kept opaque
    Given the A64 word "<word>" at address "00400000"
    When the A64 decoder reads it with the features "<features>"
    Then it is kept opaque in the group "<group>" with the text "<text>"

    Examples:
      | word     | features | group      | text                |
      | 1E212800 |          | float-simd | fadd s0, s0, s1     |
      | C85F7C20 |          | atomic     | ldxr x0, [x1]       |
      | D53BE040 |          | system     | mrs x0, CNTVCT_EL0  |
      | 1AC04000 | crc      | crc        | crc32b w0, w0, w0   |

  Scenario Outline: Refused A64 input fails explicitly
    Given the A64 bytes "<bytes>" at address "<address>"
    When the A64 decoder reads it
    Then A64 decoding fails with <code>

    Examples:
      | bytes       | address  | code    |
      | FF FF FF FF | 00400000 | PLY3850 |
      | E0 FF 00 32 | 00400000 | PLY3850 |
      | 00 40 C0 1A | 00400000 | PLY3853 |
      | 1F 20 03    | 00400000 | PLY3851 |
      | 1F 20 03 D5 | 00400002 | PLY3851 |

  Scenario: A mode other than a64 is refused
    Given the A64 bytes "1F 20 03 D5" at address "00400000"
    When the A64 decoder reads it in the mode "thumb"
    Then A64 decoding fails with PLY3854
