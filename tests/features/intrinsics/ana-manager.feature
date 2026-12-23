@Layer.core
Feature: Analysis manager

  The analyses of a function are computed lazily, each after its dependencies, and cached until a pass
  declares them invalid (#90). Invalidation drops what a pass did not preserve and everything derived from
  it; value-level and region-level invalidation drop only the facts that rest on the changed variable or
  memory. The fixed-point iteration of analyses is bounded by work, never by time. The IR of a scenario is
  written as "%name = Op.u32 operand, operand", one declaration per statement of the function's body.

  Scenario: A result is computed once and reused
    Given an analysis "count-blocks" with a compute counter
    When Get is called twice
    Then the compute counter is 1

  Scenario: Invalidation drops dependants but keeps preserved analyses
    Given analyses A, B depending on A, and C independent, all cached
    When Invalidate is called with a set preserving only C
    Then A and B are not cached
    And C is cached

  Scenario: Value-level invalidation keeps unrelated facts
    Given the IR "%a = Add.u32 %x, 1; %b = Mul.u32 %a, 2; %c = And.u32 %y, 255" with constant facts cached for %a, %b, %c
    When InvalidateValue is called for %a
    Then the facts of %a and %b are not cached
    And the fact of %c is still cached

  Scenario: A store through an unknown pointer does not drop arithmetic facts
    Given cached facts for "%s = Add.u32 %x, %y" and for the memory content "load %p"
    When InvalidateRegion is called for the unknown region
    Then the fact of %s is still cached
    And the fact of "load %p" is not cached

  Scenario: An exhausted budget degrades to Unknown
    Given a loop whose range analysis needs 20 sweeps and a budget of 4 sweeps with widening disabled
    When the analysis runs
    Then every fact of the loop's values is Unknown
    And PLY0301 is recorded once for that analysis and function

  Scenario: A dependency cycle is refused at registration
    Given analysis keys A depending on B and B depending on A
    When they are registered
    Then registration fails with PLY0303 naming the path "A -> B -> A"
