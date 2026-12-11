@Layer.core
Feature: Target profile dimensions

  TARGETS.md names the dimensions of a target profile (#2199); the source is a profile with the same
  dimensions, and no dimension is taken from the machine Polypiler runs on.

  Scenario: TARGETS.md lists every dimension
    Given docs/architecture/TARGETS.md after the change
    When the dimension table is read
    Then it has the rows "Language/version", "Execution model", "ISA", "CPU extensions", "OS/environment", "ABI", "Resource limits", "Semantic contract" and "Objective"
    And DocumentationChecks.LinkErrors returns no missing target for the file and for spec/targets/README.md

  Scenario: A missing row is caught
    Given a fixture copy of TARGETS.md without the row "Semantic contract"
    When the dimension table is read
    Then the check names the missing row "Semantic contract"
