@EndToEnd @Layer.native
Feature: C++ writes an assignment used as a value as an assignment
  The value of an assignment is the variable it assigned. A lambda called in place is written only where a
  closure shares the variable.

  Scenario Outline: An assignment in a condition is written in it
    Given the assigning module "export function f(n) { n = n | 0; let t = n; let r = 0; while ((t = t - 1) > 0) r += t; return r; }"
    When the assigning module is translated to C++ with "--profile <profile>"
    Then the assigning C++ contains 'while ((t = t - 1'
    And the assigning C++ does not contain '[&]'
    And "f" of the assigning C++ gives 6 for 4 and 0 for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A field that may be null is read once and tested where it is read
    Given the assigning module "class A { constructor(name) { this.name = name; } } function label(a) { return a.name ? a.name : 'none!'; } export function f(n) { n = n | 0; return label(new A(n > 0 ? 'made' : null)).length; }"
    When the assigning module is translated to C++ with "--profile cpp/cpp20"
    Then the assigning C++ does not contain '[&]'
    And "f" of the assigning C++ gives 4 for 1 and 5 for 0

  Scenario: A variable a closure shares keeps the lambda
    Given the assigning module "export function f(n) { n = n | 0; let t = 0; const add = () => { t = t + 1; return t; }; const r = n > 2 ? (t = n) * 2 : 1; return r * 100 + add(); }"
    When the assigning module is translated to C++ with "--profile cpp/cpp20"
    Then the assigning C++ contains '[&]'
    And "f" of the assigning C++ gives 604 for 3 and 101 for 0
