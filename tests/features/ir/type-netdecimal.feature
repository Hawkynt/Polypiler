@Layer.core
Feature: .NET decimal
  netdec is the 96-bit scaled decimal of .NET (#897): a coefficient below 2^96, a sign and a scale
  0..28. Its arithmetic keeps the scale .NET keeps, rounds half to even only when a result does not
  fit, and traps instead of producing an infinity.

  Scenario Outline: Arithmetic keeps the .NET scale
    When "<op>" is interpreted on netdec operands <a> and <b>
    Then the result prints as <result> with scale <scale>

    Examples:
      | op   | a    | b    | result | scale |
      | FAdd | 0.1  | 0.2  | 0.3    | 1     |
      | FAdd | 1.10 | 1.90 | 3.00   | 2     |
      | FMul | 1.5  | 1.5  | 2.25   | 2     |
      | FDiv | 1    | 8    | 0.125  | 3     |

  Scenario: Division without a finite expansion rounds at 28 digits
    When "FDiv" is interpreted on netdec operands 1 and 3
    Then the result is 0.3333333333333333333333333333 with scale 28

  Scenario: Overflow traps instead of producing infinity
    Given a = 79228162514264337593543950335 (decimal.MaxValue) and b = 1
    When "FAdd.netdec[rne, trap Overflow] %a, %b" is interpreted
    Then the outcome is the trap Overflow

  Scenario: Division by zero traps
    When "FDiv.netdec[rne, trap DivideByZero] 1, 0" is interpreted
    Then the outcome is the trap DivideByZero

  Scenario: A scale above 28 is rejected
    Given a netdec constant whose flags encode scale 29
    When the module is verified
    Then verification fails with PLY0211
