@EndToEnd @Layer.jvm
Feature: Statements inside an expression on the JVM
  A step, an assignment or the comma inside an expression runs where the source evaluates it (#2953), written in
  place in the method that holds it: the operands before it wait, and no closure is made.

  Scenario Outline: A step after another operand runs in its place
    Given the JavaScript function "<body>" of a number x
    When it is translated to JVM bytecode and run by java on <x>
    Then java printed "<result>"
    And the classes hold no closure

    Examples:
      | body                                                             | x | result |
      | let i = x; const r = i * 100 + i++ * 10 + i; return r;           | 3 | 334    |
      | let y = 1; const b = x > 2 && (y = x * 2) > 7; return b ? y : -y; | 4 | 8      |
      | let y = 1; const b = x > 2 && (y = x * 2) > 7; return b ? y : -y; | 2 | -1     |
      | let n = x, s = 0, c = 0; while ((c = n--) > 0) s += c; return s; | 4 | 10     |

  Scenario: A lambda with a parameter stays a closure
    Given a module that calls a lambda of one parameter where it is made
    When it is translated to JVM bytecode and run by java on 5
    Then java printed "6"
    And the classes hold a closure
