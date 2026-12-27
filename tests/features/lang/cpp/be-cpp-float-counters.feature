@EndToEnd @Layer.native
Feature: C++ counts loops of whole numbers with integers
  O0030 in C++ (#3492): a counter that a condition bounds is an integer, whatever its step; one of fractions stays a double.

  Scenario Outline: A counter with steps of two is an integer
    Given the counted module "const T = [3, 1, 4, 1, 5, 9, 2, 6, 5]; export function f(n) { let t = n | 0; for (let p = 0; p < T.length; p += 2) t = (t * 7 + T[p]) | 0; return t; }"
    When the counted module is translated to C++ with "--profile <profile>"
    Then the counted C++ contains "p += 2LL"
    And the counted C++ does not contain "ply_float_to_int"
    And "f" of the counted C++ gives 8839 for 0 and 25646 for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A counter of fractions stays a double
    Given the counted module "export function f(n) { let t = n | 0; for (let x = 0; x < 2; x += 0.5) t = (t + x * 2) | 0; return t; }"
    When the counted module is translated to C++ with "--profile cpp/cpp20"
    Then the counted C++ contains "double x"
    And "f" of the counted C++ gives 6 for 0 and 7 for 1

  Scenario: The pass is switched off
    Given the counted module "const T = [3, 1, 4]; export function f(n) { let t = n | 0; for (let p = 0; p < T.length; p += 2) t = (t * 7 + T[p]) | 0; return t; }"
    When the counted module is translated to C++ with "--disable-opt O0030"
    Then the counted C++ contains "double p"
    And "f" of the counted C++ gives 25 for 0 and 74 for 1
