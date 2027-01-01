@Layer.core
Feature: O0627 test divisibility by a constant with one multiplication
  Sources are imported into the current tree IR; the rule runs alone, for a target whose table prefers it.

  Scenario: Divisible by three
    Given the C# function "bool F(uint x) => x % 3 == 0;" for the target JavaScript
    When it is optimized with only O0627 enabled
    Then the output contains "Math.imul(x, 2863311531)" and no "%"
    And both versions give True, True, False and True for 0, 3, 4 and 4294967295

  Scenario: The remainder is used
    Given the C# function "int F(uint x) { var r = x % 3; if (r == 0) return 9; return (int)r; }" for the target JavaScript
    When it is optimized with only O0627 enabled
    Then nothing is rewritten and the report is empty
    And both versions give 9, 9, 1 and 9 for 0, 3, 4 and 4294967295

  Scenario: The switch
    Given the C# function "bool F(uint x) => x % 3 == 0;" for the target JavaScript
    When it is optimized with O0627 disabled
    Then nothing is rewritten and the report is empty
