@EndToEnd @Layer.native
Feature: C++ writes a fixed number of digits as toFixed does
  toFixed rounds the exact value, and a tie to the larger magnitude; std::to_chars rounds a tie to the
  even digit.

  Scenario Outline: A tie goes to the larger magnitude
    Given the JavaScript text "x.toFixed(2)"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "0.13" for 0.125
    And the program prints "1.00" for 1.005
    And the program prints "-0.00" for -0.001

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Computed digits stay refused
    Given the JavaScript text "x.toFixed(x)"
    When it is translated to C++ for "cpp/cpp20"
    Then the translation is refused with "PLY1102"
