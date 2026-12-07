@Layer.native @EndToEnd
Feature: x86 decoder integer core

  Scenario Outline: A protected32 instruction has a typed operand and exact length
    Given these x86 bytes "<bytes>" at address "00401000"
    When the x86 decoder reads one protected32 instruction
    Then its x86 text is "<text>", its length is <length>, and its flow is "<flow>"

    Examples:
      | bytes                | text                            | length | flow         |
      | 8B 44 24 04          | mov eax, dword [esp+0x4]        | 4      | Sequential   |
      | 01 D8                | add eax, ebx                    | 2      | Sequential   |
      | 66 B8 34 12          | mov ax, 0x1234                  | 4      | Sequential   |
      | B4 01                | mov ah, 0x01                    | 2      | Sequential   |
      | 8D 04 80             | lea eax, [eax+eax*4]            | 3      | Sequential   |
      | C2 08 00             | ret 0x0008                      | 3      | Return       |
      | FF 24 85 00 90 04 08 | jmp dword [eax*4+0x8049000]     | 7      | IndirectJump |
      | EE                   | out dx, al                      | 1      | Sequential   |
      | CD 10                | int 0x10                        | 2      | Trap         |

  Scenario: A relative jump uses the next instruction address
    Given these x86 bytes "EB FE" at address "00401000"
    When the x86 decoder reads one protected32 instruction
    Then its x86 branch target is "00401000"

  Scenario: An x87 instruction is retained with an opaque group
    Given these x86 bytes "D9 E8" at address "00401000"
    When the x86 decoder reads one protected32 instruction
    Then its x86 mnemonic is "fld1" in the group "float-simd"

  Scenario Outline: Undefined and truncated x86 instructions fail explicitly
    Given these x86 bytes "<bytes>" at address "00401000"
    When the x86 decoder reads one protected32 instruction
    Then x86 decoding fails with <code>

    Examples:
      | bytes       | code    |
      | 8D C0       | PLY3700 |
      | FE D0       | PLY3700 |
      | 8B 44 24    | PLY3701 |
      | B8 78 56    | PLY3701 |

  Scenario: Tracing a 16-byte encoding exceeds the instruction length limit
    Given these x86 bytes "66 66 66 66 66 66 66 66 66 66 66 66 66 66 66 90" at address "00401000"
    When the x86 decoder reads one protected32 instruction
    Then x86 decoding fails with PLY3702

  Scenario: The caller's mode determines the meaning of prefix-looking bytes
    Given these x86 bytes "48 89 F8" at address "00401000"
    When the x86 decoder reads two protected32 instructions
    Then the x86 instructions are "dec eax" with length 1 and "mov eax, edi" with length 2
