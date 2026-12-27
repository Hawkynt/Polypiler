@EndToEnd @Layer.jvm
Feature: Array lengths on the JVM

  Scenario: A length that cannot be negative is not tested
    Given a module whose function makes an array of 16 numbers and one as long as that and adds their lengths
    When it is translated to JVM bytecode and run by java with 0
    Then java prints 32
    And the class has 2 of "newarray" and 0 of "ifge"

  Scenario: A negative length of a parameter traps
    Given a module whose function makes an array of n numbers and gives -1 from the handler of the overflow
    When it is translated to JVM bytecode and run by java with -2147483648
    Then java prints -1
    And the class has 1 of "newarray" and 1 of "ifge"
