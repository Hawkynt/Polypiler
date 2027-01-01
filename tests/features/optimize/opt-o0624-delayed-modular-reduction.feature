@Layer.core
Feature: O0624 reduce a sum modulo a constant once per block instead of once per step
  A sum fits its word for thousands of steps, so the remainder is only needed behind as many as the
  intervals of what is added allow (#4624).

  Scenario: Adler-32 reduces every 5552 bytes
    Given the loop of Adler-32 with 32-bit sums starting at 1 and 0
    When it is optimized with only O0624 enabled
    Then the output reduces after at most 5552 bytes, and "Wikipedia" gives 0x11E60398

  Scenario: A visible intermediate value
    Given a loop that writes (s + x) % 65521 into an array for every step
    When it is optimized with only O0624 enabled
    Then the loop is unchanged

  Scenario: Switched off
    Given the loop of Adler-32 with 32-bit sums starting at 1 and 0
    When it is optimized with O0624 disabled
    Then the loop is unchanged
