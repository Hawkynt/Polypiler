@EndToEnd @Layer.native
Feature: C++ calls a function value that is never null without a test
  A function value that every call of the module gives is there when it is called. It is called as it stands, and only
  one that may be null is tested in front of the call.

  Scenario: A function every call gives is called without a test
    Given the C# class body "static int Twice(System.Func<int, int> g, int n) => g(g(n)); public static int F(int n) => Twice(x => x * 3 + 1, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_nonnull_fn"
    And the program prints "4" for 0
    And the program prints "22" for 2

  Scenario: A function one call leaves out is still tested
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) { try { return g(n); } catch (System.NullReferenceException) { return -1; } } public static int F(int n) => Ap(n > 1 ? null : x => x + 5, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_nonnull_fn(g)(n)"
    And the program prints "5" for 0
    And the program prints "-1" for 2
