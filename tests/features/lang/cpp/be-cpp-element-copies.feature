@EndToEnd @Layer.native
Feature: C++ converts elements from where they are
  A copy that is made only to be converted is not made, and the conversion is the constructor of a range. A slice of a whole list is a copy.

  Scenario Outline: The bytes of a buffer become words with one copy
    Given the storing module "/** @param {uint8[]} b */ function sum(b) { const w = Uint32Array.from(b); let t = 0; for (let r = 0; r < 2; r++) for (let i = 0; i < w.length; i++) { w[i] = (w[i] << 7) ^ r; t = (t + w[i]) >>> 0; } return t; } export function f(n) { const b = []; for (let i = 0; i < 3; i++) b.push((n + i) & 255); return sum(b); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "std::vector<std::uint32_t>(b"
    And the storing C++ has 0 "copy0"
    And the storing C++ has 0 "std::vector<std::uint8_t>(b"
    And "f" of the storing C++ gives 49539 for 0 and 297219 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A copy that is read behind a write to the list stays one
    Given the storing module "/** @param {uint8[]} b */ function late(b) { const c = [...b]; b[0] = 9; const w = Uint32Array.from(c); return w[0] * 10 + b[0]; } export function f(n) { const b = []; b.push(n & 7); b.push(1); return late(b); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then "f" of the storing C++ gives 9 for 0 and 59 for 5

  Scenario Outline: A slice of a whole list is a copy of it
    Given the storing module "<source>"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ has 0 "slice0"
    And the storing C++ contains "<copy>"
    And "f" of the storing C++ gives <zero> for 0 and <five> for 5

    Examples:
      | profile   | zero | five | copy | source |
      | cpp/cpp17 | 5710 | 5715 | std::vector<std::uint8_t> c = std::vector<std::uint8_t>(a) | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } export function f(n) { const a = grown([1, 2], n); a.push(4); const c = a.slice(); c[0] = 7; c.push(n & 7); return c.length * 1000 + c[0] * 100 + a[0] * 10 + c[4]; } |
      | cpp/cpp20 | 5710 | 5715 | std::vector<std::uint8_t> c = std::vector<std::uint8_t>(a) | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } export function f(n) { const a = grown([1, 2], n); a.push(4); const c = a.slice(); c[0] = 7; c.push(n & 7); return c.length * 1000 + c[0] * 100 + a[0] * 10 + c[4]; } |
      | cpp/cpp23 | 5710 | 5715 | std::vector<std::uint8_t> c = std::vector<std::uint8_t>(a) | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } export function f(n) { const a = grown([1, 2], n); a.push(4); const c = a.slice(); c[0] = 7; c.push(n & 7); return c.length * 1000 + c[0] * 100 + a[0] * 10 + c[4]; } |
      | cpp/cpp20 | 9140 | 9145 | ply_join<std::uint8_t>(a, a, | function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } export function f(n) { const a = grown([1, 2], n); a.push(4); const o = a.concat(a.slice(0), [n & 7]); return o.length * 1000 + o[4] * 100 + o[7] * 10 + o[8]; } |

  Scenario: A slice that leaves an element out stays a slice
    Given the storing module "function grown(b, n) { const r = []; for (let i = 0; i < b.length; i++) r.push(b[i]); r.push(n & 255); return r; } export function f(n) { const a = grown([1, 9], n); a.push(4); const c = a.slice(1); return c.length * 1000 + c[1] * 100 + c[0] * 10; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "slice0(a, 1, 2147483647)"
    And "f" of the storing C++ gives 3090 for 0 and 3590 for 5
