@EndToEnd @Layer.native
Feature: C++ has a character that is only compared as a number
  A character of JavaScript is a text of one unit. Where a program only compares it or reads its code, the C++ has the unit
  in an integer and makes no text.

  Scenario Outline: A character that is only compared and read is a number
    Given the JavaScript module of tables "/** @param {int32} n */ export function f(n) { let r = 0; for (let i = 0; i < 9; i++) { const c = String.fromCharCode(44 + n + i); if (c >= '0' && c <= '9') r = r * 10 + c.charCodeAt(0) - 48; } return r; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "std::string"
    And the program prints "1234" for 0

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A character that is written again stays a text
    Given the JavaScript module of tables "/** @param {int32} n */ export function f(n) { let c = String.fromCharCode(65 + n); if (c > 'A') c = c + 'x'; return c.length * 10 + (c > 'B' ? 1 : 0); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "string(1, "
    And the program prints "10" for 0
    And the program prints "21" for 1

  Scenario Outline: A character is searched for without a text made of it
    Given the C# class body "public static int F(int n) { var s = "abcabc"; var c = (char)(97 + n); return s.IndexOf(c) * 100 + s.LastIndexOf(c) * 10 + (s.Contains(c) ? 1 : 0); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "string(1, "
    And the program prints "141" for 1
    And the program prints "-110" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A text of two characters is searched for as a text
    Given the C# class body "public static int F(int n) { var s = "abcabc"; var t = "" + (char)(97 + n) + 'c'; return s.IndexOf(t, System.StringComparison.Ordinal); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_str_index_of("
    And the program prints "1" for 1
