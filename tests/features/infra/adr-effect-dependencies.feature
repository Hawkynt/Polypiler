@Layer.core
Feature: The decision record on effect dependencies
  Scenario: The record is indexed in the foundation block
    Given docs/adr holds the record with "Area: foundation" and "Builds on: ADR 0012"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075

  Scenario: IR.md links the record
    Given docs/architecture/IR.md after the change
    When DocumentationChecks.LinkErrors runs over it and the record
    Then it returns no missing target

  Scenario: A dangling link is caught
    Given a fixture copy of the record linking "0012-missing.md"
    When DocumentationChecks.LinkErrors runs over it
    Then it names the source and the missing target
