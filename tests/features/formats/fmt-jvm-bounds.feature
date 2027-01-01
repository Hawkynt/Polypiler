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

  Scenario: The remainder of a small counter is computed on int
    Given a module whose function adds up n times the remainder of x + 4 by 5 in 64 bits, x below 5
    When it is translated to JVM bytecode and run by java with -1 and 4
    Then java prints -10 and 40
    And the function has no "lrem" and no "l2i"

  Scenario: The remainder of a sum that may leave int stays on long
    Given a module whose function gives the remainder of n + 1 by 5 in 64 bits
    When it is translated to JVM bytecode and run by java with 2147483647 and 3
    Then java prints 3 and 4
    And the function has an "lrem"

  Scenario: The remainder of an unsigned number by a constant is one of long
    Given a module whose function gives the remainder of the unsigned number n * 3 by 65521
    When it is translated to JVM bytecode and run by java with -1 and 65521
    Then java prints 222 and 0
    And the function has an "lrem"
    And the function never calls "remainderUnsigned"

  Scenario: An unsigned quotient by a constant that uses the sign bit is one of the library
    Given a module whose function divides the unsigned number n by 4026531841
    When it is translated to JVM bytecode and run by java with -1 and 65521
    Then java prints 1 and 0
    And the function calls "divideUnsigned"

  Scenario: The sums of a checksum take no division
    Given a module whose function gives the Fletcher-16 checksum of the first n letters
    When it is translated to JVM bytecode and run by java with 5 and 8
    Then java prints 51440 and 1575
    And the function has no "irem" and no "lrem"

  Scenario: A dividend nothing is known of is divided
    Given a module whose function gives the remainder of n + 1 by 5
    When it is translated to JVM bytecode and run by java with -7 and 9
    Then java prints -1 and 0
    And the function has an "irem"
