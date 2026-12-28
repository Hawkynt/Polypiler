@EndToEnd @Layer.go
Feature: Go backend: conditions the types decide
  A test whose answer the types give is not written, nor the code it switches off (#3113); a test that
  calls a function runs all the same. The length of null is 0 and answers the test for null (#3402). A slice just made is not copied again (#3114).
  A return nothing reaches is not written (#3493). The kind of a text that may be missing is a test for nil, and no test is asked twice (#4034).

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

  Scenario: A global whose first value is decided is still read and written
    Given a module whose global is 5 by a constant condition and whose "f" adds its argument to it, reads it and takes the argument off again
    When it is translated to Go
    Then the package does not contain "if true"
    And "f" of 1 is 6 and of -5 is 0

  Scenario: A condition that is no constant stays
    Given the JavaScript source "let size = 5; export function f(n) { size = (n | 0) > 0 ? 6 : 5; return size | 0; }"
    When it is translated to Go
    Then the package contains "> 0"
    And "f" of 1 is 6 and of 0 is 5

  Scenario: The length of an array answers the test for null
    Given the JavaScript source "function n(d) { if (d == null || d.length === 0) return -1; return d.length; } export function f(k) { return n((k | 0) > 2 ? new Uint8Array(k | 0) : (k | 0) === 0 ? null : new Uint8Array(0)); }"
    When it is translated to Go
    Then the package contains "if len(d) == 0 {"
    And the package does not contain "d == nil"
    And "f" of 3 is 3 and of 0 is -1

  Scenario: A length that does not answer it leaves the test for null
    Given the JavaScript source "function n(d) { if (d == null || d.length > 2) return -1; return d.length; } export function g(k) { return n((k | 0) === 0 ? null : new Uint8Array(k | 0)); }"
    When it is translated to Go
    Then the package contains "if d == nil || len(d) > 2 {"
    And "g" of 2 is 2 and of 0 is -1

  Scenario: A return behind a loop that never ends is not written
    Given the JavaScript source "export function f(n) { let k = n | 0; for (;;) { if (k > 9) return k; k = (k + 3) | 0; } return 0; }"
    When it is translated to Go
    Then the package does not contain "return 0"
    And "f" of 1 is 10 and of 20 is 20

  Scenario: A return behind a loop that a break leaves stays
    Given the JavaScript source "export function f(n) { let k = n | 0; for (;;) { if (k > 9) break; k = (k + 3) | 0; } return 7; }"
    When it is translated to Go
    Then the package contains "return 7"
    And "f" of 1 is 7 and of 20 is 7

  Scenario: The kind of a text that may be missing is the test for nil
    Given the JavaScript source "class Item { constructor(name) { this.name = name; } } export function f(k) { k = k | 0; const item = new Item(k === 0 ? null : k === 1 ? '' : 'AES'); if (!item.name || typeof item.name !== 'string') return -1; return item.name.length; }"
    When it is translated to Go
    Then the package does not contain "object"
    And the package does not contain "item.Name == nil"
    And "f" of 0 is -1 and of 2 is 3

  Scenario: What a call may have changed is asked again
    Given the JavaScript source "let state = 0; function next() { state = state + 1; return state; } export function f(n) { state = n | 0; return state === 0 && next() === 1 && state !== 0 ? 1 : 2; }"
    When it is translated to Go
    Then the package contains "state != 0"
    And "f" of 0 is 1 and of 3 is 2
