@EndToEnd @Layer.native
Feature: C++ reads a number from a text as the source does
  Parse of .NET takes white space, a sign and group separators, and throws for a text of another form
  before it looks at the range of the type.

  Scenario Outline: A text of .NET
    Given the reading C# method "public static string Of(string s) => (int.Parse(s) + 1).ToString();"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "-41" for " -42 "
    And the program prints "invalid format" for "4x"
    And the program prints "integer overflow" for "2147483648"

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A malformed text of a floating-point number is refused by the program
    Given the reading C# method "public static string Of(string s) => double.Parse(s).ToString();"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "1000.5" for "1,000.5"
    And the program prints "invalid format" for "0x10"
