@EndToEnd @Layer.native
Feature: C++ proves ranges with the constants of the module
  A constant of the module bounds a loop and divides as the number it stands for does, and the C++ names it.

  Scenario Outline: A counter below a constant and a remainder by one
    Given the C# class body "static readonly int Size = 8; static readonly int Step = 3; public static int F(int i) { var a = new int[8]; for (var k = 0; k < Size; ++k) a[k] = k * i; var s = 0; for (var k = 0; k < Size; ++k) s += a[(k + Step) % Size] / Step; return s * 100 + i % Size; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "a[k] = "
    And the C++ contains "% ply_c_size]"
    And the C++ contains "/ ply_c_step"
    And the C++ does not contain "ply_at"
    And the C++ does not contain "ply_rem"
    And the C++ does not contain "ply_div"
    And the program prints "1602" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A constant that is one too large keeps the test
    Given the C# class body "static readonly int Size = 9; public static int F(int i) { var a = new int[8]; for (var k = 0; k < Size; ++k) a[k] = k * i; return a[1]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_at(a, k) = "
    And the program prints "out of range" for 2

  Scenario: A constant zero keeps the test of the divisor
    Given the C# class body "static readonly int None = 0; public static int F(int i) { try { return i / None; } catch (System.DivideByZeroException) { return -5; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_div<std::int32_t>(i, ply_c_none)"
    And the program prints "-5" for 2
