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
