@Layer.core
Feature: The recovery-levels guide
  Scenario: The guide defines six levels and is indexed
    Given docs/architecture/RECOVERY-LEVELS.md
    When its headings are read
    Then it has the headings "Level 0" to "Level 5"
    And docs/README.md links it and DocumentationChecks.LinkErrors returns no missing target

  Scenario: A missing level is caught
    Given a fixture copy without the heading "Level 3"
    When its headings are read
    Then the check names "Level 3"
