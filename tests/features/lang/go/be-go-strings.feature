@EndToEnd @Layer.go
Feature: Go backend: strings made of code units and regular-expression tests
  A Go string holds UTF-8: a substring is counted in UTF-16 code units and cut at a byte, half of a
  surrogate pair has no form, and Go's regexp matches code points, so a pattern of such halves
  tests a text that has each as a character of its own. Node gave the values.

  Scenario Outline: Substrings, repeats, code units, the order and patterns give what node gives
    Given the JavaScript functions that make strings and test patterns
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Texts tested to be ASCII are cut by bytes and give what node gives
    Given the JavaScript functions that cut texts they have tested
    When they are translated to Go for "<profile>"
    Then every call gives what node gives
    And the package contains "length := int32(len(hex))"
    And the package contains "hex[i:"

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A text no pattern has tested is cut by code units
    Given the C# source "public static class Texts { public static string F(string s, int i) => s.Substring(0, i); }"
    When it is translated to Go for "go1.27"
    Then the package contains "plySubstring(s, 0, i)"
    And the package does not contain "s[:i]"

  Scenario: A hexadecimal text is tested with one compiled pattern
    Given a function that tests its parameter with the pattern "^[0-9A-Fa-f]*$"
    When it is translated to Go for "go1.27"
    Then the package contains "var plyPattern = regexp.MustCompile("^[0-9A-Fa-f]*$")"
    And the package contains "return plyPattern.MatchString(s)"

  Scenario: A substring that cuts a surrogate pair panics
    Given the C# source "public static class Texts { public static string F(string s, int i) => s.Substring(0, i); }"
    When it is translated to Go for "go1.27"
    Then F of "a😀" at 1 and 3 gives "a" and "a😀"
    And F of "a😀" at 2 panics with "half of a surrogate pair"
    And F of "a😀" at 4 traps with an index out of range

  Scenario: Half of a surrogate pair is no string
    Given the C# source "public static class Texts { public static string F(string s, int i) => s[i].ToString(); }"
    When it is translated to Go for "go1.27"
    Then F of "a😀" at 1 panics with "half of a surrogate pair"
    And F of "a😀" at 2 panics with "half of a surrogate pair"

  Scenario Outline: Patterns that match halves of surrogate pairs give what node gives
    Given the JavaScript functions that test patterns of halves of surrogate pairs
    When they are translated to Go for "<profile>"
    Then every call gives what node gives
    And the package contains "MatchString(plySplitPairs(s))"

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A pattern that repeats a part too often is refused
    Given a function that tests its parameter with the pattern "a{1001}"
    When it is checked for Go
    Then it is refused with "PLY2151"
