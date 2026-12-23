@Layer.core
Feature: Guarded and observed facts
  A guarded fact holds inside the arm of the check it rests on and nowhere else; an observed fact
  drives no rewrite at all (ADR 0200). The fact here says that y holds x, which makes
  (x << 8) | (y >> 24) a rotation of x.

  Scenario: A guarded fact enables a rewrite inside its region only
    Given a function with "if (y == x) { r = (x << 8) | (y >> 24); } else { r = (x << 8) | (y >> 24); }"
    And the fact y = x with status Guarded and scope the then-branch
    When the rules run
    Then the then-branch holds a rotation of x by 8
    And the else-branch still holds "(x << 8) | (y >> 24)"
    And the refusal detail is "fact 'y' is guarded at '2' and not in scope here"
    And both versions agree on 1000 inputs from seed 2155, half of them taking the then-branch

  Scenario: An observed fact drives nothing directly
    Given the fact y = x with status Observed
    When the rules run on "r = (x << 8) | (y >> 24);"
    Then no rewrite uses the fact
    And the refusal detail names status "Observed"
