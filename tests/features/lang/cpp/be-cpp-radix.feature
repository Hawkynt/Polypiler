@EndToEnd @Layer.native
Feature: C++ writes an integer in a radix as the source does
  std::to_chars writes the digits of an integer in the radixes 2 to 36 with a minus sign. .NET writes
  the bits of the type in hexadecimal, and zeros up to a width.

  Scenario Outline: The digits of .NET
    Given the C# text 'x.ToString("x8") + " " + x.ToString("X") + " " + x.ToString("D3")'
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "fffffffb FFFFFFFB -005" for -5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A fixed number of digits after the point stays refused
    Given the C# text '((double)x).ToString("F2")'
    When it is translated to C++ for "cpp/cpp20"
    Then the translation is refused with "PLY1452"
