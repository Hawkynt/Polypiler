@EndToEnd @Layer.native
Feature: C++ puts arrays together with one allocation
  A chain of joins, of arrays or of lists, asks for memory once and reads each part where it is, unless a later part may change an earlier one.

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

  Scenario Outline: Lists are put together with one allocation
    Given the storing module "<source>"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "appendlist"
    And the storing C++ contains "<join>"
    And "f" of the storing C++ gives <zero> for 0 and <five> for 5

    Examples:
      | profile   | zero   | five   | join                                     | source |
      | cpp/cpp17 | 710601 | 715606 | ply_join<std::uint8_t>(a, b)             | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; }  export function f(n) { const a = grown([1, 2], n), b = grown([3], n + 1); b.push(5); a.push(6); const o = a.concat(b); return o.length * 100000 + o[0] * 10000 + o[2] * 1000 + o[3] * 100 + o[5]; } |
      | cpp/cpp20 | 710601 | 715606 | ply_join<std::uint8_t>(a, b)             | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; }  export function f(n) { const a = grown([1, 2], n), b = grown([3], n + 1); b.push(5); a.push(6); const o = a.concat(b); return o.length * 100000 + o[0] * 10000 + o[2] * 1000 + o[3] * 100 + o[5]; } |
      | cpp/cpp23 | 710601 | 715606 | ply_join<std::uint8_t>(a, b)             | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; }  export function f(n) { const a = grown([1, 2], n), b = grown([3], n + 1); b.push(5); a.push(6); const o = a.concat(b); return o.length * 100000 + o[0] * 10000 + o[2] * 1000 + o[3] * 100 + o[5]; } |
      | cpp/cpp20 | 8110   | 8115   | ply_join<std::uint8_t>(a, a, std::vector | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; }  export function f(n) { const a = grown([1], n); a.push(4); const o = a.concat(a, [9]); a[0] = 7; o.push(n & 7); return o.length * 1000 + o[0] * 100 + o[3] * 10 + o[7]; } |

  Scenario: A part that writes a variable of the module ends the join in front of it
    Given the storing module "let calls = 0; function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } function counted(n) { calls = n + 1; return grown([5], n); } export function f(n) { const b = grown([2], n); b.push(8); const o = b.concat(b, counted(n), b); return o.length * 1000 + o[1] * 100 + o[6] * 10 + calls; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "ply_join<std::uint8_t>(b, b)"
    And the storing C++ contains "appendlist0(held_1, counted(n))"
    And "f" of the storing C++ gives 11051 for 0 and 11556 for 5
