@Layer.core
Feature: The tree-DIR round trip
  Every function of the C# prototype fixtures that converts into DIR is structured back into the tree.
  The original tree is the oracle: the round trip changes no result, no trap and no output, every backend
  takes the module as it takes the original, and a second round trip writes the same IR text.

  @Slow
  Scenario: Every prototype fixture survives the round trip
    Given every fixture under tests/fixtures/prototype
    When each function is converted to DIR and structured back
    Then IrInterpreter gives the same results and output as on the original
    And every backend accepts the module in every profile

  Scenario: The round trip is idempotent
    Given a function that has been round-tripped once
    When it is round-tripped again
    Then its IR text is unchanged

  Scenario: A function left as tree is reported, not failed
    Given a fixture function holding an await
    When the round trip runs
    Then PLY4107 is reported and the function is unchanged
