@EndToEnd @Layer.native
Feature: C++ divides by a constant with its operator
  A constant that is neither zero nor minus one divides without a trap, so the operator of C++ says it all.
  Any other divisor keeps the test for zero and for the smallest number by minus one.

  Scenario Outline: A quotient and a remainder by a constant
    Given the C# class body "public static int F(int i) { var x = (uint)(i * 77); return (int)(x / 10u * 100u + x % 10u) + (i - 9) % 4 * 10000 + (i - 9) / 2 * 1000000; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "x % 10u"
    And the C++ contains "x / 10u"
    And the C++ does not contain "ply_rem"
    And the C++ does not contain "ply_div"
    And the program prints "-3028496" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A divisor that is a variable keeps its test
    Given the C# class body "public static int F(int i) { return 100 % i; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_rem<std::int32_t>(100, i)"
    And the program prints "2" for 7
