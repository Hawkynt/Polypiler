@Layer.core
Feature: The instruction-description record
  Scenario: The record is indexed in the native block
    Given docs/adr holds the record with "Area: native"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And its evidence folder lists all 151 documented 6502 opcodes with agreement results

  Scenario: A record in the wrong block is refused
    Given a fixture record 0450 with "Area: native"
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075
