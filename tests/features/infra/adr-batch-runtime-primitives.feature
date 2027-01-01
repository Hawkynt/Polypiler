@Layer.core
Feature: The Batch runtime record
  Scenario: The record is indexed with its measurements
    Given docs/adr holds the record with "Area: legalization"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And the evidence lists script size and run time per option for every Batch fixture

  Scenario: Evidence without a record is refused
    Given a fixture docs/adr/evidence/0350/ with no record 0350
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075
