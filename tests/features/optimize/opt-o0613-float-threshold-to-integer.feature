@Layer.core
Feature: O0613 compare an integer with an integer threshold instead of its float image with a float constant
  Sources are imported into the current tree IR; the rule runs alone, for a target whose integer comparison is cheaper.

  Scenario: A scaled counter is compared as an integer
    Given the C# function "bool F(int i) { if (i < 0 || i > 1000) return false; return i * 0.1 < 5; }"
    When it is optimized with only O0613 enabled
    Then the report says "true for 0 to 49 of 0 to 1000" and no floating-point number is left
    And both versions are true for 49 and 0
    And both versions are false for 50 and 1000

  Scenario: Equality after a rounding is an interval
    Given the C# function "bool F(int i) { if (i < 0 || i > 20000000) return false; return (float)i == 16777216f; }"
    When it is optimized with only O0613 enabled
    Then the report says "true for 16777216 to 16777217 of 0 to 20000000" and no floating-point number is left
    And both versions are true for 16777216 and 16777217
    And both versions are false for 16777215 and 16777218

  Scenario: The rounded product decides, not algebra
    Given the C# function "bool F(int i) => i * 0.1 > 0.3;"
    When it is optimized with only O0613 enabled
    Then the report says "true for 3 to 2147483647" and no floating-point number is left
    And both versions are true for 3 and 4
    And both versions are false for 2 and -3

  Scenario: A square is not monotone
    Given the C# function "bool F(int i) => (double)i * i < 10.0;"
    When it is optimized with only O0613 enabled
    Then nothing is rewritten and the report says "not each monotone"
    And both versions are true for 3 and -3
    And both versions are false for 4 and -4

  Scenario: The switch
    Given the C# function "bool F(int i) => i * 0.1 < 5;"
    When it is optimized with O0613 disabled
    Then nothing is rewritten and the report is empty
