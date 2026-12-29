@EndToEnd @Layer.go
Feature: Go backend: values stored where they are made
  A variable the source does not name, which holds a value, an index or a slice for the one store behind it, is not
  declared. What the package gives, traps included, is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that store values
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A step of an element is one
    Given the JavaScript source "export function f(x) { const w = [1, 2, 3, 4]; for (let i = 0; i < 9; i++) { w[i & 3] = (w[i & 3] + (x ^ i)) >>> 0; } return w[0]; }"
    When it is translated to Go for "go1.27"
    Then the package contains "w[i&3] += "
    And the package does not contain ":= w["

  Scenario: An element of the array of a field is stored into through the field
    Given the JavaScript source "export class K { constructor(a) { /** @type {Uint32Array} */ this.k = new Uint32Array(4); this.k[a & 3] = a ^ 5; } get(i) { return this.k[i & 3]; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "k.K[a&3] = "

  Scenario: A value that two places take keeps its name
    Given the JavaScript source "export function f(x) { const w = new Uint32Array(4); let z = x >>> 0; for (let i = 0; i < 9; i++) { z = w[i & 3] = (w[i & 3] + (z ^ 5)) >>> 0; } return w[0]; }"
    When it is translated to Go for "go1.27"
    Then the package contains " := w[i&3] + (z ^ 5)"

  Scenario: A value that is stored and read again keeps its name
    Given the JavaScript source "export function f(x) { const w = new Uint32Array(4); let s = 0; for (let i = 0; i < 4; i++) { const v = (x * i) >>> 0; w[i] = v; s = (s + v) >>> 0; } return s ^ w[3]; }"
    When it is translated to Go for "go1.27"
    Then the package contains "w[i] = v"

  Scenario Outline: A value read once by the next statement gives what .NET gives
    Given the C# methods that read values once
    When it is translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A copy with a name of the source has no other
    Given the JavaScript source "export function f(/** @type {Uint8Array} */ a) { let left = a.slice(); let right = a.slice(); for (let i = 0; i < 4; i++) { const temp = right.slice(); right[i] ^= left[i]; left = temp; } return left[0] ^ right[1]; }"
    When it is translated to Go for "go1.27"
    Then the package contains "temp := slices.Clone(right)"

  Scenario: A field a later call writes keeps its name
    Given the C# methods that read values once
    When it is translated to Go for "go1.27"
    Then the package contains " := h.N"
