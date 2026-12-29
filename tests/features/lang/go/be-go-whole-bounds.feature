@EndToEnd @Layer.go
Feature: Go backend: whole numbers below bounds, through lengths and behind checks
  The parts of O0030 that find more counters and lengths to be integers: a minimum, a choice and a rounded quotient of
  whole numbers (#3910), a counter below a bound that is a fraction or only given in part (#3909), and one that only the
  check of a conversion bounds (#3908), or nothing but the time its steps take (#3919), and counters
  that are integers from the start (#4367). The numbers are those Node.js gives.

  Scenario: A loop up to the smaller of two lengths counts with integers
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a) { let t = 0; for (let i = 0; i < Math.min(16, a.length); i++) t = (t * 31 + a[i]) | 0; return t; } export function f(n) { return g(new Uint8Array(n | 0).fill(7)); }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "min("
    And "f" of 17 is -1402214656 and of 3 is 6951

  Scenario: A length a choice gives and half of it are integers
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a) { const m = a.length > 8 ? 8 : a.length; const h = Math.floor(m / 2); let t = 0; for (let i = 0; i < h; i++) t = (t * 31 + a[i] + a[m - 1 - i]) | 0; return t; } export function f(n) { return g(new Uint8Array(n | 0).fill(5)); }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "h := m / 2"
    And "f" of 12 is 307840 and of 5 is 320

  Scenario: Half of a number that may be negative is a shift, which rounds down
    Given the JavaScript source "export function f(n) { const m = (n | 0) - 3; const h = Math.floor(m / 2); let t = 0; for (let i = h; i < 4; i++) t = (t * 31 + i) | 0; return t; }"
    When it is translated to Go
    Then the package contains ">> 1"
    And the package does not contain "math.Floor"
    And "f" of 0 is -58180797 and of 8 is 65

  Scenario: A third of a number that may be negative stays a float
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a) { const h = Math.floor((a.length - 3) / 3); return h < 0 ? h : a[h]; } export function f(n) { return g(new Uint8Array([4, 5, 6, 7, 8, 9]).slice(0, n | 0)); }"
    When it is translated to Go
    Then the package contains "math.Floor("
    And "f" of 6 is 5 and of 2 is -1

  Scenario: A loop up to a quarter of a length counts with integers
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a) { let t = 0; for (let i = 0; i < a.length / 4; i++) t = (t * 31 + a[i * 4]) | 0; return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8, 9]).slice(0, n | 0)); }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "int64(i)*4 < int64(len(a))"
    And "f" of 9 is 1125 and of 8 is 36

  Scenario: A counter that steps by a half stays a float
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a) { let t = 0; for (let x = 0; x < a.length / 4; x += 0.5) t = (t * 31 + a[x * 2]) | 0; return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8, 9]).slice(0, n | 0)); }"
    When it is translated to Go
    Then the package contains "x += 0.5"
    And "f" of 8 is 31810 and of 5 is 1026

  Scenario: A loop up to a number that is only given counts with integers
    Given the JavaScript source "/** @param {number[]} a @param {number} count */ export function g(a, count) { let t = 0; for (let i = 0; i < count; i++) { a[i] = i & 3; t = (t * 31 + a[i]) | 0; } return t; } export function f(n) { return g([1, 2, 3, 4, 5, 6, 7, 8], (n | 0) / 2); }"
    When it is translated to Go
    Then the package contains "i := int64(0)"
    And the package does not contain "plyFloatToInt32Checked("
    And "f" of 16 is 947533572 and of 5 is 33

  Scenario: A counter by 16 that only some passes check stays a float
    Given the JavaScript source "/** @param {uint8[]} a @param {number} count */ export function g(a, count) { const r = new Uint8Array(40); for (let i = 0; i < count; i += 16) if (a[0] === 1) r[i] = 9; let t = 0; for (const x of r) t = (t * 31 + x) | 0; return t; } export function f(n) { return g(new Uint8Array([n | 0, 2, 3]), 36.5); }"
    When it is translated to Go
    Then the package contains "i := float64(0.0)"
    And "f" of 1 is -1828318843 and of 2 is 0

  Scenario: A saturated whole number is clamped as an integer
    Given the JavaScript source "/** @param {uint8[]} a */ function g(a, k) { let t = 0; for (let i = 0; i < k; i++) t += a.slice(i * 65536, i * 65536 + 3).length; return t; } export function f(n) { return g(new Uint8Array(65538), n | 0); }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Sat("
    And "f" of 1 is 3 and of 3 is 5

  Scenario: The position of a loop the data ends is an integer
    Given the JavaScript source "/** @param {uint8[]} data @returns {uint8[]} */ export function unpack(data) { const out = []; let pos = 0; while (true) { const run = data[pos++]; if (run === 0) break; const value = data[pos++]; for (let i = 0; i < run; i++) out.push(value); } return out; } export function f(n) { let t = 0; for (const x of unpack(new Uint8Array([2, 7, n | 0, 9, 1, 4, 0]))) t = (t * 31 + x) | 0; return t; }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Checked("
    And the package contains "pos int64"
    And "f" of 3 is 207145755 and of 1 is 215547

  Scenario: A position that steps by a number only given stays a float
    Given the JavaScript source "/** @param {uint8[]} data @param {number} k */ export function g(data, k) { let t = 0; let pos = 0; while (data[pos] !== 0) { t = (t * 31 + data[pos]) | 0; pos += k; } return t; } export function f(n) { return g(new Uint8Array([5, 6, 7, 8, 9, 0, 0]), (n | 0) / 2); }"
    When it is translated to Go
    Then the package contains "pos := float64(0.0)"
    And "f" of 2 is 4803335 and of 4 is 5031

  Scenario: A counter that is an integer from the start is as good as one that is a number
    Given the JavaScript source "/** @param {uint8[]} a @param {int32} k */ function g(a, k) { let t = 0; for (let i = 0; i < k; i++) t += a.slice(i * 65536, i * 65536 + 3).length; return t; } export function f(n) { return g(new Uint8Array(65538), n | 0); }"
    When it is translated to Go
    Then the package does not contain "math.Trunc("
    And the package does not contain "plyFloatToInt32Sat("
    And the package contains "int64(i)*65536"
    And "f" of 1 is 3 and of 3 is 5

  Scenario: An integer counter from below zero keeps the test for it
    Given the JavaScript source "/** @param {uint8[]} a @param {int32} k */ function g(a, k) { let t = 0; for (let i = -1; i < k; i++) t = (t * 31 + a.slice(i * 2, i * 2 + 3).length) | 0; return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 5]), n | 0); }"
    When it is translated to Go
    Then the package does not contain "plyFloatToInt32Sat("
    And "f" of 2 is 96 and of 3 is 2977

  Scenario: Rows and columns counted with integers are an index of integers
    Given the JavaScript source "/** @param {uint8[]} a @param {int32} k */ function g(a, k) { let t = 0; for (let r = 0; r < 4; r++) for (let c = 0; c < k; c++) if (c < 3) t = (t * 31 + a[(r * 3 + c) % 12]) | 0; return t; } export function f(n) { return g(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), n | 0); }"
    When it is translated to Go
    Then the package contains "(r*3 + c) % 12"
    And "f" of 2 is -657798844 and of 3 is -1332001594
