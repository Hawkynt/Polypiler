@Layer.core
Feature: MOS 6502 instruction decoder

  Every later 6502 stage consumes decoded instructions (#1018). The decoder turns the bytes at an address
  into mnemonic, addressing mode, operand and length with the opcode matrix of
  spec/binary/mos6502/instructions.yaml; the 105 byte values the MCS6500 manual leaves undefined are refused,
  never decoded as NOP, and an instruction whose operand bytes are missing is refused rather than guessed.

  Scenario Outline: Documented opcodes decode to mnemonic, mode and operand
    Given an image with the bytes "<bytes>" at address 0xC000
    When the instruction at 0xC000 is decoded
    Then the mnemonic is <mnemonic>, the mode is <mode>, the operand is <operand> and the length is <length>

    Examples:
      | bytes    | mnemonic | mode             | operand | length |
      | A9 01    | LDA      | Immediate        | 0x0001  | 2      |
      | 71 FB    | ADC      | IndirectIndexedY | 0x00FB  | 2      |
      | 6C FF 10 | JMP      | Indirect         | 0x10FF  | 3      |
      | 96 10    | STX      | ZeroPageY        | 0x0010  | 2      |
      | 0A       | ASL      | Accumulator      | 0x0000  | 1      |
      | 60       | RTS      | Implied          | 0x0000  | 1      |

  Scenario: A backward branch resolves its target
    Given an image with the bytes "D0 F8" at address 0xC009
    When the instruction at 0xC009 is decoded
    Then the mnemonic is BNE and the branch target is 0xC003

  Scenario: The whole checksum routine disassembles like the independent disassembler
    Given the image of "sum8.bin" at 0xC000
    When the range 0xC000 to 0xC00D is swept
    Then 9 instructions are returned
    And line 4 of the disassembly text is "C004  71 FB     ADC ($FB),Y"

  Scenario: An undocumented opcode is refused
    Given an image with the bytes "02 60" at address 0x8000
    When the instruction at 0x8000 is decoded
    Then the diagnostic PLY3410 is reported with "$8000: opcode $02 is not a documented NMOS 6502 instruction"
    And no instruction is returned

  Scenario: A truncated instruction is refused
    Given an image whose last two bytes are "AD 00" at address 0xC0FE
    When the instruction at 0xC0FE is decoded
    Then the diagnostic PLY3411 is reported with "$C0FE: LDA needs 2 operand byte(s), 1 available"
