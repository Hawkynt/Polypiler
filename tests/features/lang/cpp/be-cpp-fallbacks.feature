@EndToEnd @Layer.native
Feature: C++ writes the fallback of a missing value without a lambda
  A constant fallback is given to value_or, any other one is a side of a choice.

  Scenario Outline: A field with a constant fallback
    Given the optional module "class A { constructor(size) { /** @type {number|undefined} */ this.size = size; } len() { return this.size ?? 4; } } export function f(n) { n = n | 0; return new A(n > 1 ? n : undefined).len(); }"
    When the optional module is translated to C++ with "--profile <profile>"
    Then the optional C++ contains 'this->size.value_or(4.0)'
    And the optional C++ does not contain '[&]'
    And "f" of the optional C++ gives 4 for 1 and 2 for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A fallback with an effect runs only where the value is missing
    Given the optional module "let c = 0; function next() { c = c + 1; return c; } class A { constructor(size) { /** @type {number|undefined} */ this.size = size; } len() { return this.size ?? next(); } } export function f(n) { n = n | 0; c = 0; const r = new A(n > 1 ? n : undefined).len(); return r * 10 + c; }"
    When the optional module is translated to C++ with "--profile cpp/cpp20"
    Then the optional C++ does not contain 'value_or'
    And "f" of the optional C++ gives 11 for 1 and 20 for 2

  Scenario Outline: A missing text in a text is a fallback
    Given the optional module "class A { constructor(name) { /** @type {string|null} */ this.name = name; } } /** @param {A} a */ function size(a) { return ('<' + a.name + '>').length; } export function f(n) { return size(new A(n > 2 ? 'abcdef' : null)); }"
    When the optional module is translated to C++ with "--profile <profile>"
    Then the optional C++ contains '->name.value_or("null")'
    And "f" of the optional C++ gives 6 for 1 and 8 for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |
