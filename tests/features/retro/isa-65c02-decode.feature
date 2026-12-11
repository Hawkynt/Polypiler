@Layer.core
Feature: 65C02 decoder variants

  A 65C02 program decoded with the NMOS table stops at the first STZ or BRA; decoded with the wrong CMOS
  variant it misreads RMB/BBR bytes as one-byte NOPs and loses step (#1029). Cmos65C02Decoder reads the table
  of the variant the profile names, spec/binary/synertek65c02, rockwell65c02 or wdc65c02/instructions.yaml.
  Every byte value is an instruction there: an opcode the data sheet reserves is a NOP of its defined length,
  marked reserved and reported with the warning PLY3460.

  Scenario Outline: CMOS instructions decode on every variant
    Given an image with the bytes "<bytes>" at 0xC000 and the CPU variant "wdc65c02"
    When the instruction at 0xC000 is decoded
    Then the text is "<text>" and the length is <length>

    Examples:
      | bytes    | text           | length |
      | 80 FE    | BRA $C000      | 2      |
      | 64 10    | STZ $10        | 2      |
      | B2 10    | LDA ($10)      | 2      |
      | 7C 00 20 | JMP ($2000,X)  | 3      |
      | 1A       | INC A          | 1      |
      | 89 80    | BIT #$80       | 2      |

  Scenario: A bit branch decodes with three bytes on WDC and Rockwell parts
    Given an image with the bytes "0F 10 05" at 0xC000 and the CPU variant "rockwell65c02"
    When the instruction at 0xC000 is decoded
    Then the text is "BBR0 $10,$C008" and the length is 3

  Scenario: The same byte is a one-byte reserved NOP on the base part
    Given an image with the bytes "0F 10 05" at 0xC000 and the CPU variant "synertek65c02"
    When the instruction at 0xC000 is decoded
    Then the mnemonic is NOP, the length is 1 and the instruction is marked reserved
    And the diagnostic PLY3460 is reported as a warning

  Scenario: STP exists only on the WDC part
    Given an image with the byte "DB" at 0xC000
    When it is decoded with "wdc65c02" and with "rockwell65c02"
    Then the first result is STP and the second is a reserved NOP

  Scenario: A truncated bit branch is refused
    Given an image whose last two bytes are "0F 10" and the CPU variant "wdc65c02"
    When the instruction is decoded
    Then the diagnostic PLY3411 is reported with "BBR0 needs 2 operand byte(s), 1 available"
