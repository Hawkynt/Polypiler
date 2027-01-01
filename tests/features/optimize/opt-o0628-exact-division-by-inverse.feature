@Layer.core
Feature: O0628 divide with a multiplication when the remainder is known to be zero
  Sources are imported into the current tree IR; the rule runs alone, for a target whose wrapping product is cheaper than a division.

  Scenario: The number of records in a buffer
    Given the C# function "int F(int a, int b) { if (a < 0 || a > 1000 || b < 0 || b > 1000) return -1; var start = a * 12; var end = b * 12; return (end - start) / 12; }"
    When it is optimized with only O0628 enabled
    Then the output has no division
    And both versions give 3 for 2 and 5
    And both versions give -5 for 5 and 0

  Scenario: A length from outside
    Given the C# function "int F(int length, int b) => length / 12;"
    When it is optimized with only O0628 enabled
    Then nothing is rewritten and the report says "the dividend is not known to be a multiple of 12"
    And both versions give 3 for 40 and 0

  Scenario: A product that may have wrapped
    Given the C# function "int F(int a, int b) { var bytes = a * 12; return bytes / 12; }"
    When it is optimized with only O0628 enabled
    Then nothing is rewritten and the report says "the dividend is not known to be a multiple of 12"
    And both versions give -178956970 for 178956971 and 0

  Scenario: The switch
    Given the C# function "int F(int a, int b) { if (a < 0 || a > 1000) return -1; var bytes = a * 12; return bytes / 12; }"
    When it is optimized with O0628 disabled
    Then nothing is rewritten and the report is empty
