@EndToEnd @Layer.native
Feature: C++ steps a variable where its value is used
  A step whose value is used is the operator of C++ where that cannot overflow, and a call that computes
  modulo 2^32 or 2^64 for a signed integer of that width; neither is a lambda.

  Scenario Outline: A step of an unsigned variable is the operator
    Given the stepping C# function "static uint F(uint a, uint b) { uint x = a; uint old = x++ * 10u; return old + x * b; }"
    When the steps are translated to C++ for "<profile>" and compiled with g++
    Then the stepping C++ contains "x++"
    And the stepping C++ does not contain "[&]"
    And the stepping program prints "45" for 4 and 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A step of a signed variable wraps around
    Given the stepping C# function "static long F(int a, int b) { int x = a; long old = x++; return old + x + b; }"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "ply_post_inc(x)"
    And the stepping C++ does not contain "x++"
    And the stepping program prints "4" for 2147483647 and 5

  Scenario: A checked step that overflows leaves the variable as it was
    Given the stepping C# function "static int F(int a, int b) { int x = a; try { b = checked(x++); } catch (System.OverflowException) { return x - b; } return x + b; }"
    When the steps are translated to C++ for "cpp/cpp20" and compiled with g++
    Then the stepping C++ contains "std::exchange(x, "
    And the stepping program prints "2147483640" for 2147483647 and 7
