@EndToEnd @Layer.go
Feature: Go backend: digits of a radix and fixed digits
  Go's strconv writes the digits of every radix and the exact value of a double with fixed digits. It rounds
  a tie to the even digit as .NET does, where ECMA-262's toFixed takes the larger magnitude. The values are
  node's, and .NET's, of the C# compiler's build of the source.

  Scenario Outline: Digits give what node gives
    Given the JavaScript functions that write digits
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Digits of every width give what .NET gives
    Given the C# functions that write digits
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: The shortest digits of .NET stay refused
    Given the C# source "public static class Texts { public static string F(double x) => x.ToString(System.Globalization.CultureInfo.InvariantCulture); }"
    When it is checked for Go
    Then it is refused with "PLY2151"
