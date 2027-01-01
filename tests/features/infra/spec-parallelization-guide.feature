@Layer.core
Feature: The parallelization guide
  Scenario: The guide states the six conditions and is indexed
    Given docs/architecture/PARALLELIZATION.md
    When its headings are read
    Then it has the headings "Independence", "Exceptions", "Ordered effects", "Reductions", "Synchronization" and "Placement"
    And DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md

  Scenario: A missing condition is caught
    Given a fixture copy without "Reductions"
    When its headings are read
    Then the check names "Reductions"

  Scenario: A dangling link is caught
    Given a fixture copy linking "../adr/0016-missing.md"
    When its links are checked
    Then the finding names "../adr/0016-missing.md"

  Scenario: Integer reductions are allowed, floating-point ones only under a contract
    Given docs/architecture/PARALLELIZATION.md
    When the section "Reductions" is read
    Then it allows integer arithmetic with wrapping
    And it allows floating point only under a contract that permits reassociation, never by default
