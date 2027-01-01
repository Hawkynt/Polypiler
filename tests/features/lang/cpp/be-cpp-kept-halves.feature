@EndToEnd @Layer.native
Feature: C++ moves the half a round keeps
  A round that copies a half, computes the new one and gives the copy to the other half computes first, so that the half is
  moved. Where the round writes into the half, it is copied first.

  Scenario Outline: The half a round keeps is moved behind the new one
    Given the C# class body "static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; } static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } public static int F(int n) { var left = Of(n); var right = Mix(left, left); for (var i = 0; i < n; ++i) { var temp = (int[])right.Clone(); right = Mix(left, right); left = temp; } return left[0] * 1000 + right[0]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "left = std::move(right);"
    And the C++ contains "right = std::move(temp);"
    And the program prints "3005" for 1
    And the program prints "10022" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The half is copied first where the round writes into it
    Given the C# class body "static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } static int[] Eat(int[] a) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) { r[i] = a[i] * 2; a[i] = 0; } return r; } public static int F(int n) { var left = Of(n); var right = Of(n + 1); for (var i = 0; i < n; ++i) { var temp = (int[])right.Clone(); right = Eat(right); left = temp; } return left[0] * 1000 + right[0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "left = std::move(right);"
    And the program prints "2004" for 1
