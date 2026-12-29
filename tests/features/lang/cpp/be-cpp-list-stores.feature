@EndToEnd @Layer.native
Feature: C++ writes an element that is there without a test for an append
  JavaScript appends where the index is the length. Where the element was read or written in front, the write is
  an assignment; where the list may have got shorter, the test stays.

  Scenario Outline: The step of a cipher is one assignment
    Given the storing module "function turn(x, a, b) { x[a] = (x[a] + x[b]) | 0; x[b] = (x[b] ^ x[a]) | 0; } export function f(n) { const x = []; for (let i = 0; i < 4; i++) x.push((i * n) | 0); turn(x, 0, 3); turn(x, 1, 2); return x[0] * 100 + x[1] * 10 + x[2] + x[3]; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 1 "push_back("
    And the storing C++ contains "ply_at(x, a) += "
    And "f" of the storing C++ gives 0 for 0 and 1655 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list that may have got shorter keeps the test
    Given the storing module "export function f(n) { const x = []; for (let i = 0; i < 3; i++) x.push(i + 1); const s = x[2]; if (n > 0) x.pop(); x[2] = 7; return x.length * 10 + x[2] + s; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 2 "push_back("
    And "f" of the storing C++ gives 40 for 0 and 40 for 1

  Scenario: The first write may append, the second one does not
    Given the storing module "export function f(n) { const x = [1, 2]; x.push(3); const i = n | 0; x[i] = 7; x[i] = 9; return x.length * 10 + x[i]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 2 "push_back("
    And "f" of the storing C++ gives 39 for 1 and 49 for 3
