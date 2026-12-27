@Layer.core
Feature: The decision record on recognition and selection

  ADR 0400 (#2193) decides that recognition rules never ask the target and that legalization selects
  the native form, the library helper or the original code of a recovered operation.

  Scenario: The record is numbered in the recognition block and indexed
    Given docs/adr holds the new record with the line "Area: recognition"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And docs/adr/README.md lists the record with status "accepted" and issue #2193

  Scenario: The changed guides link to the record
    Given docs/architecture/PIPELINE.md and docs/architecture/SEMANTIC-RECOVERY.md after the change
    When DocumentationChecks.LinkErrors runs over both and over the record
    Then it returns no missing target
    And PIPELINE.md no longer contains the sentence "does not apply; `--explain-opt` reports it as"

  Scenario: A record outside its area block is refused
    Given a fixture repository whose record 0015 says "Area: recognition"
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075 naming the block 0400-0499
