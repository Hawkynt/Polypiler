@EndToEnd @Layer.native
Feature: The smaller and the larger of a 64-bit value and a constant compile in C++
  std::min and std::max take two values of one type. std::int64_t is long on Linux and long long on
  Windows, a literal is long long on both, so the type is named.

  Scenario Outline: A value is clamped as in .NET
    Given the C# clamp "public static long Clamp(long x) => Math.Min(Math.Max(x, 0L), 255L);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "0 0 1 255 255" for -9223372036854775808, -1, 1, 255 and 9223372036854775807

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A floating-point maximum is not that of the library
    Given the C# clamp "public static double Clamp(double x) => Math.Max(x, 0.0);"
    When it is translated to C++ for "cpp/cpp20"
    Then the source holds "ply_fmax(" and not "std::max<double>("
