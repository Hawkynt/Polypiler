@EndToEnd @Layer.native
Feature: C++ converts elements from where they are
  A copy that is made only to be converted is not made, and the conversion is the constructor of a range. A slice of a whole list is a copy.
  A loop that only copies or converts the elements of a variable is a copy or that constructor.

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
    Then the storing C++ contains "c = slice0_view("
    And "f" of the storing C++ gives 3090 for 0 and 3590 for 5

  Scenario Outline: The words of a typed array that is read again are the constructor of a range
    Given the storing module "/** @param {Uint8Array} b */ function sum(b) { const w = new Uint32Array(b); let t = b.length; for (let r = 0; r < 2; r++) for (let i = 0; i < w.length; i++) { w[i] = (w[i] << 7) ^ r; t = (t + w[i]) >>> 0; } return t; } export function f(n) { const b = new Uint8Array(3); for (let i = 0; i < 3; i++) b[i] = (n + i) & 255; return sum(b) + b.length; }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "std::vector<std::uint32_t>(b.begin(), b.end())"
    And "f" of the storing C++ gives 49545 for 0 and 297225 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A loop that leaves the first element out stays a loop
    Given the storing module "/** @param {uint8[]} b */ function sum(b) { const w = new Uint32Array(b.length); for (let i = 1; i < b.length; i++) w[i] = b[i]; let t = b.length; for (let i = 0; i < w.length; i++) { w[i] = w[i] << 7; t = (t + w[i]) >>> 0; } return t; } export function f(n) { const b = []; for (let i = 0; i < 3; i++) b.push((n + i) & 255); return sum(b) + b.length; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ has 0 "b.end())"
    And "f" of the storing C++ gives 390 for 0 and 1670 for 5

  Scenario Outline: A text of bytes is made from where the bytes are
    Given the storing module "/** @param {uint8[]} b */ function text(b) { return String.fromCharCode(...b); } export function f(n) { const b = []; for (let i = 0; i < 3; i++) b.push((n * 50 + i) & 255); const t = text(b); return t.length * 1000 + t.charCodeAt(2); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "string(a.begin(), a.end())"
    And the storing C++ has 0 "ply_str_of_units"
    And "f" of the storing C++ gives 3002 for 0 and 3252 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A text of numbers that are no integers is made of its units
    Given the storing module "/** @param {number[]} b */ function text(b) { return String.fromCharCode(...b); } export function f(n) { const b = []; for (let i = 0; i < 3; i++) b.push(n + i + 0.5); const t = text(b); return t.length * 1000 + t.charCodeAt(2); }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then the storing C++ contains "string(u.begin(), u.end())"
    And the storing C++ has 0 "a.end())"
    And "f" of the storing C++ gives 3002 for 0 and 3007 for 5

  Scenario Outline: A field that is tested and read in one condition is not copied
    Given the storing module "class A { constructor(name) { /** @type {string|null} */ this.name = name; } } /** @param {A} a */ function size(a) { if (!a.name) return -1; return a.name.length; } export function f(n) { return size(new A(n > 2 ? 'abc' : n > 1 ? '' : null)); }"
    When the storing module is translated to C++ with "<profile>" and compiled with g++
    Then the storing C++ contains "->name.has_value() && !a->name->empty()"
    And the storing C++ has 0 "t0 = "
    And "f" of the storing C++ gives -1 for 0 and 3 for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A field a call writes in front of its second read is read again
    Given the storing module "class A { constructor(size) { /** @type {number|null} */ this.size = size; } } let calls = 0; /** @param {A} a */ function drop(a) { a.size = null; calls++; return 0; } /** @param {A} a */ function read(a) { return (a.size ?? drop(a)) + (a.size ?? 7); } export function f(n) { calls = 0; return read(new A(n > 2 ? n : null)) * 10 + calls; }"
    When the storing module is translated to C++ with "cpp/cpp20" and compiled with g++
    Then "f" of the storing C++ gives 71 for 0 and 100 for 5
