@Layer.core
Feature: Z80 instruction decoder

  Nothing Z80 can be lifted or round-tripped before its bytes are decoded (#1052). The decoder turns the bytes
  at an address into mnemonic, operands and length with the table of spec/binary/z80/instructions.yaml, across
  the unprefixed, CB, ED, DD, FD, DD CB and FD CB tables; encodings Zilog's UM0080 does not document are
  refused rather than decoded, a DD or FD prefix without documented effect is never taken for NOP, and an
  instruction whose bytes end early is refused rather than guessed.

  Scenario Outline: Documented encodings decode across the prefix tables
    Given an image with the bytes "<bytes>" at 0x8000
    When the instruction at 0x8000 is decoded
    Then the text is "<text>" and the length is <length>

    Examples:
      | bytes       | text            | length |
      | 3E 7F       | LD A,$7F        | 2      |
      | C6 01       | ADD A,$01       | 2      |
      | CB 47       | BIT 0,A         | 2      |
      | ED B0       | LDIR            | 2      |
      | DD 7E 05    | LD A,(IX+$05)   | 3      |
      | FD 36 FD 2A | LD (IY-$03),$2A | 4      |
      | DD CB 05 46 | BIT 0,(IX+$05)  | 4      |
      | 10 FE       | DJNZ $8000      | 2      |

  Scenario Outline: Undocumented encodings are refused
    Given an image with the bytes "<bytes>" at 0x8000
    When the instruction at 0x8000 is decoded
    Then the diagnostic <code> is reported

    Examples:
      | bytes       | code    |
      | CB 30       | PLY3501 |
      | DD 44       | PLY3501 |
      | ED 54       | PLY3501 |
      | DD CB 05 40 | PLY3501 |
      | DD 00       | PLY3503 |
      | DD FD 21    | PLY3503 |

  Scenario: A truncated indexed instruction is refused
    Given an image whose last two bytes are "DD 7E" at 0x8000
    When the instruction at 0x8000 is decoded
    Then the diagnostic PLY3502 is reported with "$8000: instruction is truncated after 2 byte(s)"
