@EndToEnd @Layer.native
Feature: C++ moves an array out of a variable that gets another one next
  An array a variable holds by value is moved into the place it is given to where the variable is given another one before
  anything reads it. Where a jump or an exception leaves with the array, its elements are copied.

  Scenario Outline: The half that gets a new one next is moved
    Given the C# class body "static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; } static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } public static int F(int n) { var left = Of(n); var right = Mix(left, left); for (var i = 0; i < n; ++i) { var next = Mix(left, right); left = right; right = next; } return left[n] * 1000 + right[0]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "left = std::move(right);"
    And the C++ contains "right = std::move(next);"
    And the program prints "6005" for 1
    And the program prints "20022" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array a jump leaves with is copied
    Given the C# class body "static int[] Mix(int[] a, int[] b) { var r = new int[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = a[i] * 2 + b[i]; return r; } static int[] Of(int n) { var r = new int[n + 1]; for (var i = 0; i <= n; ++i) r[i] = n + i; return r; } public static int F(int n) { var left = Of(n); var right = Of(n + 1); for (var i = 0; i < 3; ++i) { left = right; if (i == n) break; right = Of(i); } return left[0] * 100 + right[0] * 10 + right.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::move(right)"
    And the program prints "112" for 0
    And the program prints "1" for 1

  Scenario: A loop walks the list it began with
    Given the C# class body "public static int F(int n) { var gone = new System.Collections.Generic.List<int>(); for (var i = 0; i <= n; ++i) gone.Add(n + i); var s = 0; foreach (var x in gone) { s = s * 3 + x; gone = new System.Collections.Generic.List<int>(); } return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_walked"
    And the program prints "5" for 1
    And the program prints "31" for 2

  Scenario: A loop over a list nothing replaces holds no second name
    Given the C# class body "public static int F(int n) { var kept = new System.Collections.Generic.List<int>(); for (var i = 0; i <= n; ++i) kept.Add(n + i); var s = 0; foreach (var x in kept) { s = s * 3 + x; } return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_walked"
    And the program prints "5" for 1
