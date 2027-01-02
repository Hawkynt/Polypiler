@EndToEnd @Layer.native
Feature: C++ captures a variable nothing writes again by value
  Closures share variables, not values. Nobody can tell the two apart where nothing writes the variable once it has its
  value: the closure holds a copy, and the variable needs no cell.

  Scenario: A parameter a closure only reads is captured by value
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) => n <= 0 ? g(n) : Ap(g, n - 1) + g(n); public static int F(int n) { int d = n + 1; return Ap(x => x * d + n, 3); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "[d, n](std::int32_t x) -> std::int32_t {"
    And the C++ does not contain "std::make_shared"
    And the program prints "6" for 0
    And the program prints "26" for 2

  Scenario: A variable that is written after the closure was made stays one both share
    Given the C# class body "static int Ap(System.Func<int, int> g, int n) => n <= 0 ? g(n) : Ap(g, n - 1) + g(n); public static int F(int n) { int d = n; System.Func<int, int> g = x => x + d; d = 10; return Ap(g, n) + d; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "auto d = std::make_shared<std::int32_t>(n);"
    And the program prints "20" for 0
    And the program prints "43" for 2
