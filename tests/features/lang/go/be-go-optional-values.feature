@EndToEnd @Layer.go
Feature: Go backend: values that may be missing
  A struct that may be missing is a pointer to one, an integer of any size the *big.Int it is, nil for none. A
  value tested before it is read is not tested again. The values are those of .NET, of the C# compiler's build
  of the same source, and of node.

  Scenario Outline: Structs that may be missing are pointers
    Given the C# functions on structs and numbers that may be missing
    When they are translated to Go for "<profile>"
    Then the package contains "At   *P"
    And the package contains "p = &P{X: n, Y: 1}"
    And the package contains "e.At != nil && e.At.X > 2"
    And the package does not contain "(*p)."
    And every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: The value of none is not read
    Given the C# source "public struct P { public int X; } public static class S { public static int F(int n) { P? p = n > 3 ? null : new P { X = n }; return p.Value.X; } }"
    When it is translated to Go for "go1.27"
    Then F of 3 is "3"
    And F of 4 panics with "missing value"

  Scenario: A value tested before is not tested again
    Given the C# source "public static class S { static int? Make(int n) => n > 0 ? n : null; public static int F(int n) { int? p = Make(n); if (p.HasValue) return p.Value; return -1; } }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "missing value"
    And F of 5 is "5"
    And F of 0 is "-1"

  Scenario: A value a call may have taken away is tested
    Given the C# source "public sealed class E { public int? A; } public static class S { static int Clear(E e) { e.A = null; return 1; } public static int F(int n) { var e = new E(); e.A = n; if (!e.A.HasValue) return 0; return Clear(e) + e.A.Value; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "missing value"
    And F of 5 panics with "missing value"

  Scenario: A BigInt that may be null
    Given the JavaScript source "function find(n) { if (n <= 0) return null; return BigInt(n) * 123456789012345678901n; } export function f(n) { const b = find(n); return b === null ? 'none' : (b + 1n).toString(); }"
    When it is translated to Go for "go1.27"
    Then the package contains "func find(n float64) *big.Int"
    And f of 0 is "none"
    And f of 3 is "370370367037037036704"

  Scenario: The last BigInt of a list is no pointer to a pointer
    Given the JavaScript source "export function f(n) { const l = []; for (let i = 0; i < n; i++) l.push(BigInt(i) << 70n); const v = l.pop(); return v === undefined ? 'none' : (v + 1n).toString(); }"
    When it is translated to Go for "go1.27"
    Then the package contains "l := []*big.Int{}"
    And the package does not contain "**big.Int"
    And f of 0 is "none"
    And f of 3 is "2361183241434822606849"
