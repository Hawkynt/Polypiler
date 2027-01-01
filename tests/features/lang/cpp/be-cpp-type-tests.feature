@EndToEnd @Layer.native
Feature: C++ tests the type of an object without counting a reference
  A type test needs the object alone, so it is a dynamic_cast of the pointer inside the std::shared_ptr. A cast whose
  result keeps the object still owns it.

  Scenario Outline: A type test counts no reference
    Given the C# class body "class Shape { } sealed class Round : Shape { } public static int F(int i) { Shape s = null; if (i > 0) s = new Round(); if (i < 0) s = new Shape(); return s is Round ? 1 : 0; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "dynamic_cast<Round*>(s.get()) != nullptr"
    And the C++ does not contain "std::dynamic_pointer_cast"
    And the program prints "1" for 1
    And the program prints "0" for -1
    And the program prints "0" for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A cast that keeps the object still owns it
    Given the C# class body "class Shape { } sealed class Round : Shape { public int R = 7; } public static int F(int i) { Shape s = new Shape(); if (i > 0) s = new Round(); var r = s as Round; return r == null ? 0 : r.R; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::dynamic_pointer_cast<Round>("
    And the program prints "7" for 1
    And the program prints "0" for 0
