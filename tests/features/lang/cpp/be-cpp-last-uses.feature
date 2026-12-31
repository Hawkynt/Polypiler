@EndToEnd @Layer.native
Feature: C++ moves an array that is given away for the last time
  An array a variable holds by value is moved into the place it is given to where nothing reads the variable again, and a
  copy of it is that move. Where a statement that may run later reads the variable, the elements are copied.

  Scenario Outline: The new half of a round is moved
    Given the C# class body "static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; } static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } public static int F(int n) { var left = Of(n); var right = Mix(left, left); for (var i = 0; i < n; ++i) { var next = Mix(left, right); left = right; right = next; } return left[n] * 1000 + right[0]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "right = std::move(next);"
    And the C++ contains "left = std::move(right);"
    And the program prints "6005" for 1
    And the program prints "20022" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array that every round of a loop gives away is copied
    Given the C# class body "static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } public static int F(int n) { var row = Of(n); var last = Of(0); for (var i = 0; i < n; ++i) last = row; return last[0] * 10 + last.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::move(row)"
    And the program prints "34" for 3
    And the program prints "1" for 0
