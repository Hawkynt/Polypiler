@EndToEnd @Layer.native
Feature: C++ keeps a small array of a function in its frame
  Scenario Outline: The scratch arrays of a round are std::array
    Given the C# class body "public static uint F(int i) { var w = new uint[8]; for (var k = 0; k < 8; ++k) w[k] = (uint)(k * k + i); uint[] t = { w[1], w[7], w[3] }; t[1] ^= 5u; return t[i] + w[i]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::array<std::uint32_t, 8> w{};"
    And the C++ contains "std::array<std::uint32_t, 3> t = {w[1], w[7], w[3]};"
    And the C++ does not contain "std::vector"
    And the program prints "17" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: Arrays that go to and come from private functions are std::array
    Given the C# class body "static uint[] Split(uint x) { var r = new uint[2]; r[0] = x >> 4; r[1] = x & 15u; return r; } static void Mix(uint[] s, uint k) { s[0] += k; s[1] ^= s[0]; } public static uint F(int i) { var s = Split((uint)i + 40u); Mix(s, 3u); return s[0] * 100u + s[1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static std::array<std::uint32_t, 2> split(std::uint32_t x)"
    And the C++ contains "std::array<std::uint32_t, 2>& s"
    And the C++ does not contain "std::vector"
    And the program prints "515" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array a caller of the module may give or get stays on the heap
    Given the C# class body "public static uint[] Make(int i) { var w = new uint[4]; w[1] = (uint)i + 40u; return w; } public static uint F(int i) => Make(i)[1];"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "42" for 2
