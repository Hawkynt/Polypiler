@EndToEnd @Layer.go
Feature: Go backend: steps of a value
  An assignment whose value is an operator on the place itself is a step, x op= y. What the package gives, traps
  included, is what .NET gives, of the C# compiler's build of the same source.

  Scenario Outline: Every call gives what .NET gives
    Given the C# methods that step values
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: What a step is written as
    Given the C# source "public static class S { public static byte[] F(byte[] b, int i) { <body> return b; } }"
    When they are translated to Go for "go1.27"
    Then the package contains "<text>"

    Examples:
      | body                            | text             |
      | b[0] = (byte)(b[0] ^ 80);       | b[0] ^= 80       |
      | b[i] = (byte)(b[i] ^ b[0] ^ 3); | b[i] ^= b[0] ^ 3 |
      | b[0] = (byte)(b[1] ^ 80);       | b[0] = b[1] ^ 80 |
