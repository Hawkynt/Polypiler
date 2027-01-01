@EndToEnd @Layer.go
Feature: Go backend: lengths of arrays that are known
  A test of a length whose answer is known is not written. What the package gives, traps included, is what .NET gives,
  of the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that ask for lengths
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A store into an array of a known length is not tested
    Given the JavaScript source "export function f(n) { const a = new Uint8Array(16); for (let i = 0; i < 16; i++) a[i] = i * n; return a[3]; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "len(a)"

  Scenario: The parameter of an exported function may have any length
    Given the JavaScript source "/** @param {Uint8Array} a */ export function g(a) { a[5] = 1; }"
    When it is translated to Go for "go1.27"
    Then the package contains "if len(a) > 5 {"

  Scenario Outline: Every call gives what .NET gives for fields, lists and null
    Given the C# methods that ask for lengths in fields
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A constructor fills the table it has made without a test
    Given the JavaScript source "export class K { constructor(a) { /** @type {Uint32Array} */ this.k = new Uint32Array(4); this.k[3] = a; } get() { return this.k[3]; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "k.K[3] = "
    And the package does not contain "if len("

  Scenario: A list that may have grown is asked again
    Given the C# source "using System.Collections.Generic; public static class C { public static int F(int n) { var l = new List<int> { 1, 2, 3 }; for (var i = 0; i < n; ++i) l.Add(i); return l.Count > 5 ? l[5] : 0; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "> 5 {"

  Scenario Outline: A list that never grows is stored into without a test
    Given the JavaScript source "export function f(n) { const w = new Array(4); for (let i = 0; i < 4; i++) w[i] = (n | 0) * i; w[(n | 0) & 3] = 7; return (w[0] + w[1] * 10 + w[2] * 100 + w[3] * 1000) | 0; }"
    When it is translated to Go for "<profile>"
    Then the package does not contain "append("
    And the package does not contain "len("
    And "f" of 1 is 3270 and of 4 is 12847

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A list filled from its start is appended to
    Given the JavaScript source "export function g(n) { const w = []; for (let i = 0; i < 4; i++) w[i] = (n | 0) * i; return (w[0] + w[3]) | 0; }"
    When it is translated to Go for "<profile>"
    Then the package contains "= append("
    And the package does not contain "len("
    And "g" of 1 is 3 and of 4 is 12

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A list stored into at an index nobody knows keeps its test
    Given the JavaScript source "export function h(n) { const w = new Array(4); w[0] = 1; w[1] = 2; w[2] = 3; w[3] = 4; w[n | 0] = 9; return (w.length * 10 + w[3]) | 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "= append("
    And "h" of 1 is 44 and of 4 is 54

  Scenario Outline: A list as long as a variable says is stored into without a test
    Given the JavaScript source "export function m(n) { const k = n | 0, w = new Array(k); for (let i = 0; i < k; i++) w[i] = i * 3; w.push(k); return (w.length * 100 + w[0]) | 0; }"
    When it is translated to Go for "<profile>"
    Then the package does not contain "== int32(len("
    And "m" of 1 is 200 and of 4 is 500

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A list that may have grown keeps its first elements
    Given the JavaScript source "export function p(n) { const w = new Array(4); w[0] = 1; w[1] = 2; w[2] = 3; w[3] = 4; w[(n | 0) & 7] = 9; w[3] = 5; return (w.length * 10 + w[3]) | 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "= append("
    And the package does not contain "len(w) == 3"
    And "p" of 1 is 45 and of 4 is 55

  Scenario: A list that may have lost elements is asked again
    Given the JavaScript source "export function q(n) { const w = new Array(4); w[0] = 1; w[1] = 2; w[2] = 3; w[3] = 4; if ((n | 0) > 2) w.pop(); w[3] = 5; return (w.length * 10 + w[3]) | 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "len(w) == 3"
    And "q" of 1 is 45 and of 4 is 45
