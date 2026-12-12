@Layer.core
Feature: The equality-saturation record
  Scenario: The record is indexed in the optimization block
    Given docs/adr holds the record with "Area: optimization"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And its evidence lists the work units of both prototypes for every fixture

  Scenario: A number already used is refused
    Given a fixture repository with a second record 0300
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075
