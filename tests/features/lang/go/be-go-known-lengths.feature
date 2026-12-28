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
    Then the package contains "t0[3] = "
    And the package does not contain "if len("

  Scenario: A list that may have grown is asked again
    Given the C# source "using System.Collections.Generic; public static class C { public static int F(int n) { var l = new List<int> { 1, 2, 3 }; for (var i = 0; i < n; ++i) l.Add(i); return l.Count > 5 ? l[5] : 0; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "> 5 {"
