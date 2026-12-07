@Layer.core
Feature: MOS 6502 instruction semantics (core set)

  A decoded instruction is only a name (#1027). Mos6502Semantics expands 54 of the 56 documented
  mnemonics into MachineIR: registers and each flag read and written on their own, memory as byte loads
  and stores at computed addresses, the stack as memory at 0x0100 + SP. The machine interpreter runs the
  fragment from a given state; ADC and SBC belong to the arithmetic extension and are refused here.

  Scenario Outline: Shifts move the outgoing bit into carry
    Given A = <a> and C = <c>
    When the instruction "<bytes>" is expanded and interpreted
    Then A = <result>, C = <cout>, N = <n> and Z = <z>

    Examples:
      | bytes | a    | c | result | cout | n | z |
      | 0A    | 0x81 | 0 | 0x02   | 1    | 0 | 0 |
      | 4A    | 0x01 | 0 | 0x00   | 1    | 0 | 1 |
      | 2A    | 0x80 | 1 | 0x01   | 1    | 0 | 0 |
      | 6A    | 0x01 | 1 | 0x80   | 1    | 1 | 0 |

  Scenario: Compare sets carry for greater-or-equal and leaves A alone
    Given A = 0x40
    When the instruction "C9 41" is expanded and interpreted
    Then A = 0x40, C = 0, Z = 0 and N = 1

  Scenario: Indexed zero-page addressing wraps inside page zero
    Given X = 0x02, mem[0x0001] = 0x5A and mem[0x0101] = 0xA5
    When the instruction "B5 FF" is expanded and interpreted
    Then A = 0x5A

  Scenario: The NMOS indirect jump does not carry into the high byte of the pointer
    Given mem[0x10FF] = 0x34, mem[0x1000] = 0x12 and mem[0x1100] = 0x56
    When the instruction "6C FF 10" is expanded and interpreted
    Then PC = 0x1234

  Scenario: JSR pushes the address of its last byte and RTS returns behind it
    Given S = 0xFF and the bytes "20 10 C0" at 0xC000 and "60" at 0xC010
    When two instructions are interpreted starting at 0xC000
    Then after the first PC = 0xC010, S = 0xFD, mem[0x01FF] = 0xC0 and mem[0x01FE] = 0x02
    And after the second PC = 0xC003 and S = 0xFF

  Scenario: PHP pushes the break bit and bit 5 set
    Given S = 0xFF and the flags N=0 V=0 D=0 I=1 Z=1 C=1
    When the instruction "08" is expanded and interpreted
    Then mem[0x01FF] = 0x37 and S = 0xFE

  Scenario: ADC is not expanded by this component
    Given the decoded instruction "69 01"
    When the core semantics are asked to expand it without the arithmetic extension registered
    Then the diagnostic PLY3415 is reported with "ADC has no semantics in this profile"
