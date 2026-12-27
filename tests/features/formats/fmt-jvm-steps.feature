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

  Scenario: An element steps on the operand stack
    Given a module whose function reads the bytes of an array at the position an element of another array holds
    When it is translated to JVM bytecode and run by java with the bytes 1 0 2 3
    Then java prints 6
    And the class has 1 of "dup_x2" and 1 of "iastore"

  Scenario: An element that steps behind the largest value traps and keeps its value
    Given a module whose function steps an element with a check and gives it back from the handler
    When it is translated to JVM bytecode and run by java with 2147483647
    Then java prints 2147483647

  Scenario: An element of a view steps
    Given a module whose function steps an element of a view of the array of n and gives back the array's element
    When it is translated to JVM bytecode and run by java with 41
    Then java prints 42

  Scenario: A step outside a view traps
    Given a module whose function steps the element behind a view of one number and gives -1 from the handler
    When it is translated to JVM bytecode and run by java with 41
    Then java prints -1
