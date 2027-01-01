@EndToEnd @Layer.native
Feature: C++ tests no index against a length that is known
  JavaScript ignores a write behind the end of a typed array, so a frontend tests the index in front of each. Where the array was
  made with more elements than the index can get to, or an access ahead of the test found the element, the test is left out.

  Scenario Outline: A test of an index that is inside of a new array is left out
    Given the C# class body "public static int F(int n) { var r = new byte[16]; for (var i = 0; i < 16; ++i) if (i < r.Length) r[i] = (byte)(i * n); return (15 < r.Length ? r[15] : -1) + (16 < r.Length ? r[16] : 1000); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "if ("
    And the program prints "1045" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test of an array that may be a shorter one stays
    Given the C# class body "static int Sum(byte[] r) { var s = 0; foreach (var b in r) s += b; return s; } public static int F(int n) { var r = new byte[16]; if (n == 1) r = new byte[2]; if (3 < r.Length) r[3] = 7; return Sum(r) + r.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "if (3 < static_cast<std::int32_t>(r.size()))"
    And the program prints "2" for 1
    And the program prints "23" for 2

  Scenario Outline: A unit of a text at an index inside of it is read without a test
    Given the C# class body "static int Sum(string s) { var sum = 0; for (var i = 0; i < s.Length; ++i) sum += i >= 0 && i < s.Length ? s[i] & 127 : 1000; return sum; } public static int F(int n) => Sum(n == 0 ? \"\" : \"a\\u00e9\" + n);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static_cast<std::uint8_t>(s[i])"
    And the C++ does not contain "1000"
    And the program prints "0" for 0
    And the program prints "253" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test of a text that gets shorter in the loop stays
    Given the C# class body "static int Sum(string s) { var sum = 0; for (var i = 0; i < s.Length; ++i) { s = s.Substring(1); sum += i < s.Length ? s[i] : 1000; } return sum; } public static int F(int n) => Sum(\"ab\" + n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains ": 1000"
    And the program prints "1098" for 3

  Scenario Outline: A loop that counts down from the last element tests no index
    Given the C# class body "static int Mix(byte[] a) { var sum = 1; for (var i = a.Length - 1; i >= 0; --i) sum = sum * 3 + (i < a.Length ? a[i] : 1000); return sum; } public static int F(int n) { var a = new byte[n]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i + 1); return Mix(a); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "a[i]"
    And the C++ does not contain "1000"
    And the program prints "1" for 0
    And the program prints "4" for 1
    And the program prints "61" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A loop that counts down from behind the last element keeps its test
    Given the C# class body "static int Mix(byte[] a) { var sum = 1; for (var i = a.Length; i >= 0; --i) sum = sum * 3 + (i < a.Length ? a[i] : 1000); return sum; } public static int F(int n) { var a = new byte[n]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i + 1); return Mix(a); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains ": 1000"
    And the program prints "1003" for 0
    And the program prints "3010" for 1
