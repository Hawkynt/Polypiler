@Layer.core
Feature: The decision record on capability levels

  ADR 0302 (#2198) names six capability levels and the component that answers each: representable,
  native, legalizable and observable are legality, profitable is preference, feasible is a constraint.

  Scenario: The record is numbered in the legalization block and indexed
    Given docs/adr holds the new record with the line "Area: legalization"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And docs/adr/README.md lists the record with status "accepted" and issue #2198

  Scenario: TARGETS.md names the six levels and links the record
    Given docs/architecture/TARGETS.md after the change
    When DocumentationChecks.LinkErrors runs over it
    Then it returns no missing target
    And the file contains the headings "Representable", "Native", "Legalizable", "Profitable", "Feasible" and "Observable"

  Scenario: A record with a number taken by another record is refused
    Given a fixture repository with two records numbered 0300
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075 naming the number 0300 twice
