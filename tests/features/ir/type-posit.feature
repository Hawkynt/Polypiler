@Layer.core
Feature: Posits
  posit8, posit16 and posit32 (es 0, 1 and 2) and the parametric posit<n,es> (#898) round every real
  result once to the nearest posit, never to zero or NaR, and know one exceptional value, NaR.

  Scenario Outline: Reference encodings
    When the <type> bit pattern <bits> is converted to f64
    Then the result is <value>

    Examples:
      | type    | bits       | value       |
      | posit8  | 0x40       | 1.0         |
      | posit8  | 0x60       | 2.0         |
      | posit8  | 0x7F       | 64.0        |
      | posit16 | 0x4000     | 1.0         |
      | posit16 | 0x5000     | 2.0         |
      | posit16 | 0x3000     | 0.5         |
      | posit16 | 0x7FFF     | 268435456.0 |
      | posit16 | 0x0001     | 3.725290298461914e-09 |
      | posit32 | 0x40000000 | 1.0         |

  Scenario: Results saturate at maxpos and minpos instead of overflowing
    Given a = posit16(bits 0x7FFF) and b = posit16(bits 0x0001)
    When "FMul.posit16 %a, %a" and "FMul.posit16 %b, %b" are interpreted
    Then the bits are 0x7FFF and 0x0001

  Scenario: NaR is the only exceptional value
    When "FDiv.posit16 1.0, 0.0" is interpreted
    Then the bits are 0x8000
    And converting that value to f64 gives NaN
    And "FCmp.oeq.posit16 %nar, %nar" is true

  Scenario: Negation is two's complement
    Given x = posit16(bits 0x5000)
    When "FNeg.posit16 %x" is interpreted
    Then the bits are 0xB000

  Scenario: Invalid parameters are rejected
    When the type "posit<1,0>" is resolved
    Then resolution fails with PLY0214
