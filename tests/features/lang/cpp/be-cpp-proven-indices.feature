@EndToEnd @Layer.native
Feature: C++ reads and writes an element whose index is proven by its subscript
  An index that the source shows to be inside of a constant table or of an array in the frame needs no test.
  Any other one keeps its test and traps outside.

  Scenario Outline: A table is read at a byte, a mask and a shift
    Given the C# class body "static readonly byte[] S = { 7, 1, 5, 3, 6, 0, 2, 4, 15, 9, 13, 11, 14, 8, 10, 12 }; public static uint F(int i) { var x = (uint)i * 0x91000003u; var w = new uint[8]; for (var k = 0; k < 8; ++k) w[k] = S[x >> 28] + (uint)k; return w[S[k(i)] & 7] * 100u + S[(x >> 1) & 15]; } static int k(int i) => i & 15;"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "[x >> 28]"
    And the C++ contains "w[k] = "
    And the C++ contains "[(x >> 1) & 15u]"
    And the program prints "1003" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index that may be one too large keeps its test
    Given the C# class body "public static uint F(int i) { var w = new uint[8]; for (var k = 0; k <= i; ++k) w[k] = (uint)k + 40u; return w[i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_at(w, k) = "
    And the C++ contains "ply_at(w, i)"
    And the program prints "47" for 7
    And the program prints "out of range" for 8
