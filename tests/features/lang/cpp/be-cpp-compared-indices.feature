@EndToEnd @Layer.native
Feature: C++ tests an index once that the source compares with the length
  An index known to be from zero on and below the length is a subscript. Any other one keeps its test and traps outside.

  Scenario Outline: An index below the length has no second test
    Given the checking class with "public static int F(int n) { var a = new int[n]; for (var i = 0; i < a.Length; i++) a[i] = i * i; var s = 0; for (var k = 0; k < a.Length; k++) s += a[k] * (k + 1); return s; }"
    When the checking class is translated to C++ for "<profile>" and compiled with g++
    Then the checking C++ contains "a[i] = "
    And the checking C++ does not contain "ply_at"
    And the checking program prints "50" for 4
    And the checking program prints "0" for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index that may be below zero keeps its test
    Given the checking class with "public static int F(int n) { var a = new int[] { 3, 1, 4 }; return n < a.Length ? a[n] : -7; }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "ply_at(a, n)"
    And the checking program prints "4" for 2
    And the checking program prints "-7" for 3
    And the checking program prints "index out of range" for -1

  Scenario: A list that gets shorter in the loop keeps the test
    Given the checking class with "public static int F(int n) { var l = new List<int> { 3, 1, 4, 1 }; var s = 0; for (var i = 0; i < l.Count; i++) { if (i == n) l.RemoveAt(0); s = s * 10 + l[i]; } return s; }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "ply_at(l, i)"
    And the checking program prints "3141" for 9
    And the checking program prints "341" for 1
    And the checking program prints "index out of range" for 3

  Scenario: A view that a loop walks over has no second test
    Given the checking class with "private static int Sum(ReadOnlySpan<int> v) { var s = 0; for (var i = 0; i < v.Length; i++) s = s * 10 + v[i]; return s; } public static int F(int n) { var a = new int[] { 3, 1, 4, 1 }; return Sum(a.AsSpan(n)); }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "v[i]"
    And the checking C++ does not contain "ply_at"
    And the checking program prints "3141" for 0
    And the checking program prints "0" for 4

  Scenario: A view that is given another part in the loop keeps the test
    Given the checking class with "private static int Sum(ReadOnlySpan<int> v, int n) { var s = 0; for (var i = 0; i < v.Length; i++) { if (i == n) v = v.Slice(2); s = s * 10 + v[i]; } return s; } public static int F(int n) { var a = new int[] { 3, 1, 4, 1 }; return Sum(a.AsSpan(0), n); }"
    When the checking class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the checking C++ contains "ply_at(v, i)"
    And the checking program prints "3141" for 9
    And the checking program prints "41" for 0
    And the checking program prints "index out of range" for 3
