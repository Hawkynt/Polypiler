@EndToEnd @Layer.go
Feature: Go backend: the module initializer
  What a module runs once when it is loaded is Go's own func init, which runs after the variables of
  the package have their values and before anything else of it is called. No other declaration of the
  package takes that name. A variable of the package names its type where its value does not have it (#4036).

  Scenario: A table computed at the top level is computed when the package loads
    Given a module whose initializer fills a CRC-32 table in a loop
    When it is translated to Go
    Then the package contains "func init() {"
    And "At" of 1 is 1996959894 and of 255 is 755167117

  Scenario: Statements at the top level of a JavaScript file run in their order
    Given the JavaScript source "let count = 5; count = count * 3 + 1; /** @returns {number} */ export function get() { return count; }"
    When it is translated to Go
    Then the package contains "func init() {"
    And "get" of nothing is 16

  Scenario: A function named init is no initializer
    Given the C# source "public static class S { static int init(int a) { while (a > 9) a -= init(a - 1); return a; } public static int F(int a) => init(a); }"
    When it is translated to Go
    Then the package contains "func init2(a int32) int32 {"
    And the package does not contain "func init("
    And "F" of 3 is 3 and of 10 is 1

  Scenario: A table filled where it is declared is a variable of the package
    Given the JavaScript source "const T = new Array(4); T.fill(5); const U = T[1] + 1; /** @returns {number} */ export function get() { return T[3] * 10 + U; }"
    When it is translated to Go
    Then "get" of nothing is 56

  Scenario: An initializer Go has no form for is still refused
    Given a global that holds half of a surrogate pair
    When it is checked for Go
    Then it is refused with "PLY2151"

  Scenario: A variable of the package does not name the type its value has
    Given the JavaScript source "const table = [3, 1, 4, 1]; export function f(n) { return table[n & 3] | 0; }"
    When it is translated to Go
    Then the package contains "var table = []int32{"
    And "f" of 1 is 1 and of 2 is 4

  Scenario: A variable of the package that is a constant number keeps its type
    Given the JavaScript source "let count = 5; export function f(n) { const before = count; count = (count + (n | 0)) | 0; const r = count; count = before; return r; }"
    When it is translated to Go
    Then the package contains "var count int32 = 5"
    And "f" of 1 is 6 and of -7 is -2
