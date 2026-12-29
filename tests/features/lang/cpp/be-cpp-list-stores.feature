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

  Scenario Outline: A list made with its elements needs no test below their number
    Given the storing module "function mix(w, k) { const r = new Array(4); for (let i = 0; i < 2; i++) { r[i * 2] = (w[i] ^ k) >>> 0; r[i * 2 + 1] = (w[i + 2] + k) >>> 0; } return r; } export function f(n) { let w = [n >>> 0, 2, 3, 4]; w = mix(w, 5); w = mix(w, 9); return w[0] + w[1] * 10 + w[2] * 100 + w[3] * 1000; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "push_back("
    And the storing C++ contains "std::array<std::uint32_t, 4> r{};"
    And "f" of the storing C++ gives 18272 for 0 and 18269 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index that may be the length keeps the test and the list on the heap
    Given the storing module "export function f(n) { const m = n | 0; const a = new Array(4); for (let i = 0; i < 4 + (m & 1); i++) a[i] = m + i; return a.length * 100 + a[3]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 1 "push_back("
    And the storing C++ has 0 "std::array"
    And "f" of the storing C++ gives 403 for 0 and 508 for 5

  Scenario: A list as long as the loop that fills it needs no test
    Given the storing module "function twice(x) { const r = new Array(x.length); for (let i = 0; i < x.length; i++) r[i] = x[i] * 2; return r; } export function f(n) { const x = []; for (let i = 0; i < n; i++) x.push(i + 1); const r = twice(x); let s = 0; for (const v of r) s += v; return s * 10 + r.length; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 1 "push_back("
    And the storing C++ contains "ply_at(r, i) = ply_at(x, i) * 2.0;"
    And "f" of the storing C++ gives 0 for 0 and 305 for 5

  Scenario: A list whose model got longer keeps the test
    Given the storing module "export function f(n) { const y = [1, 2]; const x = new Array(y.length); if (n > 0) y.push(3); for (let i = 0; i < y.length; i++) x[i] = y[i]; return x.length * 10 + x[0]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 2 "push_back("
    And "f" of the storing C++ gives 21 for 0 and 31 for 5
