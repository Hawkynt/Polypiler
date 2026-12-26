@EndToEnd @Layer.jvm
Feature: Conditions on the JVM

  Scenario: The condition of a loop is one jump
    Given a module whose function adds i while i is less than n
    When it is translated to JVM bytecode and run by java with 5
    Then java prints what the interpreter gives
    And the function has one conditional jump and loads no boolean

  Scenario: A comparison with NaN takes the side it took
    Given a module whose function gives 1 when not x < 1.0 and x == x, else 2
    When it is translated to JVM bytecode and run by java with 0.5, 1.0 and NaN
    Then java prints what the interpreter gives

  Scenario: A comparison that is returned stays a boolean
    Given a module whose function returns i less than 16
    When it is translated to JVM bytecode and run by java with 16
    Then java prints what the interpreter gives
    And the function loads a boolean

  Scenario: A side a constant switches off is not written
    Given a module whose function throws where false holds and else returns n plus 1
    When it is translated to JVM bytecode and run by java with 41
    Then java prints what the interpreter gives
    And the function has no conditional jump and no athrow

  Scenario: An operand with an effect runs although the condition is decided
    Given a module whose function counts in the left operand of an and with false and returns the count
    When it is translated to JVM bytecode and run by java with 41
    Then java prints what the interpreter gives
    And the function calls the operand once
