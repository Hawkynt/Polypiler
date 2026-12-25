@EndToEnd @Layer.go
Feature: Go backend: strings and arrays that may be null
  A place of a string that may be null is a pointer to a string, and a null array the nil slice, whose
  length is taken only behind a test. An array of strings with null in it holds pointers. The
  values are .NET's, of the C# compiler's build of the same source, and node's.

  Scenario Outline: Null arrays give what .NET gives
    Given the C# classes with arrays that may be null
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Null strings give what node gives
    Given the JavaScript classes with strings that may be null
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A tested array is measured without a check
    Given the C# source "public static class S { public static int F(byte[] d) { if (d == null || d.Length == 0) return -1; return d.Length; } }"
    When it is translated to Go for "go1.27"
    Then the package contains "if d == nil || int32(len(d)) == 0 {"
    And the package contains "return int32(len(d))"

  Scenario Outline: A table of strings with free places gives what node gives
    Given the JavaScript table of strings with free places
    When it is translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: An array of strings without null stays one
    Given the JavaScript source "export function f(n) { const a = new Array(3); a[n | 0] = 'x'; return a[0] + a[1].length; }"
    When it is translated to Go for "go1.27"
    Then the package contains "make([]string, 3)"
    And the package does not contain "*string"

  Scenario: A string that may be null as an element of a list is refused
    Given a function that puts a string it has tested for null into a list
    When it is checked for Go
    Then it is refused with "PLY2151"

  Scenario Outline: The computed message of an exception is the text of the panic
    Given the JavaScript source "/** @param {string} s */ export function f(s) { if (s.length > 1) throw new Error('no ' + s); return s.length; }"
    When it is translated to Go for "<profile>"
    Then f of "ab" fails with "no ab"
    And f of "a" gives 1

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
