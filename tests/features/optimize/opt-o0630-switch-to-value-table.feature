@Layer.core
Feature: O0630 replace a switch that only chooses a constant by a table of the constants
  A switch whose sections only give constants needs no jumps: the constants are a table, and one
  comparison tells whether the key is in it (#4609).

  Scenario: Days of the month
    Given a switch over month 1 to 12 that returns 31, 28, 31, 30 and so on, and 0 otherwise
    When it is optimized with only O0630 enabled
    Then the function has one table of 12 bytes and no switch
    And 0, 2, 12 and 13 give 0, 28, 31 and 0

  Scenario: An arm with an effect
    Given the same switch with a call of Log in one arm
    When it is optimized with only O0630 enabled
    Then the switch stays and the report says "a section does more than give constants"

  Scenario: Switched off
    Given a switch over month 1 to 12 that returns 31, 28, 31, 30 and so on, and 0 otherwise
    When it is optimized with O0630 disabled
    Then the switch stays and the report is empty
