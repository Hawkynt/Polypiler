@EndToEnd @Layer.native
Feature: C++ gives a local function that calls itself to itself
  A local function that calls itself is a closure over the variable it is held in. C++ counts who owns an object: a
  closure that owns its own variable is never freed, nor is anything it captures.

  Scenario Outline: A local function that calls itself owns nothing that owns it
    Given the C# class body "<body>"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "<call>"
    And the C++ does not contain "std::make_shared<std::function<"
    And the program prints "<zero>" for 0
    And the program prints "<two>" for 2

    Examples:
      | body | call | zero | two |
      | public static int F(int n) { int d = 0; int Fib(int k) { d++; return k < 2 ? k : Fib(k - 1) + Fib(k - 2); } int r = Fib(n + 3); return r * 100 + d; } | const auto fib = [d](const auto& self, std::int32_t k) -> std::int32_t { | 205 | 515 |
      | public static int F(int n) { bool Even(int k) => k == 0 \|\| Odd(k - 1); bool Odd(int k) => k != 0 && Even(k - 1); return Even(n + 1) ? 1 : n; } | even(odd, even,  | 0 | 2 |

  Scenario: A variable that is given two functions stays one both share
    Given the C# class body "public static int F(int n) { System.Func<int, int> g = null; g = x => x <= 0 ? n : g(x - 1) + 2; var h = g; g = x => 50; return h(n + 1); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::make_shared<std::function<"
    And the program prints "52" for 0
    And the program prints "52" for 2
