@EndToEnd @Layer.native
Feature: C++ calls a function value as a function
  The function and its arguments stand in the call. They are held in variables only where the order of the
  source would be lost otherwise.

  Scenario Outline: A function value in a field is called in place
    Given the calling module "class A { constructor(k) { /** @type {function(number, number): number} */ this.g = (a, b) => a * k + b; } run(n) { return this.g(n, 5); } } export function f(n) { n = n | 0; return new A(n).run(n + 1); }"
    When the calling module is translated to C++ with "--profile <profile>"
    Then the calling C++ contains 'ply_nonnull_fn(this->g)('
    And the calling C++ does not contain '[&]'
    And "f" of the calling C++ gives 11 for 2 and 5 for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Arguments that depend on each other are evaluated from left to right
    Given the calling module "let c = 0; function next() { c = c + 1; return c; } class A { constructor(k) { /** @type {function(number, number): number} */ this.g = (a, b) => a * k + b; } } export function f(n) { n = n | 0; c = n; return new A(10).g(next(), next()); }"
    When the calling module is translated to C++ with "--profile cpp/cpp20"
    Then the calling C++ does not contain 'ply_nonnull_fn(this->g)(next(), next())'
    And "f" of the calling C++ gives 12 for 0 and 67 for 5
