@EndToEnd @Layer.native
Feature: C++ has no condition the types decide
  A test whose answer is a constant is not written, nor the code it switches off. A test that calls a function
  runs all the same.

  Scenario Outline: A test of an array that always is one is not written
    Given the decided module "class B { constructor() { this.b = []; } feed(n) { if (!this.b) this.b = []; this.b.push(n | 0); } size() { return this.b ? this.b.length : 0; } } export function f(n) { n = n | 0; const x = new B(); x.feed(n); x.feed(n); return x.size() + n; }"
    When the decided module is translated to C++ with "--profile <profile>"
    Then the decided C++ has no constant condition
    And "f" of the decided C++ gives 7 for 5 and 0 for -2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test that calls a function is still run
    Given the decided module "function t(l) { l.push(1); return l.length > 0; } export function f(n) { const l = [n | 0]; const s = 'x'; if (t(l) && typeof s === 'number') return -1; return l.length; }"
    When the decided module is translated to C++ with "--profile cpp/cpp20"
    Then "f" of the decided C++ gives 2 for 1 and 2 for 0

  Scenario Outline: The pass can be switched off
    Given the decided module "class B { constructor() { this.b = []; } size() { return this.b ? this.b.length : 7; } } export function f(n) { return new B().size() + (n | 0); }"
    When the decided module is translated to C++ with "<option>"
    Then the decided C++ has a constant condition
    And "f" of the decided C++ gives 5 for 5 and -2 for -2

    Examples:
      | option              |
      | --opt none          |
      | --disable-opt O0005 |
