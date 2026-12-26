@EndToEnd @Layer.native
Feature: C++ writes a floating-point number with its shortest digits
  The text of a number has the fewest digits that read back, laid out as ECMA-262 does. A stream
  writes fifteen digits, which name another number.

  Scenario Outline: The text of node
    Given the JavaScript text "String(x)"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "0.30000000000000004" for 0.30000000000000004
    And the program prints "100000000000000000000" for 1e20
    And the program prints "1e-7" for 0.0000001

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The digits of a computed radix stay refused
    Given the JavaScript text "x.toString(x)"
    When it is translated to C++ for "cpp/cpp20"
    Then the translation is refused with "PLY1102"
