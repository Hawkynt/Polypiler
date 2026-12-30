@EndToEnd @Layer.native
Feature: C++ keeps an array whose length is a named constant in its frame
  A constant of the module says how long an array is as well as a literal does, and the C++ names it.

  Scenario Outline: The length is a constant, or computed of constants
    Given the C# class body "static readonly int Size = 8; static void Mix(uint[] s) { for (var k = 0; k < Size; ++k) s[k] ^= (uint)k; } public static uint F(int i) { var w = new uint[Size]; var d = new uint[Size * 2]; for (var k = 0; k < Size; ++k) w[k] = (uint)(k * k + i); Mix(w); d[Size] = w[7]; return w[i] * 100u + d[8]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::array<std::uint32_t, ply_c_size> w{};"
    And the C++ contains "std::array<std::uint32_t, ply_c_size * 2> d{};"
    And the C++ contains "static void mix(std::array<std::uint32_t, 8>& s)"
    And the C++ does not contain "std::vector"
    And the program prints "452" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A length that is a constant and a parameter stays on the heap
    Given the C# class body "static readonly int Size = 8; public static int F(int i) { var a = new int[Size + i]; a[1] = 40; return a[1] + a.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "50" for 2
