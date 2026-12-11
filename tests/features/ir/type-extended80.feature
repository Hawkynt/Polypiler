@Layer.core
Feature: x87 double-extended
  f80, the x87 double-extended format (#131), has a 64-bit significand with an explicit integer bit:
  every operation rounds once to 64 bits in the stated mode, an invalid operation gives the real
  indefinite, a pseudo-denormal is accepted and normalized, and an unnormal is no value.

  Scenario Outline: Arithmetic is correctly rounded to 64 significand bits
    When "<op>" is interpreted with a = <a> and b = <b>
    Then the bits of the result are <bits>

    Examples:
      | op                | a   | b   | bits                   |
      | FDiv.f80[rne]     | 1.0 | 3.0 | 0x3FFDAAAAAAAAAAAAAAAB |
      | FDiv.f80[rtz]     | 1.0 | 3.0 | 0x3FFDAAAAAAAAAAAAAAAA |
      | FAdd.f80[rne]     | 1.0 | 1.0 | 0x40008000000000000000 |

  Scenario: Extended precision keeps what binary64 drops
    Given a = 1.0 and b = 2^-60 of type f80
    When "FAdd.f80[rne] %a, %b" is interpreted and the result converted to f64 with [rne]
    Then the f80 bits are 0x3FFF8000000000000008
    And the f64 result is exactly 1.0

  Scenario: Invalid operations give the real indefinite
    When "FDiv.f80[rne] 0.0, 0.0" is interpreted with nan(canonical)
    Then the bits are 0xFFFFC000000000000000

  Scenario: An unnormal constant is rejected
    Given the constant "f80(bits 0x3FFF0000000000000001)"
    When the module is verified
    Then verification fails with PLY0206 naming "unnormal"

  Scenario: A pseudo-denormal is accepted and normalized
    Given the f80 bit pattern 0x00008000000000000000
    When it is multiplied by 1.0 with FMul.f80[rne]
    Then the result bits are 0x00018000000000000000
