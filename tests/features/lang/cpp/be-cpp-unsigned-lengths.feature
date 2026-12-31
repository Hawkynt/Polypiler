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
