@Layer.core
Feature: The decision record on IR levels
  Scenario: The record supersedes ADR 0009 in part, consistently
    Given the new record with "Supersedes in part: ADR 0009"
    And docs/adr/README.md whose row 0009 says "superseded in part by" the new record
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075

  Scenario: An inconsistent supersession is refused
    Given a fixture repository whose record 0020 says "Supersedes in part: ADR 0009"
    And whose index row 0009 still says "accepted"
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075 "record 0020 supersedes 0009 in part, but 0009's index row does not say so"

  Scenario: The guides link to the record
    Given IR.md, PIPELINE.md and MACHINE-IR.md after the change
    When DocumentationChecks.LinkErrors runs over them and the record
    Then it returns no missing target
