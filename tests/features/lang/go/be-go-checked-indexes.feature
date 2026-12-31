@EndToEnd @Layer.go
Feature: Go backend: indexes Go checks itself
  An index is not checked to fit 32 bits where Go tests it at the element, before anything the program can see. What the
  package gives is what .NET gives, of the C# compiler's build of the same source; an index outside 32 bits traps as one
  outside the array.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that check indexes
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives, an overflow as the panic of the index

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: An index that is a sum of 64 bits is compared with the length as it is
    Given the JavaScript source "/** @param {Uint8Array} p */ export function f(p) { const out = new Array(p.length + 2); for (let i = 0; i < p.length; i++) { out[2 + i] = p[i]; } return out.length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "== int64(len(out))"
    And the package does not contain "plyConvInt64ToInt32"

  Scenario: An index in front of a call that writes is checked
    Given the JavaScript source "let c = 0; function next() { c = (c + 1) | 0; return c; } /** @param {Uint8Array} p */ export function f(p) { const out = new Array(p.length + 2); for (let i = 0; i < p.length; i++) { out[2 + i] = next(); } return out.length + c; }"
    When it is translated to Go for "go1.27"
    Then the package contains "plyConvInt64ToInt32("

  Scenario: A length is compared with a number, not a number with a length
    Given the JavaScript source "/** @param {Uint8Array} p */ export function f(p) { const out = new Array(p.length); out[0] = 4; out[1] = 2; return out.length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "if len(out) == 0 {"
    And the package does not contain "0 == len("
