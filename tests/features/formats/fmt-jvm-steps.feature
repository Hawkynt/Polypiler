@EndToEnd @Layer.jvm
Feature: Steps of a variable on the JVM

  Scenario: A counter steps with one instruction
    Given a module whose function counts the bytes of an array that are not zero, i++ and count++ in a loop
    When it is translated to JVM bytecode and run by java with the bytes 1 0 2 3
    Then java prints 3
    And the class has 2 of "iinc" and 0 of "iadd"

  Scenario: A step behind the largest value traps and leaves the variable
    Given a module whose function steps an i32 with a check and gives it back from the handler
    When it is translated to JVM bytecode and run by java with 2147483647
    Then java prints 2147483647
    And the class has 0 of "iinc"
