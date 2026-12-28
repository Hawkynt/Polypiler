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

  Scenario: An array that leaves its function stays on the heap
    Given the C# class body "static uint[] Make(int i) { var w = new uint[4]; w[1] = (uint)i + 40u; return w; } public static uint F(int i) => Make(i)[1];"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "42" for 2
