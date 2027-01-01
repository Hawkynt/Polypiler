@EndToEnd @Layer.go
Feature: Go backend: numbers of text
  Go's strconv reads and writes the digits, .NET's and ECMA-262's grammars and .NET's layout stand in front of
  it. The values are .NET's, of the C# compiler's build of the source, and node's.

  Scenario Outline: Numbers read and written as .NET does
    Given the C# functions that read and write numbers
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: Numbers read by ECMA-262's grammars
    Given the JavaScript fixture "parse.js"
    When it is translated to Go for "go1.27"
    Then every call gives what node gives

  Scenario: The recorded numbers are written as .NET wrote them
    Given the C# functions that read and write numbers
    When they are translated to Go for "go1.27"
    Then every number of "tests/vectors/numtext/shortest.txt" gives the text .NET gave

  Scenario: An integer is read without a detour
    Given the C# source "public static class S { public static int F(string text) => int.Parse(text); }"
    When it is translated to Go for "go1.27"
    Then the package contains "return int32(plyParseInt(text, 32))"

  Scenario Outline: Numbers have the text Visual Basic gives them
    Given the functions that write numbers as Visual Basic does
    When they are translated to Go for "<profile>"
    Then every call gives what the interpreter gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A script writes numbers as Visual Basic does
    Given the VBScript source of "<expression>"
    When it is translated to Go for "go1.27"
    Then the script gives "<text>"

    Examples:
      | expression       | text                          |
      | 1 / 3            | 0.333333333333333             |
      | 10 ^ 20          | 1E+20                         |
      | -1 / 2           | -0.5                          |
      | CSng(1 / 3) & "" | 0.3333333                     |
      | 0.1 + 0.2        | 0.3                           |

  Scenario: A text of .NET needs no such helper
    Given the C# source "public static class S { public static string F(double x) => x.ToString(); }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "plyFormatVisualBasic"
