@EndToEnd @Layer.native
Feature: C++ constructs an array whose length is never negative
  The length of a container and a number the ranges prove need no test: the array is the constructor of its vector.

  Scenario Outline: An array of a length that is never negative is constructed
    Given the C# class body "public static byte[] Copy(byte[] a) { var r = new byte[a.Length]; for (var i = 0; i < r.Length; ++i) r[i] = a[i]; return r; } public static int F(int n) => Copy(new byte[n & 7]).Length;"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::vector<std::uint8_t> r(a.size());"
    And the C++ does not contain "ply_new_array"
    And the program prints "5" for 5

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A length that may be negative is tested
    Given the C# class body "public static int F(int n) { try { return new byte[n - 1].Length; } catch (System.OverflowException) { return 9; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_new_array<std::uint8_t>("
    And the program prints "9" for 0
