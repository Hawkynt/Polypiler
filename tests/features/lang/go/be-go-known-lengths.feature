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
