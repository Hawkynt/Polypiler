@EndToEnd @Layer.native
Feature: C++ casts a number that fits its integer behind two comparisons
  The conversion of C++ cuts a fraction off itself and is undefined for a number that does not fit. Two
  comparisons tell the numbers that fit; the others throw or become the limit, as in .NET.

  Scenario Outline: A number that fits is cast behind two comparisons
    Given the C# class body "public static int F(int n) { try { return checked((byte)(n - 0.5)); } catch (System.OverflowException) { return -1; } }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "if (number >= lo && number < hi_excl)"
    And the C++ does not contain "std::trunc"
    And the program prints "0" for 0
    And the program prints "255" for 256

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A number that does not fit throws
    Given the C# class body "public static int F(int n) { try { return checked((byte)(n - 0.5)); } catch (System.OverflowException) { return -1; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "-1" for 257
