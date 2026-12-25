@EndToEnd @Layer.go
Feature: Go backend: conditions the types decide
  A test whose answer the types give is not written, nor the code it switches off (#3113); a test that
  calls a function runs all the same.

  Scenario: A test of an array that always is one is not written
    Given the JavaScript source "class B { constructor() { this.b = []; } feed(n) { if (!this.b) this.b = []; this.b.push(n | 0); } size() { return this.b ? this.b.length : 0; } } export function f(n) { n = n | 0; const x = new B(); x.feed(n); x.feed(n); return x.size() + n; }"
    When it is translated to Go
    Then the package does not contain "if false"
    And the package does not contain "if true"
    And "f" of 5 is 7 and of -2 is 0

  Scenario: A test that calls a function is still run
    Given the JavaScript source "function t(l) { l.push(1); return l.length > 0; } export function g(n) { const l = [n | 0]; const s = 'x'; if (t(l) && typeof s === 'number') return -1; return l.length; }"
    When it is translated to Go
    Then "g" of 1 is 2 and of 0 is 2
