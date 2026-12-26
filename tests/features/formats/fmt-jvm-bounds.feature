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

  Scenario: An index of two counters has no check
    Given a module whose function adds n to the 32 numbers of an array at r * 8 + c, r below 4 and c below 8
    When it is translated to JVM bytecode and run by java with -1 and 4
    Then java prints 495 and 500
    And the function never calls "toIntExact"

  Scenario: An index of a counter without a limit keeps its check
    Given a module whose function converts 65536 times each number below n to int
    When it is translated to JVM bytecode and run by java with 32769 and 2
    Then java prints "ArithmeticException" and 65536
    And the function calls "toIntExact"
