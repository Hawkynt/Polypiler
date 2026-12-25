@EndToEnd @Layer.go
Feature: Go backend: bounds that are known
  The length of a string is counted once in front of the loop that asks for it (#3335), and a minimum or
  maximum whose answer an interval or the test of the loop gives is its operand (#3334).

  Scenario: The start a loop has tested is not clamped again
    Given the JavaScript source "export function h(n) { const s = n > 0 ? '0aff' : '10'; const b = []; for (let i = 0; i < s.length; i += 2) b.push(parseInt(s.substr(i, 2), 16)); let t = 0; for (const x of b) t += x; return t | 0; }"
    When it is translated to Go
    Then the package contains "length := plyUTF16Len(s)"
    And the package does not contain "int64(plyUTF16Len(s))"
    And the package contains "plySubstring(s, int32(i), min(int32(2), length-int32(i)))"
    And "h" of 1 is 265 and of 0 is 16

  Scenario: A start nothing has tested is still clamped
    Given the JavaScript source "export function g(n) { const s = n > 5 ? 'abcdef' : 'abc'; return s.substr(n | 0, 2).length; }"
    When it is translated to Go
    Then the package contains "min("
    And "g" of 2 is 1 and of 9 is 0

  Scenario: The length of a string the loop writes is asked every time
    Given the JavaScript source "export function k(n) { let s = 'ab'; let c = 0; for (let i = 0; i < s.length; i++) { if (i < (n | 0)) s += 'x'; c++; } return c; }"
    When it is translated to Go
    Then the package does not contain "length :="
    And "k" of 0 is 2 and of 3 is 5
