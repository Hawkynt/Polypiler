@Layer.core
Feature: Packed bit fields

  Scenario Outline: Fields are extracted by bit order
    Given the record Ctl with order <order> over the unit value 0xB5
    When the fields mode (3 bits at offset 0) and level (5 bits at offset 3) are loaded
    Then mode is <mode> and level is <level>

    Examples:
      | order | mode | level |
      | lsb0  | 5    | 22    |
      | msb0  | 5    | 21    |

  Scenario: A store changes only its own bits
    Given the record Ctl with order lsb0 over the unit value 0xB5
    When "PackedStore %p, level, 1 [fit=trap Overflow]" is interpreted
    Then the unit value is 0x0D

  Scenario: A signed field sign-extends
    Given a field "delta: i4 @bits(unit=0, offset=4)" over the unit value 0xF0 with order lsb0
    When "PackedLoad.i4 %p, delta" is interpreted
    Then the result is -1

  Scenario Outline: A value that does not fit follows the fit rule
    Given the 3-bit field mode
    When "PackedStore %p, mode, 9 [fit=<rule>]" is interpreted over the unit value 0x00
    Then the outcome is <result>

    Examples:
      | rule          | result              |
      | wrap          | the unit value 0x01 |
      | trap Overflow | the trap Overflow   |

  Scenario: A store to a device register reads and writes the whole register
    Given the record Ctl placed on a Device:vic2 region
    When "PackedStore %p, mode, 2 [fit=wrap]" is interpreted
    Then the trace is one Device.Read followed by one Device.Write on that register

  Scenario: A field that leaves its unit is rejected
    Given "x: u6 @bits(unit=0, offset=4)" in a record with units u8
    When the module is verified
    Then verification fails with PLY0162
