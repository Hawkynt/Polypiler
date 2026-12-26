@EndToEnd @Layer.jvm
Feature: Low words of 64-bit arithmetic on the JVM

  Scenario: An index computed in 64 bits is computed on int
    Given a module whose function adds the elements i * 4 + 1 and i * 4 + 2 of an array, computed in 64 bits
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 13
    And the class has 0 of "i2l", "lmul", "ladd" and "l2i"

  Scenario: A quotient is not cut before it is computed
    Given a module whose function cuts the quotient of 8589934592 and x to 32 bits
    When it is translated to JVM bytecode and run by java with 4
    Then java prints -2147483648
    And the class has 1 of "l2i"
