@EndToEnd @Layer.jvm
Feature: Checked conversions of floats on the JVM

  Scenario: Two conversions in a function are two calls of one method
    Given a module whose function adds the checked int of x and of its negation
    When it is translated to JVM bytecode and run by java with 2147483647.5
    Then java prints 0
    And the class has 1 "athrow" and 2 calls of "$checked_i32"

  Scenario: A value outside the range still throws
    Given a module whose function adds the checked int of x and of its negation
    When it is translated to JVM bytecode and run by java with 2147483648.0
    Then java prints "ArithmeticException: Floating-point value out of range for 'i32'."
