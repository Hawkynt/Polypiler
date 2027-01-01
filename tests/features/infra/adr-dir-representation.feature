@Layer.core
Feature: The DIR representation record
  Scenario: The record is numbered in the ir block and indexed
    Given docs/adr holds the record with "Area: ir"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And docs/adr/evidence/ holds a folder named after the record's number with the measurement table

  Scenario: Evidence without the record is refused
    Given a fixture docs/adr/evidence/0150/ with no record 0150
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075 for the evidence folder
