@EndToEnd @Layer.native
Feature: C++ passes and returns an array by value beside one that may be missing
  A function that makes an array and returns it gives a std::vector, whatever holds it in the caller, and one that only
  works on an array takes a reference to the std::vector. A std::shared_ptr stays where the array has another name.

  Scenario Outline: One array that may be null leaves the arrays of the other calls values
    Given the C# class body "sealed class Box { public byte[] Key; } static byte[] Twice(byte[] a) { var r = new byte[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = (byte)(a[i] * 2); return r; } public static int F(int n) { var b = new Box(); if (n > 2) b.Key = Twice(new byte[n]); var t = Twice(new byte[] { 1, (byte)n }); if (b.Key != null) t = Twice(t); return t[1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::vector<std::uint8_t> twice(const std::vector<std::uint8_t>& a)"
    And the C++ contains "std::make_shared<std::vector<std::uint8_t>>(twice("
    And the program prints "4" for 2
    And the program prints "12" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array that keeps a second name is shared with the caller
    Given the C# class body "sealed class Box { public int[] Last; } static int[] Make(Box b, int n) { var r = new[] { n, 2 }; b.Last = r; return r; } public static int F(int n) { var b = new Box(); var a = Make(b, n); a[0] += 5; return b.Last[0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::shared_ptr<std::vector<std::int32_t>> make("
    And the program prints "8" for 3
