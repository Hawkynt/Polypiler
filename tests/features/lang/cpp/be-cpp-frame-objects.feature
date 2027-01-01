@EndToEnd @Layer.native
Feature: C++ keeps an object that never leaves its function in the frame
  Scenario Outline: A reader only its function uses is a variable, and a private function gets a reference to it
    Given the C# class body "sealed class Reader { readonly int[] _data; int _at; public Reader(int[] data, int at) { _data = data; _at = at; } public int Next() => _data[_at++]; } static int Pair(Reader r) => r.Next() * 10 + r.Next(); public static int F(int n) { var r = new Reader(new[] { 1, 2, 3, 4 }, n); return Pair(r) * 10 + r.Next(); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "Reader r("
    And the C++ contains "static std::int32_t pair(Reader& r)"
    And the C++ contains "r.next()"
    And the C++ does not contain "std::make_shared<Reader>"
    And the program prints "123" for 0
    And the program prints "234" for 1
    And the program prints "out of range" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An object that is returned is owned by a pointer
    Given the C# class body "sealed class Counter { int _n; public Counter(int n) { _n = n; } public int Next() => ++_n; } static Counter Made(int n) { var c = new Counter(n); c.Next(); return c; } public static int F(int n) => Made(n).Next();"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::make_shared<Counter>(n)"
    And the program prints "7" for 5

  Scenario: An object whose method hands it on is owned by a pointer
    Given the C# class body "sealed class Counter { int _n; public Counter(int n) { _n = n; } public Counter Step() { ++_n; return this; } public int Value() => _n; } public static int F(int n) { var c = new Counter(n); return c.Step().Step().Value(); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::make_shared<Counter>(n)"
    And the program prints "7" for 5
