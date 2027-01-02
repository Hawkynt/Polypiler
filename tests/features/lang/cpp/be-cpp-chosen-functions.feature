@EndToEnd @Layer.native
Feature: C++ chooses between two functions of one type
  Each closure of C++ has a type of its own, and a condition needs one type for both of its values.

  Scenario Outline: A condition chooses between two functions
    Given the C# class body "<body>"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "<code>"
    And the program prints "<zero>" for 0
    And the program prints "<two>" for 2

    Examples:
      | body | code | zero | two |
      | public static int F(int n) { System.Func<int, int> g = n > 1 ? x => x + n : x => x - n; return g(10); } | ? std::function<std::int32_t(std::int32_t)>([ | 10 | 12 |
      | static System.Func<int, int> M(int n) => n < 2 ? null : x => x + n; public static int F(int n) { var g = M(n); return g == null ? -1 : g(10); } | ? std::function<std::int32_t(std::int32_t)>(nullptr) | -1 | 12 |

  Scenario: A function that has its type already is chosen as it is
    Given the C# class body "public static int F(int n) { System.Func<int, int> h = x => x + 5; System.Func<int, int> g = n > 1 ? h : x => x - n; return g(10); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "? h : ["
    And the program prints "10" for 0
    And the program prints "15" for 2
