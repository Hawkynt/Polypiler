@Layer.core
Feature: Dominance and loops of DIR
  The dominator and post-dominator trees, natural loops and liveness of a DIR function (#2211), keys of
  the analysis manager like the analyses of the tree. A cycle that no header dominates is marked as an
  irreducible region, never reported as a natural loop.

  Scenario: The loop of sum
    Given the DIR function sum of the core feature
    When LoopInfo is computed
    Then there is one loop with header "loop", latch "body" and exit "exit"
    And "loop" dominates "body" and "exit"

  Scenario: An irreducible region is marked, not reported as a natural loop
    Given the irreducible fixture of the structuring feature
    When LoopInfo is computed
    Then it reports no natural loop over A and B
    And it marks {A, B} as irreducible

  Scenario: Dominators agree with brute force
    Given 500 random DIR graphs of 1 to 8 blocks with seed 2162
    When DominatorTree is computed
    Then every immediate dominator equals the brute-force answer
