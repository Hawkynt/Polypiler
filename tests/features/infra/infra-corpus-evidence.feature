@EndToEnd
Feature: Corpora are evidence
  What `corpus csharp` and `cipher kat` execute counts: with --gates a run writes a gate record per pair,
  and the capability report shows the pair at the state its best entry reached, with how many entries pass
  and how many were refused beside it.

  @Layer.go
  Scenario: An executed pair is no longer planned
    Given a corpus run in which the entries "mini.mixer" from csharp to go pass all their vectors
    When the capability report is built
    Then the pair csharp to go is "verified" with 1 fixture
    And its corpus counts are 1 entries, 1 passed and 0 refused

  @Layer.core
  Scenario: A failed entry gives no credit
    Given a corpus run in which the only entry "mini.mixer" from csharp to perl fails a vector
    When the capability report is built
    Then the pair csharp to perl is "executed" with 1 fixture
    And its corpus counts are 1 entries, 0 passed and 0 refused

  @Layer.core
  Scenario: A refused entry stands beside the state
    Given a corpus run in which the entries "mini.mixer mini.refused" from csharp to csharp pass or are refused
    When the capability report is built
    Then the pair csharp to csharp is "verified" with 1 fixture
    And its corpus counts are 2 entries, 1 passed and 1 refused
    And "docs/capabilities.md" shows "verified (native, tested): 1 of 2 entries pass, 1 refused"

  @Layer.core
  Scenario: A run of another commit does not count
    Given a corpus run in which the only entry "mini.mixer" from csharp to perl fails a vector
    When the capability report is built at another commit
    Then the report is refused with "PLY0058" and "the corpus ran at commit"
    And the report has no pair csharp to perl
