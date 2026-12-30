@EndToEnd @Layer.native
Feature: C++ puts arrays together with one allocation
  A chain of joins asks for memory once and reads each part where it is, unless a later part may change an earlier one.

  Scenario Outline: The bytes of a block are put together with one allocation
    Given the storing module "function bytes(w) { return [w & 255, (w >>> 8) & 255]; } export function f(n) { const o = [...bytes(n), ...bytes(n + 258), ...bytes(n + 772)]; return o.length * 100000 + o[0] * 10000 + o[3] * 1000 + o[4] * 10 + o[5]; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "concat"
    And the storing C++ contains "ply_join<std::uint8_t>(bytes("
    And the storing C++ contains "std::array<std::uint8_t, 2> bytes("
    And "f" of the storing C++ gives 601043 for 0 and 651093 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A part that writes into another one leaves the order of the copies
    Given the storing module "function change(a) { a[0] = 9; return [a[1]]; } export function f(n) { const a = [n & 7, 2]; const o = [...a, ...[1], ...change(a)]; return o[0] * 1000 + o[2] * 100 + o[3] * 10 + a[0]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "concat0("
    And "f" of the storing C++ gives 129 for 0 and 5129 for 5
