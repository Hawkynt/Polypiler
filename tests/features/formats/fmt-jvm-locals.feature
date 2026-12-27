@EndToEnd @Layer.jvm
Feature: Locals on the JVM

  Scenario: A local is written where it gets its value
    Given a module whose function declares a sum and a counter and adds up to n
    When it is translated to JVM bytecode and run by java with 5
    Then java prints what the interpreter gives
    And the function writes 4 times to a local

  Scenario: A local that only one branch writes keeps its zero
    Given a module whose function sets a local to 7 when n is above 0 and returns it only then, else 3
    When it is translated to JVM bytecode and run by java with 1 and 0
    Then java prints what the interpreter gives
    And the function writes 2 times to a local
