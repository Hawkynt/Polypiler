@EndToEnd @Layer.native
Feature: C++ computes whole numbers with integers
  O0030 in C++ (#3480): the arithmetic of JavaScript numbers that only ever hold whole numbers runs on integers;
  what shows the sign of a zero stays a double.

  Scenario Outline: An index of whole numbers is computed with integers
    Given the whole-number module "const B = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3]; export function f(n) { let s = 0; for (let i = 0; i < 4; i++) s = (s * (n & 15) + B[i * 4 + 1]) | 0; return s; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "(i * 4LL) + 1"
    And the whole-number C++ does not contain "ply_float_to_int"
    And "f" of the whole-number C++ gives 7 for 0 and 1937 for 10

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A value whose negative zero is seen stays a double
    Given the whole-number module "export function f(x) { const p = -(x | 0) % 17; return 1 / p < 0 ? 1 : 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "std::fmod"
    And "f" of the whole-number C++ gives 1 for 17 and 1 for 0

  Scenario: An index past the largest integer throws
    Given the whole-number module "const B = [3, 1, 4]; export function f(n) { return B[(n | 0) + 1]; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then "f" of the whole-number C++ gives 1 for 0 and 4 for 1
    And "f" of the whole-number C++ throws "integer overflow" for 2147483647

  Scenario: The pass is switched off
    Given the whole-number module "const B = [3, 1, 4, 1]; export function f(n) { return B[(n & 1) * 2 + 1]; }"
    When the whole-number module is translated to C++ with "--disable-opt O0030"
    Then the whole-number C++ contains "static_cast<double>"
    And "f" of the whole-number C++ gives 1 for 0 and 1 for 1
