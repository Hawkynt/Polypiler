@EndToEnd @Layer.go
Feature: Go backend: searches, parts and code points of strings
  Go's strings package finds the same text in UTF-8, at a position counted in bytes; ECMA-262 and .NET each
  have a white space of their own. The values are node's, and .NET's, of the C# compiler's build of the source.

  Scenario Outline: Searches, parts, trims, paddings and code points give what node gives
    Given the JavaScript functions that search and take strings apart
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: The members of System.String give what .NET gives
    Given the C# functions that search and take strings apart
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Whether a string has a part is asked of Go's package
    Given the C# source "public static class Texts { public static bool F(string s, string t) => s.IndexOf(t, System.StringComparison.Ordinal) >= 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "return strings.Contains(s, t)"

  Scenario: Code units that are half of a surrogate pair make no string
    Given the C# source "public static class Texts { public static string F(string s, int n) { var a = s.ToCharArray(); return new string(a, 0, n); } }"
    When it is translated to Go for "go1.27"
    Then F of "a😀" at 1 and 3 gives "a" and "a😀"
    And F of "a😀" at 2 panics with "half of a surrogate pair"
    And F of "a😀" at 4 traps with an index out of range
