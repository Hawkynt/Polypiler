@EndToEnd @Layer.native
Feature: C++ backend: integers of any size
  The C++ standard library has no integer beyond 64 bits. The generated code brings a value type with the
  operators of C++'s own integers. The interpreter and node are the oracles.

  Scenario Outline: Every operation gives what the interpreter gives
    Given the module of every operation on integers of any size
    When it is translated to C++ for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Long division guesses every digit of the quotient right
    Given the module of every operation on integers of any size
    When it is translated to C++ for "cpp/cpp20"
    Then the quotients and remainders of long divisions are those of the interpreter

  Scenario: A division by zero traps
    Given the module of every operation on integers of any size
    When it is translated to C++ for "cpp/cpp20"
    Then "Divide" of 1 and 0 throws "divide by zero"
    And "Remainder" of 1 and 0 throws "divide by zero"

  Scenario: The lengths at which a value stops holding its digits itself make no difference
    Given the module of every operation on integers of any size
    When it is translated to C++ for "cpp/cpp20"
    Then the operations on values of 64, 256 and 288 bits are those of the interpreter

  Scenario Outline: Only a result with room for more than 288 bits allocates
    Given the module of every operation on integers of any size
    When it is translated to C++ for "<profile>"
    Then the power 162 of three and the operations on 128 bits allocate nothing
    And the power 163 of three allocates
    And a value whose digits were moved away is zero or a copy

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: What nothing was stored into is zero
    Given the module of the places of integers of any size
    When it is translated to C++ for "cpp/cpp17"
    Then each place holds zero until something is stored into it

  Scenario: BigInt of JavaScript gives what node gives
    Given the JavaScript functions that compute with BigInt
    When it is translated to C++ for "cpp/cpp20"
    Then every call gives what node gives

  Scenario Outline: The low bits of a word shifted as an integer of any size are read from the word
    Given the module of words shifted as integers of any size
    When it is translated to C++ for "<profile>"
    Then the C++ reads no word from an integer of any size
    And every word shifted by -65 to 65 is that of the interpreter

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A word shifted out of its type is not masked
    Given the module of words shifted as integers of any size
    When it is translated to C++ for "cpp/cpp20"
    Then "ShiftU64" of 255 by 64 gives 0
    And "ShiftU64" of 255 by -64 gives 0
