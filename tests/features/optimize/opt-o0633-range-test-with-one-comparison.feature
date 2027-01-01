@Layer.core
Feature: O0633 test a value against two constant bounds with one unsigned comparison
  Sources are imported into the current tree IR; the rule runs alone, for a target whose table prefers it.

  Scenario: A decimal digit
    Given the C# function "bool F(int x) => x >= 48 && x <= 57;" for the target JavaScript
    When it is optimized with only O0633 enabled
    Then the output contains "((x - 48) >>> 0) <= 9" and no "&&"
    And both versions give False, True, True and False for 47, 48, 57 and 58

  Scenario: Bounds in unknown order
    Given the C# function "bool F(int x, int lo, int hi) => x >= lo && x <= hi;" for the target JavaScript
    When it is optimized with only O0633 enabled
    Then nothing is rewritten and the report says "a bound is no constant"
    And both versions give False for x = 5, lo = 5, hi = 3

  Scenario: The switch
    Given the C# function "bool F(int x) => x >= 48 && x <= 57;" for the target JavaScript
    When it is optimized with O0633 disabled
    Then nothing is rewritten and the report is empty
