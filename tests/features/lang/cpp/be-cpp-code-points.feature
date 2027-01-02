@EndToEnd @Layer.native
Feature: C++ reads a text by its code points
  for (const c of text) and codePointAt of JavaScript see two halves of a surrogate pair as one character. A std::string holds
  no such half, so there the loop counts its bytes; a std::u16string is asked for the units of each character.

  Scenario Outline: A loop over the characters of a text of bytes counts them
    Given the JavaScript module of tables "/** @param {int32} n */ export function f(n) { let r = 0; for (const c of 'ab' + n) { if (c === 'b') continue; r = r * 31 + c.charCodeAt(0); } return r; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "ply_code_point_units"
    And the C++ does not contain "while ("
    And the program prints "3056" for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A pair of surrogates is one character
    Given the JavaScript module of tables "/** @param {int32} n */ export function f(n) { let r = 0; for (const c of 'a\u{1F600}\uD83D' + n) r = r * 10 + c.length; return r; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "ply_code_point_units("
    And the program prints "1211" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: The code point at an index is a whole pair, half of one or a unit, and there is none behind the text
    Given the JavaScript module of tables "/** @param {int32} n */ export function f(n) { return 'a\u{1F600}'.codePointAt(n); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "97" for 0
    And the program prints "128512" for 1
    And the program prints "56832" for 2
    And the program prints "out of range" for 3
    And the program prints "out of range" for -1

  Scenario Outline: One unit is appended to a text as a character
    Given the C# class body "public static int F(int n) { var s = "x"; for (var i = 0; i < 3; ++i) s += (char)(n + i); return s.Length * 1000 + s[3]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "string(1, "
    And the program prints "4067" for 65

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Two units are appended as the text they make
    Given the C# class body "public static int F(int n) { var s = "x"; s += "" + (char)(n + 1) + (char)n; return s.Length * 1000 + s[2]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "string(1, "
    And the program prints "3065" for 65
