@Layer.core
Feature: The DIR memory-dependency record

  ADR 0201 (#2215) decides that DIR records memory dependencies as MemorySSA over effect partitions,
  a side structure built on demand, and not as resource versions threaded through DIR.

  Scenario: The record is indexed in the analysis block
    Given docs/adr holds the record with "Area: analysis"
    When AdrNumbering.Check runs over the repository
    Then it reports no PLY0075
    And its evidence folder measures options 1 and 3 on the largest and the smallest fixture

  Scenario: A record in the wrong block is refused
    Given a fixture record 0105 with "Area: analysis"
    When AdrNumbering.Check runs over the fixture
    Then it reports PLY0075 naming the block 0200-0299
