@EndToEnd @Layer.native
Feature: C++ writes an integer in a radix as the source does
  std::to_chars writes the digits of an integer in the radixes 2 to 36 with a minus sign. .NET writes
  the bits of the type in hexadecimal, and zeros up to a width. A fixed number of digits after the
  point rounds the exact value, a tie to the even digit.

  Scenario Outline: The digits of .NET
    Given the C# text 'x.ToString("x8") + " " + x.ToString("X") + " " + x.ToString("D3")'
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "fffffffb FFFFFFFB -005" for -5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A fixed number of digits after the point
    Given the C# text '(x / 8.0).ToString("F2")'
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "0.12" for 1
    And the program prints "-0.38" for -3
    And the program prints "0.00" for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The number of a text stays refused
    Given the C# text 'double.Parse("1.5").ToString("F2")'
    When it is translated to C++ for "cpp/cpp20"
    Then the translation is refused with "PLY1452"
