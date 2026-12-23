@Layer.core
Feature: Accesses of an operation
  The accesses of ADR 0016: what each operation touches, with its allocation, offset range, size and
  faults, and the dependence kind between two of them.

  Scenario: Two stores to disjoint halves do not conflict
    Given the C# statements "a[i] = 1; a[i + 4] = 2;" with i in [0, 3] and a of length 8
    When the accesses of both stores are computed
    Then their offset ranges are [0, 3] and [4, 7]
    And Conflicts returns none

  Scenario: An unknown index covers the whole array
    Given the statement "a[j] = 1;" with j unknown
    When its access is computed
    Then the offset range is the whole array and MayFault is "bounds"

  Scenario: A volatile store conflicts with every volatile access
    Given a volatile store to device range 0xD020 and a volatile load from 0xD011
    When Conflicts is asked
    Then it returns "order"
