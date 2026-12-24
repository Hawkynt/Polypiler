@EndToEnd @Layer.go
Feature: Go backend: text and numbers
  A Go string holds UTF-8, whose bytes are neither the length nor the code units of a string of the IR,
  and Go's own text of a number and conversion of a double are not ECMA-262's. Node gave the values.

  Scenario Outline: Lengths, code units and number text give what node gives
    Given the JavaScript functions of text and numbers
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.21  |
      | go1.27  |

  Scenario: An empty string is told without counting it
    Given the C# source "public static class Texts { public static bool F(string s) => s.Length == 0; }"
    When it is translated to Go for "go1.27"
    Then the package contains "return s == """
    And the package does not contain "plyUTF16Len"

  Scenario: A code unit outside the string panics
    Given the C# source "public static class Texts { public static int F(string s, int i) => s[i]; }"
    When it is translated to Go for "go1.27"
    Then F of "a😀" gives 97, 55357 and 56832 at 0, 1 and 2
    And F of "a😀" traps with an index out of range at -1 and 3

  Scenario: A substring is still refused
    Given the C# source "public static class Texts { public static string F(string s) => s.Substring(1); }"
    When it is checked for Go
    Then it is refused with "PLY2151"
