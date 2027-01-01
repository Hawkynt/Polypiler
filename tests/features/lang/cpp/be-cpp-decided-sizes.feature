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
