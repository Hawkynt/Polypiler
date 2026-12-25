@EndToEnd @Layer.native
Feature: C++ casts an integer only where its type changes
  Arithmetic modulo 2^32 and 2^64 is that of the unsigned types. A value of such a type needs no cast,
  a signed one is cast into it and the result back, so that an overflow stays defined.

  Scenario Outline: Unsigned arithmetic has no cast
    Given the C# function "static uint F(uint h, byte b) => (h ^ b) * 16777619u;"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "return ((h ^ static_cast<std::uint32_t>(b)) * 16777619u);"
    And the program prints "83888095" for 0 and 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Signed arithmetic still wraps around
    Given the C# function "static int F(int a, int b) => a + b;"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "return (a + b);"
    And the program prints "-2147483648" for 2147483647 and 1
