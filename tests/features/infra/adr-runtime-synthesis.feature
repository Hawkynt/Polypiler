@Layer.core
Feature: The decision record on runtime synthesis
  Scenario: The record is indexed in the legalization block
    Given docs/adr holds the record with "Area: legalization"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And BACKENDS.md has the section "Runtime synthesis" linking the record

  Scenario: A dangling link is caught
    Given a fixture copy of BACKENDS.md linking "../adr/0399-missing.md"
    When DocumentationChecks.LinkErrors runs over it
    Then it names the missing target
