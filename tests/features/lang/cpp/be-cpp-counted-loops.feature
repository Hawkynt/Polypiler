@EndToEnd @Layer.native
Feature: C++ writes a counted loop as a for loop
  A loop with a counter has it in its clause. The counter is stepped by the operator of C++ where the
  condition shows that it cannot overflow, and modulo 2^32 or 2^64 where it does not.

  Scenario Outline: A counter below its bound is stepped by the operator
    Given the looping C# function "static int F(int a, int b) { int s = 0; for (int i = 0; i < a; ++i) s += i * b; return s; }"
    When the loops are translated to C++ for "<profile>" and compiled with g++
    Then the looping C++ contains "for (std::int32_t i = 0; i < a; ++i) {"
    And the looping C++ does not contain "while"
    And the looping program prints "30" for 5 and 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A counter that may reach the end of its type wraps around
    Given the looping C# function "static int F(int a, int b) { int n = 0; for (int i = a; i >= b; ++i) ++n; return n; }"
    When the loops are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the looping C++ contains "ply_pre_inc(i)"
    And the looping C++ does not contain "++i"
    And the looping program prints "3" for 2147483645 and 0

  Scenario: A counter that is read after its loop is declared in front of it
    Given the looping C# function "static int F(int a, int b) { int i = 0; while (i * i < a) { b += i; ++i; } return i + b; }"
    When the loops are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the looping C++ does not contain "for (std::int32_t i"
    And the looping program prints "14" for 10 and 4
