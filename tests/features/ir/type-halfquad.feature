@Layer.core
Feature: binary16 and binary128
  IEEE 754 binary16 (f16) and binary128 (f128) are software models over the shared binary codec
  (#384): every operation of #116 and conversion of #117, rounded once in the operation's mode.

  Scenario Outline: Conversions to binary16 round and overflow as IEEE 754 requires
    When the f32 value <value> is converted with "FloatConvert.f16[<mode>]"
    Then the bits are <bits>

    Examples:
      | value        | mode | bits   |
      | 1.0          | rne  | 0x3C00 |
      | 65504.0      | rne  | 0x7BFF |
      | 65520.0      | rne  | 0x7C00 |
      | 65520.0      | rtz  | 0x7BFF |
      | 5.9604645e-8 | rne  | 0x0001 |
      | 2.9802322e-8 | rne  | 0x0000 |

  Scenario: binary128 division is correctly rounded
    When "FDiv.f128[rne] 1.0, 3.0" is interpreted
    Then the bits are 0x3FFD5555555555555555555555555555

  Scenario: Widening is exact
    Given the f16 bit pattern 0x0001
    When it is converted to f64 and back to f16 with [rne]
    Then the f64 value is 5.960464477539063e-08 and the f16 bits are 0x0001

  Scenario: Mixing f16 and f32 without conversion is rejected
    Given the IR "%r = FAdd.f32[rne] %a, %b" with a of type f16 and b of type f32
    When the module is verified
    Then verification fails with PLY0138
