@EndToEnd @Layer.go
Feature: Go backend: conditions the types decide
  A test whose answer the types give is not written, nor the code it switches off (#3113); a test that
  calls a function runs all the same. A slice just made is not copied again (#3114).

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

  Scenario: The copy of a spread array is made once
    Given the JavaScript source "function h(a) { const c = [...a]; c.push(9); return c.length * 10 + a[0]; } export function f(n) { return h(new Uint8Array([n & 255, 2])); }"
    When it is translated to Go
    Then the package does not contain "slices.Clone(append("
    And "f" of 1 is 31 and of 257 is 31

  Scenario: A copy of an array that has a name stays a copy
    Given the JavaScript source "function h(a) { const c = a.slice(); c[0] = 9; return c[0] * 10 + a[0]; } export function f(n) { return h(new Uint8Array([n & 255, 2])); }"
    When it is translated to Go
    Then "f" of 1 is 91 and of 3 is 93
