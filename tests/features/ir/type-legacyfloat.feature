@Layer.core
Feature: IBM hexadecimal and VAX F floats
  ibm32, the IBM System/360 hexadecimal float, and vaxf, the VAX F_floating in PDP-11 word order (#896),
  are storage-only formats without NaN, infinity and negative zero: every encoding decodes exactly into
  f64, a value encodes normalized and rounded once, and what has no image follows the range policy.

  Scenario Outline: Reference encodings decode exactly
    When the <type> bit pattern <bits> is converted to f64
    Then the result is <value>

    Examples:
      | type  | bits       | value    |
      | ibm32 | 0x41100000 | 1.0      |
      | ibm32 | 0xC276A000 | -118.625 |
      | ibm32 | 0x40280000 | 0.15625  |
      | ibm32 | 0x42010000 | 1.0      |
      | vaxf  | 0x00004080 | 1.0      |
      | vaxf  | 0x00000000 | 0.0      |

  Scenario: Encoding normalizes to a non-zero leading hex digit
    When the f64 value 1.0 is converted to ibm32 with [rne, trap Overflow]
    Then the bit pattern is 0x41100000, not 0x42010000

  Scenario: A VAX reserved operand is not a number
    Given the vaxf bit pattern 0x00008000
    When it is converted to f64
    Then the outcome is the trap InvalidOperation

  Scenario: Values without an image trap
    When the f64 value NaN is converted to ibm32 with [rne, trap Overflow]
    Then the outcome is the trap Overflow
