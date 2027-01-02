@EndToEnd @Layer.native
Feature: C++ constructs a new array with the value it is filled with
  JavaScript makes an array and fills it in one expression. In C++ that is one constructor, and none for the zero a new array holds.

  Scenario Outline: A new array that is filled is made with its value
    Given the storing module "export function f(n) { const z = new Array(4).fill(0); z[n & 3] = 5; const s = new Uint8Array((n & 7) + 1).fill(7); s[0] = 1; return z[1] * 100 + s[n & 7] * 10 + s.length; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "fill0"
    And the storing C++ has 0 "std::fill("
    And the storing C++ contains "std::array<std::int32_t, 4> z{};"
    And "f" of the storing C++ gives 11 for 0 and 576 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A small array of one value stays in the frame
    Given the storing module "function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s = (s * 3 + a[i]) | 0; return s; } export function f(n) { const a = new Array(8).fill(-1); a[n & 7] = 5; return a[0] * 10 + a[7] + sum(new Array(6).fill(2)); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "a.fill(-1);"
    And the storing C++ contains "sum(ply_filled_frame<std::array<std::int32_t, 6>>(2))"
    And "f" of the storing C++ gives 777 for 0 and 717 for 5

  Scenario: An array that is filled again is filled
    Given the storing module "export function f(n) { const s = new Uint8Array(4).fill(7); s[n & 3] = 1; let t = s[0]; s.fill(2); return t * 10 + s[0]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "std::fill("
    And "f" of the storing C++ gives 12 for 0 and 72 for 5

  Scenario Outline: A loop that writes one value to every element of a new array is none
    Given the storing module "function make(length, v) { const r = new Array(length); for (let i = 0; i < length; i++) r[i] = v; return r; } export function f(n) { const z = make(n & 7, 0), s = make(8, 0); s[n & 7] = 5; return z.length * 100 + s[0] * 10 + s[7]; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "for ("
    And "f" of the storing C++ gives 50 for 0 and 705 for 7

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A loop that writes every second element stays
    Given the storing module "export function f(n) { const r = new Array(8); for (let i = 0; i < 8; i++) r[i] = 0; for (let i = 0; i < 8; i += 2) r[i] = 3; return r[n & 7] * 10 + r[(n + 1) & 7]; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 1 "for ("
    And "f" of the storing C++ gives 30 for 0 and 3 for 5
