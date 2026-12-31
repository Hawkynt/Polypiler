@EndToEnd @Layer.native
Feature: C++ compares an unsigned length as it is
  Scenario Outline: A test of an index reads the size of the container
    Given the C# class body "public static int F(int i) { var a = new byte[i + 3]; a[2] = 7; return ((uint)a.Length > 4u ? 10 : 20) + ((uint)i < (uint)a.Length ? a[i] : 1); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "a.size() > 4u"
    And the C++ contains "static_cast<std::uint32_t>(i) < a.size()"
    And the program prints "17" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A signed length keeps its type
    Given the C# class body "public static int F(int i) { var a = new byte[i + 3]; return a.Length > i - 9 ? 1 : 0; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "static_cast<std::int32_t>(a.size())"
    And the program prints "1" for 2

  Scenario Outline: A length compared with zero is empty
    Given the C# class body "static int T(string s) => s.Length != 0 ? s.Length : 40; public static int F(int i) { var a = new byte[i]; return T(i > 2 ? "abc" : "") + ((uint)a.Length > 0u ? 2 : 1); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "!s.empty()"
    And the C++ contains "!a.empty()"
    And the program prints "42" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A length compared with another number stays a comparison
    Given the C# class body "static int T(string s) => s.Length == 1 ? 7 : 8; public static int F(int i) => T(i > 1 ? "a" : "");"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "empty()"
    And the program prints "7" for 2
