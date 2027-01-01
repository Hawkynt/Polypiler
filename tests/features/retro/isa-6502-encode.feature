@Layer.basic
Feature: MOS 6502 assembler

  The 6502 backend ends in bytes (#1019). Mos6502Assembler turns assembly items into bytes per segment with
  the opcodes of spec/binary/mos6502/instructions.yaml, chooses zero-page forms, relaxes branches that are out of
  reach into an inverted branch over a JMP, and writes the same program as ca65 text, which the independent ca65
  and ld65 must assemble to the same bytes. An instruction the chip does not have is refused, never substituted.

  Scenario Outline: Instructions encode to their documented bytes
    When the item "<item>" is assembled at 0xC000
    Then the bytes are "<bytes>"

    Examples:
      | item              | bytes    |
      | LDA #$01          | A9 01    |
      | LDA $10           | A5 10    |
      | LDA a:$0010       | AD 10 00 |
      | STA $C000,X       | 9D 00 C0 |
      | ADC ($FB),Y       | 71 FB    |
      | JMP ($10FF)       | 6C FF 10 |

  Scenario: A branch within range stays short
    Given the items "loop: CLC", "ADC ($FB),Y", "INY", "CPY $FD", "BNE loop" assembled at 0xC003
    When the object is assembled
    Then the bytes are "18 71 FB C8 C4 FD D0 F8"

  Scenario: A branch out of range is relaxed to an inverted branch and a jump
    Given the item "BNE far" at 0xC000 and the label "far" at 0xC100
    When the object is assembled
    Then the bytes at 0xC000 are "F0 03 4C 00 C1"

  @ExternalInterop
  Scenario: The written assembly text reproduces the bytes in the independent assembler
    Given the items of the checksum routine "sum8"
    When the object is assembled and its text is assembled by ca65 and ld65 at 0xC000
    Then both byte sequences are "A9 00 A8 18 71 FB C8 C4 FD D0 F8 85 FE 60"

  Scenario: An instruction the chip does not have is refused
    When the item "STX $1000,X" is assembled
    Then the diagnostic PLY3430 is reported with "STX has no AbsoluteX addressing mode"
