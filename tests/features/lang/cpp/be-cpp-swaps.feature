@EndToEnd @Layer.native
Feature: C++ exchanges two values with std::swap
  Two values change places by a third variable or by a tuple assignment. In C++ that is std::swap, which copies no pointer and no array.

  Scenario Outline: Two rows change places
    Given the C# class body "static int Sum(int[][] m) { var s = 0; foreach (var r in m) foreach (var x in r) s = s * 3 + x; return s; } public static int F(int n) { var m = new int[3][]; for (var i = 0; i < 3; ++i) { m[i] = new int[2]; m[i][0] = i + 1; m[i][1] = n; } var t = m[0]; m[0] = m[n]; m[n] = t; return Sum(m); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::swap("
    And the program prints "306" for 0
    And the program prints "613" for 1
    And the program prints "968" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index the first store changes is evaluated again
    Given the C# class body "public static int F(int n) { var a = new[] { 3, 2, n }; var t = a[0]; a[0] = a[a[0] & 1]; a[a[0] & 1] = t; return a[0] * 100 + a[1] * 10 + a[2]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::swap("
    And the program prints "325" for 5
