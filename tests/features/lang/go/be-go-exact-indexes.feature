@EndToEnd @Layer.go
Feature: Go backend: indexes a test proves whole
  JavaScript reads undefined where an index is no whole number inside the array, so a test of the index stands in
  front of the read. Behind it Go's own conversion is exact, and in it a wrong one makes the test fail (#3152).

  Scenario: An index with a fraction is converted by Go behind its test
    Given the JavaScript source "export function g(n) { const a = [3, 1, 4, 1]; let t = n | 0; for (let x = 0; x < 5; x += 0.5) t = (t * 3 + (a[x] | 0)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "a[int32(x)]"
    And the package does not contain "plyFloatToInt32Sat("
    And "g" of 0 is 62235 and of 1 is 121284

  Scenario: A number that is no index reads nothing
    Given the JavaScript source "export function h(n) { const a = [3, 1, 4, 1]; const at = [NaN, -1, 0.5, -0.5, 4294967297, -4294967295, 1e300, -Infinity, 4, 3, 2]; let t = n | 0; for (let i = 0; i < at.length; i++) { const x = at[i]; t = (t * 3 + (a[x] | 0)) | 0; } return t; }"
    When it is translated to Go
    Then the package contains "a[int32(x)]"
    And "h" of 0 is 7 and of 1 is 177154

  Scenario: A number no test stands in front of is still clamped
    Given the JavaScript source "export function k(n) { const a = [3, 1, 4, 1]; const x = (n | 0) / 2; return a.slice(x).length; }"
    When it is translated to Go
    Then the package contains "plyFloatToInt32Sat("
    And "k" of 3 is 3 and of -9 is 4

  Scenario: A key repeated by its length is indexed by integers
    Given the JavaScript source "function mix(key, n) { let t = 0; for (let i = 0; i < 7; i++) { const k = key[(i + n) % key.length]; t = (t * 3 + k) | 0; } return t; } export function f(n) { const key = new Uint8Array(n & 3); for (let i = 0; i < key.length; i++) key[i] = i * 5 + 1; return mix(key, n & 7); }"
    When it is translated to Go
    Then the package contains "%int64(len(key))]"
    And the package does not contain "math.Mod"
    And "f" of 1 is 1093 and of 6 is 2458
    And "f" of 4 panics with "divide by zero"

  Scenario: A remainder by a length that may be 0 stays a double in a variable
    Given the JavaScript source "export function f(n) { const key = [3, 1, 4]; key.length = n & 3; let t = 0; for (let i = 0; i < 7; i++) { const j = (i + (n & 7)) % key.length; t += key[j]; } return t | 0; }"
    When it is translated to Go
    Then the package contains "math.Mod("
    And "f" of 1 is 21 and of 7 is 17

  Scenario: A divisor a test lets through is one of integers
    Given the JavaScript source "export function f(n) { const d = n & 3; if (d === 0) return -1; return ((n | 0) % d) | 0; }"
    When it is translated to Go
    Then the package does not contain "math.Mod"
    And "f" of 7 is 1 and of 8 is -1
    And "f" of -5 is -2 and of -2147483647 is 0

  Scenario: A number brought into a range is an integer
    Given the JavaScript source "function mod8(x) { return ((x % 8) + 8) % 8; } export function f(n) { const T = [7, 1, 4, 2, 9, 3, 8, 5]; return T[mod8((n | 0) + 5)]; }"
    When it is translated to Go
    Then the package contains "(x%8 + 8) % 8"
    And the package does not contain "plyFloatToInt32Checked"
    And "f" of -14 is 5 and of 3 is 7

  Scenario: The sum of two negative zeros keeps its sign
    Given the JavaScript source "export function f(n) { const z = (n | 0) % 5 + (n | 0) % 5; return 1 / z < 0 ? 1 : 0; }"
    When it is translated to Go
    Then "f" of -5 is 1 and of 5 is 0
