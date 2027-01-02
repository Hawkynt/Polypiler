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

  Scenario Outline: A block is passed to a function as a view
    Given the storing module "function mix(block) { let t = 7; for (let j = 0; j < block.length; j++) t = (t * 3 + block[j]) & 0xffff; return t; } function all(d) { let t = 0; for (let i = 0; i < d.length; i += 4) { const block = d.slice(i, i + 4); t = (t * 5 + mix(block)) & 0xffff; } return t; } export function f(n) { const d = []; for (let i = 0; i < 6; i++) d.push((n + i) & 255); return all(d); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "block = slice0_view("
    And the storing C++ has 0 "std::vector<std::uint8_t> slice0"
    And "f" of the storing C++ gives 3005 for 0 and 4025 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A block is copied where the function writes what it is taken from
    Given the storing module "function hit(block, d) { d[0] = 66; return block[0]; } export function f(n) { const d = []; for (let i = 0; i < 3; i++) d.push((n + i) & 255); const block = d.slice(0, 2); return hit(block, d) * 100 + d[0]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "block = slice0("
    And the storing C++ has 0 "slice0_view"
    And "f" of the storing C++ gives 66 for 0 and 566 for 5

  Scenario Outline: Slices that are joined are views
    Given the storing module "function turn(a, n) { return [...a.slice(n), ...a.slice(0, n)]; } export function f(n) { const d = []; for (let i = 0; i < 6; i++) d.push((n + i) & 255); const t = turn(d, 2); return t[0] * 100 + t[5]; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "ply_join<std::uint8_t>(slice0_view("
    And the storing C++ has 0 "std::vector<std::uint8_t> slice0"
    And "f" of the storing C++ gives 201 for 0 and 706 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A joined slice is a copy where the part behind it writes its elements
    Given the storing module "function change(a) { a[0] = 66; return [a[0], 1]; } function both(a) { return [...a.slice(0, 2), ...change(a)]; } export function f(n) { const d = []; for (let i = 0; i < 3; i++) d.push((n + i) & 255); const t = both(d); return t[0] * 100 + t[2]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 0 "slice0_view"
    And "f" of the storing C++ gives 66 for 0 and 566 for 5

  Scenario Outline: A slice of a list that is replaced behind the last read is a view
    Given the storing module "function last(d) { const t = d.slice(-2); const s = t[0] * 10 + t[1]; d = []; d.push(s); return d[0]; } export function f(n) { const d = []; for (let i = 0; i < 4; i++) d.push((n + i) & 255); return last(d); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "t = slice0_view("
    And "f" of the storing C++ gives 23 for 0 and 78 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A slice is a copy where a list that may be its source is written
    Given the storing module "function late(d, c) { const p = d.slice(0, 2); c[0] = 9; return p[0] * 10 + d[0]; } export function f(n) { const d = []; for (let i = 0; i < 3; i++) d.push((n + i) & 255); return late(d, d); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "p = slice0("
    And "f" of the storing C++ gives 9 for 0 and 59 for 5
