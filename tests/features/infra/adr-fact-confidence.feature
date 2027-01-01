@Layer.core
Feature: The decision record on fact confidence
  Scenario: The record is indexed in the analysis block
    Given docs/adr holds the record with "Area: analysis"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And PIPELINE.md lists the statuses Proven, Guarded, Assumed, Observed and Hypothesised

  Scenario: A dangling link is caught
    Given a fixture copy of PIPELINE.md linking "../adr/0299-missing.md"
    When DocumentationChecks.LinkErrors runs over it
    Then it names the missing target
