@Layer.core
Feature: The verification chain
  Scenario: Every boundary has a check and an evidence class
    Given docs/quality/VERIFICATION.md after the change
    When the chain table is read
    Then it has the rows "input→imported", "imported→recovered", "recovered→optimized", "optimized→legalized", "legalized→artefact" and "end to end"
    And every row names a check and one of "tested", "bounded-checked", "proved"

  Scenario: A row without an evidence class is caught
    Given a fixture copy whose row "optimized→legalized" names no evidence class
    When the chain table is read
    Then the check names that row
