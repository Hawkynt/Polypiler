@EndToEnd @Layer.native
Feature: C++ makes a new array with the value the next statement fills it with
  C# makes an array and fills it in two statements. In C++ that is one constructor.

  Scenario Outline: A new array that the next statement fills is made with the value
    Given the C# class body "public static int F(int n) { var a = new int[n + 2]; System.Array.Fill(a, -1); a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "std::fill("
    And the program prints "11" for 0
    And the program prints "-25" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A value that reads the array is filled in behind it
    Given the C# class body "public static int F(int n) { var a = new int[n + 2]; System.Array.Fill(a, a.Length); a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::fill("
    And the program prints "42" for 1
