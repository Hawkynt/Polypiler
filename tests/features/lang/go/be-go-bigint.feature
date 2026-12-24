@EndToEnd @Layer.go
Feature: Go backend: integers of any size
  Go has them as big.Int, a type of its library that is changed in place, starts as nil behind a pointer and
  leaves the conversion of a value outside 64 bits undefined; the IR has values. The interpreter is the oracle.

  Scenario Outline: Every operation gives what the interpreter gives
    Given the module of every operation on integers of any size
    When it is translated to Go for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A division by zero traps
    Given the module of every operation on integers of any size
    When it is translated to Go for "go1.27"
    Then "Divide" of 1 and 0 gives "trap: divide by zero"
    And "Remainder" of 1 and 0 gives "trap: divide by zero"

  Scenario Outline: What nothing was stored into is zero
    Given the module of the places of integers of any size
    When it is translated to Go for "<profile>"
    Then each place holds zero until something is stored into it

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: BigInt of JavaScript gives what node gives
    Given the JavaScript functions that compute with BigInt
    When it is translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
