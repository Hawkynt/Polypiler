@EndToEnd @Layer.go
Feature: Go backend: counters of loops
  The part of O0030 that reads the conditions of loops (#3121): a JavaScript number a loop counts with is an
  integer in Go where the condition bounds it, whatever the step.

  Scenario: A counter that steps by two through a string is an integer
    Given the JavaScript source "export function f(n) { const s = '0a1b2c'; let t = n | 0; for (let i = 0; i < s.length; i += 2) t = (t * 31 + parseInt(s.substr(i, 2), 16)) | 0; return t; }"
    When it is translated to Go
    Then the package does not contain "float64(0.0)"
    And the package does not contain "plyFloatToInt32Sat(i"
    And "f" of 0 is 10491 and of 1 is 40282

  Scenario: A counter of fractions stays a float
    Given the JavaScript source "export function g(n) { let t = n | 0; for (let x = 0; x < 2; x += 0.5) t = (t + x * 2) | 0; return t; }"
    When it is translated to Go
    Then the package contains "float64(0.0)"
    And "g" of 0 is 6 and of 5 is 11

  Scenario: A counter that passes the largest int32 ends the loop
    Given the JavaScript source "export function h(n) { const m = n | 0; let t = 0; for (let i = m - 3; i <= m; i += 2) t = (t + (i & 7)) | 0; return t; }"
    When it is translated to Go
    Then the package contains "int64"
    And "h" of 2147483647 is 10 and of 0 is 12
