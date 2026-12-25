@EndToEnd @Layer.go
Feature: Go backend: appends that follow each other
  Values pushed one after the other to a list nothing else can see yet are one append (#3107); a value
  that reads the list waits for the append before it.

  Scenario: Four values pushed to a new list are one append
    Given the JavaScript source "function bytes(w) { return [w & 255, (w >>> 8) & 255]; } export function f(n) { const l = []; for (let i = 0; i < 2; i++) { const b = bytes((n | 0) + i); l.push(b[0], b[1], b[0]); } return l.length * 1000 + l[4]; }"
    When it is translated to Go
    Then the package contains "append(*l, "
    And the package contains "[0], "
    And "f" of 255 is 6001 and of 0 is 6000

  Scenario: A value that reads the list waits for the append before it
    Given the JavaScript source "export function g(n) { const l = [n | 0]; l.push(7); l.push(l.length); return l[2] * 10 + l[1]; }"
    When it is translated to Go
    Then "g" of 5 is 27 and of 0 is 27
