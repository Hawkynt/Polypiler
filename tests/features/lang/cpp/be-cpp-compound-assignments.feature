@EndToEnd @Layer.native
Feature: C++ writes an operation of a place on itself as a compound assignment
  A round of a cipher changes its words in place. C++ has an operator for that, which names the place once.

  Scenario Outline: The words of a round are changed in place
    Given the compounding module "export function f(n) { let a = (n | 0) >>> 0; const s = [a, 2]; s[1] = (s[1] + 7) >>> 0; a = (a ^ s[1]) >>> 0; return a | 0; }"
    When the compounding module is translated to C++ with "--profile <profile>"
    Then the compounding C++ contains "a ^= "
    And the compounding C++ contains "ply_at(s, 1) += 7u;"
    And "f" of the compounding C++ gives 9 for 0 and -10 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A signed sum wraps around
    Given the compounding module "export function f(n) { let x = n | 0; x = (x + 2147483647) | 0; return x; }"
    When the compounding module is translated to C++ with "--profile cpp/cpp20"
    Then the compounding C++ contains "x += 2147483647u;"
    And "f" of the compounding C++ gives 2147483647 for 0 and -2147483648 for 1

  Scenario: A value the right side changes is read first
    Given the compounding module "let k = 0; function next() { k = (k * 3 + 1) | 0; return k; } export function f(n) { k = n | 0; k = (k ^ next()) | 0; return k; }"
    When the compounding module is translated to C++ with "--profile cpp/cpp20"
    Then the compounding C++ does not contain "k ^= next()"
    And "f" of the compounding C++ gives 1 for 0 and 21 for 5
