@EndToEnd @Layer.native
Feature: C++ writes a function that is one operator as the operator
  JavaScript computes on 32 bits through functions such as Add32 and Xor32. C++ has the operators, and the
  translation writes them where the functions are called.

  Scenario Outline: Functions of one operator are operators
    Given the operating module "function Add32(a, b) { return (a + b) >>> 0; } function Xor32(a, b) { return (a ^ b) >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return Xor32(Add32(a, 5), a) | 0; }"
    When the operating module is translated to C++ with "--profile <profile>"
    Then the operating C++ does not contain "add32("
    And the operating C++ does not contain "xor32("
    And "f" of the operating C++ gives 5 for 0 and -5 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A function of several operators stays a function
    Given the operating module "function Mix(a, b) { return ((a ^ b) + a) >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return (Mix(a, 1) ^ Mix(3, a)) | 0; }"
    When the operating module is translated to C++ with "--profile cpp/cpp20"
    Then the operating C++ contains "mix("
    And "f" of the operating C++ gives 7 for 0 and 3 for 4

  Scenario: The operands keep their order
    Given the operating module "function Sub32(a, b) { return (a - b) >>> 0; } let k = 0; function next() { k = (k + 1) | 0; return k; } export function f(n) { k = n | 0; return Sub32(k, next()) | 0; }"
    When the operating module is translated to C++ with "--profile cpp/cpp20"
    Then the operating C++ does not contain "sub32("
    And "f" of the operating C++ gives -1 for 0 and -1 for 7

  Scenario: Without O0006 the functions are called
    Given the operating module "function Xor32(a, b) { return (a ^ b) >>> 0; } export function f(n) { return Xor32(n | 0, 5) | 0; }"
    When the operating module is translated to C++ with "--profile cpp/cpp20 --disable-opt O0006"
    Then the operating C++ contains "xor32("
    And "f" of the operating C++ gives 5 for 0 and 4 for 1
