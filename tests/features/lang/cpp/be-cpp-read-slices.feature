@EndToEnd @Layer.native
Feature: C++ looks into a slice where its elements are
  A slice that is only read is a view of the list it is taken from. Where the list is written before the last use of the
  slice, the elements are copied.

  Scenario Outline: The blocks of a message are views of it
    Given the storing module "function fold(d) { let t = 0; for (let i = 0; i < d.length; i += 4) { const block = d.slice(i, i + 4); for (let j = 0; j < block.length; j++) t = (t * 3 + block[j]) & 0xffff; } return t; } export function f(n) { const d = []; for (let i = 0; i < 6; i++) d.push((n + i) & 255); return fold(d); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "block = slice0_view("
    And the storing C++ has 0 "std::vector<std::uint8_t> slice0"
    And "f" of the storing C++ gives 179 for 0 and 1999 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A slice of a list that is written behind it is a copy
    Given the storing module "function late(d) { const c = d.slice(0, 2); d[0] = 9; return c[0] * 10 + d[0]; } export function f(n) { const d = []; for (let i = 0; i < 3; i++) d.push((n + i) & 255); return late(d); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "c = slice0("
    And the storing C++ has 0 "slice0_view"
    And "f" of the storing C++ gives 9 for 0 and 59 for 5
