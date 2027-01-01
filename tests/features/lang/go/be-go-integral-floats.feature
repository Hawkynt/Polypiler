@EndToEnd @Layer.go
Feature: Go backend: whole-number arithmetic
  O0030 in Go (#3097, #3242, #3260, #3579, #4025, #4035): the arithmetic of JavaScript numbers that only ever hold whole numbers runs on
  integers; what shows the sign of a zero stays a float64.

  Scenario: An index of whole numbers is computed with integers
    Given the JavaScript source "const B = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3]; export function f(n) { let s = 0; for (let i = 0; i < 4; i++) s = (s * (n & 15) + B[i * 4 + 1]) | 0; return s; }"
    When it is translated to Go
    Then the package contains "[i*4+1]"
    And the package does not contain "plyFloatToInt32"
    And "f" of 0 is 7 and of 10 is 1937

  Scenario: A value whose negative zero is seen stays a float
    Given the JavaScript source "export function g(x) { const p = -(x | 0) % 17; return 1 / p < 0 ? 1 : 0; }"
    When it is translated to Go
    Then the package contains "math.Mod"
    And "g" of 17 is 1 and of 0 is 1

  Scenario: An index past the largest integer panics
    Given the JavaScript source "const B = [3, 1, 4]; export function h(n) { return B[(n | 0) + 1]; }"
    When it is translated to Go
    Then "h" of 0 is 1 and of 1 is 4
    And "h" of 2147483647 panics with "index out of range"

  Scenario: A sum converted by a function is a sum of integers
    Given the JavaScript source "function ToUint32(value) { return value >>> 0; } export function f(n) { const a = (n | 0) >>> 0; const b = (a ^ 5) >>> 0; return ToUint32(a + b) | 0; }"
    When it is translated to Go
    Then the package contains "int32(a) + int32(b)"
    And the package does not contain "float64("
    And "f" of 0 is 5 and of -1 is -7

  Scenario: A product a double rounds is still rounded
    Given the JavaScript source "function ToUint32(value) { return value >>> 0; } export function g(n) { const a = (n | 0) >>> 0; return ToUint32(a * a) | 0; }"
    When it is translated to Go
    Then the package contains "toUint32(float64("
    And "g" of -1 is 0 and of 65537 is 131073

  Scenario: A byte cut to a byte is that byte
    Given the JavaScript source "function cut(value) { const reduced = Math.trunc(value) % 256; return reduced < 0 ? reduced + 256 : reduced; } export function f(n) { const a = new Uint8Array(2); a[0] = n | 0; const b = new Uint8Array(2); b[1] = cut(a[0]); return b[1] | 0; }"
    When it is translated to Go
    Then the package does not contain "cut("
    And "f" of 255 is 255 and of -1 is 255

  Scenario: A number that may be outside is still cut
    Given the JavaScript source "function cut(value) { const reduced = Math.trunc(value) % 256; return reduced < 0 ? reduced + 256 : reduced; } export function g(n) { return cut(n | 0) | 0; }"
    When it is translated to Go
    Then the package contains "cut(n)"
    And "g" of -1 is 255 and of 256 is 0

  Scenario: An element that may be missing is a word where it is read as one
    Given the JavaScript source "function ToUint32(value) { return value >>> 0; } function add(k, s, i) { return ToUint32(s + k[i]); } export function f(n) { const k = new Uint32Array(2); k[0] = 4294967295; k[1] = 7; return add(k, 5, n | 0) | 0; }"
    When it is translated to Go
    Then the package does not contain "0xFFF8000000000000"
    And the package does not contain "float64("
    And "f" of 0 is 4 and of 1 is 12
    And "f" of 2 is 0 and of -1 is 0

  Scenario: Two elements that may be missing are one test
    Given the JavaScript source "function ToUint32(value) { return value >>> 0; } function add(k, i, j) { return ToUint32(k[i] + k[j]); } export function f(n) { const k = new Uint32Array(2); k[0] = 4294967295; k[1] = 7; return add(k, n | 0, (n | 0) + 1) | 0; }"
    When it is translated to Go
    Then the package does not contain "0xFFF8000000000000"
    And "f" of 0 is 6 and of 1 is 0

  Scenario: An element that may be missing stays a NaN where the NaN is seen
    Given the JavaScript source "function seen(k, i) { const v = k[i] + 1; return v === v ? 1 : 2; } export function f(n) { const k = new Uint32Array(2); return seen(k, n | 0); }"
    When it is translated to Go
    Then the package contains "0xFFF8000000000000"
    And "f" of 1 is 1 and of 2 is 2

  Scenario: The text of a whole number is that of an integer
    Given the JavaScript source "export function f(n) { const s = '#' + ((n | 0) + 1); return (s.length * 1000 + s.charCodeAt(s.length - 1)) | 0; }"
    When it is translated to Go
    Then the package contains "strconv.FormatInt(int64(n)+1, 10)"
    And the package does not contain "plyFormatEcma"
    And "f" of 9 is 3048 and of 2147483647 is 11056

  Scenario: The text of a number with a fraction is ECMA-262's
    Given the JavaScript source "export function g(n) { const s = '' + (n | 0) / 2; return s.length; }"
    When it is translated to Go
    Then the package contains "plyFormatEcma("
    And "g" of 4 is 1 and of 5 is 3

  Scenario: A remainder by a size that may be 0 is one of integers
    Given the JavaScript source "class Cipher { constructor(size) { this.size = size; this.data = []; } feed(n) { for (let i = 0; i < n; i++) this.data.push(i); } isWhole() { if (this.data.length % this.size !== 0) return false; return true; } } export function f(n) { const c = new Cipher(n | 0); c.feed(48); return c.isWhole() ? 1 : 0; }"
    When it is translated to Go
    Then the package contains ".Size == 0 || "
    And the package does not contain "math.Mod"
    And "f" of 16 is 1 and of 0 is 0

  Scenario: A remainder by a number with a fraction is that of an f64
    Given the JavaScript source "export function f(n) { const size = (n | 0) / 2; return 7 % size === 0 ? 1 : 0; }"
    When it is translated to Go
    Then the package contains "math.Mod("
    And "f" of 7 is 1 and of 0 is 0
