@Layer.core
Feature: O0625 advance a ring index with a comparison instead of a remainder
  Sources are imported into the current tree IR; the rule runs alone, for a target whose comparison is cheaper than a remainder.

  Scenario: A ring buffer
    Given the C# function "int F(int size, int steps) { if (size <= 0) return -1; var head = 0; var seen = 0; for (var i = 0; i < steps; ++i) { seen = seen * 10 + head; head = (head + 1) % size; } return seen * 10 + head; }"
    When it is optimized with only O0625 enabled
    Then the output has no remainder
    And both versions give 120 for 3 and 3
    And both versions give 0 for 1 and 3

  Scenario: An index that may start outside
    Given the C# function "int F(int head, int size) { if (size <= 0) return -1; head = (head + 1) % size; return head; }"
    When it is optimized with only O0625 enabled
    Then nothing is rewritten and the report says "the index is not known to be from 0 to below the size"
    And both versions give 1 for 10 and 10

  Scenario: A size that may be 0
    Given the C# function "int F(int head, int size) { if (head < 0) return -1; return (head + 1) % size; }"
    When it is optimized with only O0625 enabled
    Then nothing is rewritten and the report says "the size may be 0 or below"
    And both versions fail for 0 and 0

  Scenario: An hour of the day
    Given the C# function "int F(int hour, int other) { if (hour < 0 || hour >= 24) return -1; return (hour + 7) % 24; }"
    When it is optimized with only O0625 enabled
    Then the output has no remainder
    And both versions give 23 for 16 and 0
    And both versions give 0 for 17 and 0
    And both versions give 6 for 23 and 0

  Scenario: The switch
    Given the C# function "int F(int hour, int other) { if (hour < 0 || hour >= 24) return -1; return (hour + 7) % 24; }"
    When it is optimized with O0625 disabled
    Then nothing is rewritten and the report is empty
