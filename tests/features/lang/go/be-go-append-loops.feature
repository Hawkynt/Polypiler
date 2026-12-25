@EndToEnd @Layer.go
Feature: Go backend: loops that append an array
  A loop that appends every element of an array or a list is Go's one append of all of them (#3103); a
  loop over a part of them stays, and one without passes never touches the list.

  Scenario: Feeding bytes to an object is one append
    Given the JavaScript source "class C { constructor() { this.b = []; } feed(d) { for (let i = 0; i < d.length; i++) this.b.push(d[i]); } } export function f(n) { const c = new C(); const d = [n | 0, 7]; c.feed(d); c.feed(d); return c.b.length * 100 + c.b[2]; }"
    When it is translated to Go
    Then the package contains "*c.B = append(*c.B, d...)"
    And "f" of 5 is 405 and of 0 is 400

  Scenario: A loop that starts behind the first element stays
    Given the JavaScript source "export function g(n) { const d = [n | 0, 7, 8]; const l = []; for (let i = 1; i < d.length; i++) l.push(d[i]); return l.length * 100 + l[0]; }"
    When it is translated to Go
    Then the package does not contain "...)"
    And "g" of 5 is 207 and of 0 is 207

  Scenario: No element leaves an absent list alone
    Given the JavaScript source "function add(l, d) { for (let i = 0; i < d.length; i++) l.push(d[i]); } export function h(n) { let l = null; const k = n | 0; if (k > 0) l = [1]; const d = []; for (let i = 0; i < k; i++) d.push(i); add(l, d); return d.length; }"
    When it is translated to Go
    Then the package contains "if len(*d) > 0 {"
    And "h" of 5 is 5 and of 0 is 0
