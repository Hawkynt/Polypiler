@EndToEnd @Layer.native
Feature: C++ gives every parameter of a list a name of its own
  Names that differ in their case alone are one name in snake_case. The second one gets a number, in the header
  as in the source.

  Scenario Outline: Pairs of names of a constructor, a method and a function
    Given the storing module "class Pair { constructor(f, F) { this.low = f; this.high = F; } norm(p, P) { return this.low * p + this.high * P; } } export function mix(k, K) { return k * 10 + K; } export function f(n) { return new Pair(n + 1, n + 2).norm(3, 4) * 100 + mix(n, 7); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then "f" of the storing C++ gives 1107 for 0 and 4657 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Names that differ keep their text
    Given the storing module "export function mix(k, other) { return k * 10 + other; } export function f(n) { return mix(n, 7); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "double mix(double k, double other) {"
    And "f" of the storing C++ gives 7 for 0 and 57 for 5
