@EndToEnd @Layer.native
Feature: C++ writes integers that cannot overflow with plain operators
  Where the ranges of the variables show that a sum, a product, a conversion or a shift count fits, C++ has the operator alone (#3612).

  Scenario Outline: An index made of a counter
    Given the ranged class with "static int F(int n) { var t = new int[16]; for (int i = 0; i < 4; ++i) { int b = i * 4; t[b + 1] = n + i; } return t[13]; }"
    When the ranged class is translated to C++ for "<profile>" and compiled with g++
    Then the ranged C++ contains "std::int32_t b = i * 4;"
    And the ranged C++ contains "ply_at(t, b + 1)"
    And the ranged program prints "10" for 7

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A shift count below the width has no mask
    Given the ranged class with "static int F(int n) { uint t = 0; for (int i = 0; i < 4; ++i) t ^= (uint)n >> (i * 8); return (int)t; }"
    When the ranged class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the ranged C++ contains ">> (i * 8)"
    And the ranged program prints "19031808" for 19088743

  Scenario: A sum that may overflow wraps around
    Given the ranged class with "static int F(int n) { return n + 1; }"
    When the ranged class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the ranged C++ contains "static_cast<std::uint32_t>(n) + 1u"
    And the ranged program prints "-2147483648" for 2147483647
