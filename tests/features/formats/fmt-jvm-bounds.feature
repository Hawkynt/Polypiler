@EndToEnd @Layer.jvm
Feature: Bounds of values on the JVM

  Scenario: A remainder by a constant has no check for overflow
    Given a module whose function gives the remainder of n by 16
    When it is translated to JVM bytecode and run by java with -17 and 35
    Then java prints -1 and 3
    And the function has no "athrow" and no "istore"

  Scenario: A quotient whose divisor may be -1 keeps its check
    Given a module whose function divides the smallest int by n
    When it is translated to JVM bytecode and run by java with -1 and 2
    Then java prints "ArithmeticException" and -1073741824
    And the function has an "athrow"
