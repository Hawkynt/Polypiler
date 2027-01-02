@EndToEnd @Layer.native
Feature: C++ writes a local function that is only called as a closure of its own type
  A call of a std::function is one the compiler does not see through. A local function that is only called is written
  as the closure it is, which the compiler puts in the place of the call.

  Scenario: A local function that is only called is a closure of its own type
    Given the C# class body "public static int F(int n) { int s = 0; void Add(int k) { s += k; } for (int i = 0; i < 3; i++) Add(n + i); return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "const auto add = [s](std::int32_t k) -> void {"
    And the C++ does not contain "std::function<"
    And the program prints "3" for 0
    And the program prints "9" for 2

  Scenario: A variable that is given two functions stays a std::function
    Given the C# class body "public static int F(int n) { System.Func<int, int> g = x => x + 1; int r = g(n); g = x => x * 3; return r * 10 + g(n); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::function<std::int32_t(std::int32_t)> g = "
    And the program prints "10" for 0
    And the program prints "36" for 2
