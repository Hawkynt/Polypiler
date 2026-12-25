@EndToEnd @Layer.go
Feature: Go backend: writes inside a list
  A write to an element of a list that is known to be there is a plain assignment (#3102); any other
  write still appends at the length.

  Scenario: The quarter round of a cipher writes without a test
    Given the JavaScript source "function q(x, a, b) { x[a] = (x[a] + x[b]) >>> 0; x[b] = (x[b] ^ x[a]) >>> 0; } export function f(n) { const s = []; s.push((n | 0) >>> 0); s.push(7); q(s, 0, 1); q(s, 1, 0); return (s[0] ^ s[1]) >>> 0; }"
    When it is translated to Go
    Then the package does not contain "== int32(len("
    And "f" of 1 is 8 and of 9 is 16

  Scenario: A write at the length still appends
    Given the JavaScript source "export function g(n) { const s = []; for (let i = 0; i < 4; i++) s[i] = (n | 0) + i; return s.length * 100 + s[3]; }"
    When it is translated to Go
    Then the package contains "append("
    And "g" of 5 is 408 and of 0 is 403

  Scenario: A list shortened after the read is not known
    Given the JavaScript source "export function h(n) { const s = []; s.push(n | 0); const v = s[0]; s.pop(); s[0] = v + 1; return s.length * 100 + s[0]; }"
    When it is translated to Go
    Then the package contains "append("
    And "h" of 5 is 106 and of 0 is 101
