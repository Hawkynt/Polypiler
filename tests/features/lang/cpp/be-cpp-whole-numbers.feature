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

  Scenario Outline: A sum converted by a function is a sum of integers
    Given the whole-number module "function ToUint32(value) { return value >>> 0; } export function f(n) { const a = (n | 0) >>> 0; const b = (a ^ 5) >>> 0; return ToUint32(a + b) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ contains "a + b"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives 5 for 0 and -7 for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A product a double rounds is still rounded
    Given the whole-number module "function ToUint32(value) { return value >>> 0; } export function f(n) { const a = (n | 0) >>> 0; return ToUint32(a * a) | 0; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "to_uint32(static_cast<double>("
    And "f" of the whole-number C++ gives 0 for -1 and 131073 for 65537

  Scenario Outline: An element that may be missing is a word where it is read as one
    Given the whole-number module "const K = [7, 0xFFFFFFFF]; function ToUint32(value) { return value >>> 0; } export function f(n) { const s = 9; return ToUint32(s + K[n | 0]) | 0; }"
    When the whole-number module is translated to C++ with "--profile <profile>"
    Then the whole-number C++ does not contain "quiet_NaN"
    And the whole-number C++ does not contain "double"
    And "f" of the whole-number C++ gives <first> for <n> and <second> for <m>

    Examples:
      | profile   | n | first | m  | second |
      | cpp/cpp17 | 0 | 16    | 1  | 8      |
      | cpp/cpp20 | 2 | 0     | -1 | 0      |
      | cpp/cpp23 | 1 | 8     | 2  | 0      |

  Scenario: An element that may be missing stays a NaN where the NaN is seen
    Given the whole-number module "const K = [7, 8]; export function f(n) { const x = K[n | 0] + 1; return x === x ? 1 : 2; }"
    When the whole-number module is translated to C++ with "--profile cpp/cpp20"
    Then the whole-number C++ contains "quiet_NaN"
    And "f" of the whole-number C++ gives 1 for 1 and 2 for 2
