@EndToEnd @Layer.native
Feature: C++ reads what a function computes of a byte from a constant table
  A function that loops over the bits of a byte computes one of 256 answers again and again. Where the other arguments are
  constants and nothing but the answer is seen, the answers are a constant table and the call is an element of it.

  Scenario Outline: A product with a constant factor is an element of a table
    Given the C# class body "static byte Mul(uint a, uint b) { uint r = 0; for (var i = 0; i < 8; ++i) { if ((b & 1) != 0) r ^= a; var high = a & 128; a = (a << 1) & 255; if (high != 0) a ^= 27; b >>= 1; } return (byte)r; } public static int F(int n) { var s = (byte)n; var t = (byte)(n + 1); return Mul(s, 2) * 1000 + Mul(t, 2); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint8_t, 256> ply_c_mul_2 = {0u, 2u, 4u, 6u, 8u, "
    And the C++ does not contain "mul(std::uint32_t"
    And the program prints "174176" for 87
    And the program prints "254027" for 127
    And the program prints "229000" for 255

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table ends with the largest number the calls pass
    Given the C# class body "static int Power(int a) { var r = 1; while (a != 0) { if ((a & 1) != 0) r = r * 3 % 17; a >>= 1; } return r; } public static int F(int n) => Power(n & 15) * 100 + Power((n >> 4) & 7);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint8_t, 16> ply_c_power_table = {1u, 3u, 3u, 9u, 3u, 9u, 9u, 10u, 3u, 9u, 9u, 10u, 9u, 10u, 10u, 13u};"
    And the program prints "1310" for 127
    And the program prints "101" for 128

  Scenario: An argument that may be any number is passed to the function
    Given the C# class body "static byte Mul(uint a, uint b) { uint r = 0; for (var i = 0; i < 8; ++i) { if ((b & 1) != 0) r ^= a; var high = a & 128; a = (a << 1) & 255; if (high != 0) a ^= 27; b >>= 1; } return (byte)r; } public static int F(int n) => Mul((uint)n, 2) * 1000 + Mul((uint)n + 1, 2);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_c_mul_2"
    And the program prints "174176" for 87

  Scenario: A function that fails for a number of the calls is called
    Given the C# class body "static int Sum(int a, int n) { var r = 0; for (var i = 1; i <= n; ++i) if (i % 2 == 1) r += 1000 / (a * i); return r; } public static int F(int n) => Sum(n & 15, 3) + Sum((n + 1) & 15, 3);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_c_sum_3"
    And the program prints "253" for 10

  Scenario: A function without a branch keeps its time
    Given the C# class body "static int Mix(int a, int b) { var r = 0; for (var i = 0; i < 8; ++i) { r ^= a & -(b & 1); a = (a << 1) ^ (283 & -(a >> 7)); b >>= 1; } return r; } public static int F(int n) => Mix(n & 255, 2) * 1000 + Mix((n + 1) & 255, 2);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_c_mix_2"
    And the program prints "174176" for 87

  Scenario Outline: A product by an element of a constant table is an element of a table of products
    Given the C# class body "static readonly int[] T = { 2, 3, 19, 1 }; static byte Mul(uint a, uint b) { uint r = 0; for (var i = 0; i < 8; ++i) { if ((b & 1) != 0) r ^= a; var high = a & 128; a = (a << 1) & 255; if (high != 0) a ^= 27; b >>= 1; } return (byte)r; } public static int F(int n) { var r = 0; for (var k = 0; k < 4; ++k) r = r * 256 + Mul((uint)T[k], (byte)n); return r; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint8_t, 1024> ply_c_mul_t = {0u, 2u, 4u, 6u, 8u, "
    And the C++ does not contain "mul(std::uint32_t"
    And the program prints "-1359348137" for 87
    And the program prints "33755905" for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An element that may be outside its table is looked up as before
    Given the C# class body "static readonly int[] T = { 2, 3, 19, 1 }; static byte Mul(uint a, uint b) { uint r = 0; for (var i = 0; i < 8; ++i) { if ((b & 1) != 0) r ^= a; var high = a & 128; a = (a << 1) & 255; if (high != 0) a ^= 27; b >>= 1; } return (byte)r; } public static int F(int n) => Mul((uint)T[n >> 8 & 7], (byte)n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_c_mul_t ="
    And the program prints "174" for 87
