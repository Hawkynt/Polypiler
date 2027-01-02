@EndToEnd @Layer.native
Feature: C++ calls a function value that is never null without a test
  A function value that every call of the module gives is there when it is called. It is called as it stands, and only
  one that may be null is tested in front of the call.

  Scenario: A function every call gives is called without a test
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) => n <= 0 ? g(n) : Ap(g, n - 1) + g(n); public static int F(int n) => Ap(x => x * 3 + 1, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "? g(n) : "
    And the C++ does not contain "ply_nonnull_fn"
    And the program prints "1" for 0
    And the program prints "12" for 2

  Scenario: A function one call leaves out is still tested
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) { try { return g(n); } catch (System.NullReferenceException) { return -1; } } public static int F(int n) => Ap(n > 1 ? null : x => x + 5, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_nonnull_fn(g)(n)"
    And the program prints "5" for 0
    And the program prints "-1" for 2

  Scenario: A closure is indented with the statement it is part of
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) => n <= 0 ? g(n) : Ap(g, n - 1) + g(n); public static int F(int n) { int s = 0; for (int i = 0; i < 2; i++) s += Ap(x => x * 2 + i, n); return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "        return static_cast<std::int32_t>("
    And the program prints "1" for 0
    And the program prints "15" for 2
