@EndToEnd @Layer.native
Feature: C++ runs a finally block on the variable that is returned
  A return gives its variable away before the finally block or the Dispose around it runs. C++ would move the variable, or
  make it the result itself: the block would find it empty, and what it writes would not reach the caller.

  Scenario Outline: A finally block works on the variable that is returned
    Given the C# class body "<body>"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "return std::as_const(x);"
    And the program prints "<zero>" for 0
    And the program prints "<two>" for 2

    Examples:
      | body | zero | two |
      | static int[] A(int n) { int[] x = { n }; try { return x; } finally { x[0]++; } } public static int F(int n) { return A(n)[0]; } | 1 | 3 |
      | public class O : System.IDisposable { public int V; public void Dispose() { V += 50; } } static O A(int n) { using (var x = new O { V = n }) { return x; } } public static int F(int n) { return A(n).V; } | 50 | 52 |

  Scenario: A block that names another variable leaves the return as it is
    Given the C# class body "static int t; static int[] A(int n) { int[] x = { n }; try { return x; } finally { t = n; } } public static int F(int n) { return A(n)[0] * 10 + t; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "return x;"
    And the C++ does not contain "std::as_const"
    And the program prints "22" for 2
