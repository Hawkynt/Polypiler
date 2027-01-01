@EndToEnd @Layer.native
Feature: C++ ends a section of a switch once
  A section has one break, and none where it ends itself.

  Scenario Outline: A section that ends itself has no other break
    Given the C# class body "public static int F(int n) { int r = 0; switch (n) { case 0: return 7; case 1: { int t = n + 1; r = t; break; } default: r = 9; break; } return r; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ has 2 "break;"
    And the program prints "7" for 0
    And the program prints "2" for 1
    And the program prints "9" for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A break that leaves a loop does not end the section
    Given the C# class body "public static int F(int n) { int r = 0; switch (n) { case 1: while (r < 9) { r += 4; if (r > 5) break; } break; default: r = 3; break; } return r; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ has 3 "break;"
    And the program prints "8" for 1
    And the program prints "3" for 0
