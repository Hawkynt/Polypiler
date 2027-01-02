@EndToEnd @Layer.native
Feature: C++ keeps a table that is only read as a constant
  An array of numbers written down in the source that is only read is a constexpr std::array: it needs no
  storage of its own when the program runs, and the compiler knows its length. An index is still checked.

  Scenario Outline: A table of numbers is a constexpr array
    Given the C# class body "static readonly uint[] T = { 7u, 11u, 13u, 17u }; public static uint F(int i) => T[i];"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint32_t, 4>"
    And the program prints "13" for 2
    And the program prints "out of range" for 4

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table that is written stays an array of its own
    Given the C# class body "public static uint F(int i) { uint[] t = { 7u, 11u, 13u, 17u }; t[2] = 5u; return t[i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "5" for 2

  Scenario Outline: A table of rows is one constexpr array
    Given the C# class body "static readonly uint[][] M = { new uint[] { 7u, 11u, 13u }, new uint[] { 17u, 19u, 23u } }; public static uint F(int i) => M[1][i] + M[0][2];"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::array<std::uint32_t, 3>, 2>"
    And the program prints "36" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table whose row is written stays an array of arrays
    Given the C# class body "public static uint F(int i) { uint[][] m = { new uint[] { 7u, 11u }, new uint[] { 13u, 17u } }; var r = m[1]; r[0] = 5u; return m[1][i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "5" for 0

  Scenario Outline: A table that is passed to a function stays a constant
    Given the C# class body "static readonly uint[] A = { 7u, 11u, 13u }; static readonly uint[] B = { 17u, 19u, 23u }; static uint At(uint[] t, int i) => t[i] + (uint)t.Length; public static uint F(int i) => At(A, i) * 100u + At(B, i);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint32_t, 3>"
    And the C++ does not contain "std::vector<std::uint32_t>"
    And the program prints "1626" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table a function writes stays an array of its own
    Given the C# class body "static void Set(uint[] t) { t[0] = 5u; } public static uint F(int i) { uint[] t = { 7u, 11u }; Set(t); return t[i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "5" for 0

  Scenario Outline: A table that is searched stays a constant
    Given the JavaScript module of tables "const T = [16, 24, 32]; /** @param {uint32} i */ export function f(i) { return T.includes(i) ? T.indexOf(i) : -5; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::int32_t, 3>"
    And the program prints "1" for 24
    And the program prints "-5" for 25

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list that is searched and added to stays a list
    Given the JavaScript module of tables "/** @param {uint32} i */ export function f(i) { const t = [16, 24]; t.push(i); return t.indexOf(32); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "2" for 32

  Scenario Outline: A field that only holds a table is a constant of its class
    Given the C# class body "sealed class Box { private readonly uint[] _t; public Box() { _t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) => _t[i]; } public static uint F(int i) => new Box().At(i);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ header contains "static constexpr std::array<std::uint32_t, 3>"
    And the C++ does not contain "std::vector<std::uint32_t>"
    And the program prints "13" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A field whose table is written stays an array of its object
    Given the C# class body "sealed class Box { private readonly uint[] _t; public Box() { _t = new uint[] { 7u, 11u, 13u }; } public uint At(int i) { _t[0] = 5u; return _t[i]; } } public static uint F(int i) => new Box().At(i);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ header does not contain "static constexpr"
    And the program prints "5" for 0

  Scenario Outline: A field that is given a table of the module is that table
    Given the C# class body "static readonly uint[] Shared = { 7u, 11u, 13u }; sealed class Box { private readonly uint[] _t; public Box() { _t = Shared; } public uint At(int i) => _t[i]; } public static uint F(int i) => new Box().At(i);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint32_t, 3>"
    And the C++ does not contain "std::vector<std::uint32_t>"
    And the program prints "13" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table that is written through a field stays an array
    Given the C# class body "static readonly uint[] Shared = { 7u, 11u, 13u }; sealed class Box { private readonly uint[] _t; public Box() { _t = Shared; } public uint At(int i) { _t[0] = 5u; return Shared[i]; } } public static uint F(int i) => new Box().At(i);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "5" for 0

  Scenario Outline: A table a function computes from constants is a constant
    Given the C# class body "static uint[] Squares(int n) { var t = new uint[n]; for (var i = 0; i < n; ++i) t[i] = (uint)(i * i + 1); return t; } static readonly uint[] T = Squares(8); public static uint F(int i) => T[i];"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint32_t, 8> ply_g_t = {1u, 2u, 5u, 10u, 17u, 26u, 37u, 50u};"
    And the C++ does not contain "squares("
    And the program prints "26" for 5
    And the program prints "out of range" for 8

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A computed array that is written stays an array of its own
    Given the C# class body "static uint[] Squares(int n) { var t = new uint[n]; for (var i = 0; i < n; ++i) t[i] = (uint)(i * i + 1); return t; } static readonly uint[] T = Squares(8); public static uint F(int i) { T[2] = 9u; return T[i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_g_t = squares(8)"
    And the program prints "9" for 2
    And the program prints "26" for 5

  Scenario Outline: A table of rows a function computes is a constant
    Given the C# class body "static uint[][] Powers(int n) { var t = new uint[n][]; for (var i = 0; i < n; ++i) { t[i] = new uint[4]; for (var k = 0; k < 4; ++k) t[i][k] = (uint)(i * 10 + k); } return t; } static readonly uint[][] T = Powers(3); public static uint F(int i) => T[i][i + 1];"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::array<std::uint32_t, 4>, 3> ply_g_t = {"
    And the C++ does not contain "powers("
    And the program prints "23" for 2
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A computed row that is written stays an array of its own
    Given the C# class body "static uint[][] Powers(int n) { var t = new uint[n][]; for (var i = 0; i < n; ++i) { t[i] = new uint[4]; for (var k = 0; k < 4; ++k) t[i][k] = (uint)(i * 10 + k); } return t; } static readonly uint[][] T = Powers(3); public static uint F(int i) { T[1][2] = 9u; return T[i][i + 1]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_g_t = powers(3)"
    And the program prints "9" for 1
    And the program prints "23" for 2

  Scenario Outline: A table of rows a function is given stays a constant
    Given the C# class body "static readonly uint[][] A = { new uint[] { 7u, 11u }, new uint[] { 13u, 17u } }; static readonly uint[][] B = { new uint[] { 1u, 2u }, new uint[] { 3u, 4u } }; static uint At(uint[][] t, int i) => t[1][i] + t[i][0]; public static uint F(int i) => At(A, i) * 100u + At(B, i);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "const std::array<std::array<std::uint32_t, 2>, 2>& t"
    And the C++ does not contain "std::vector"
    And the program prints "3007" for 1
    And the program prints "out of range" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table of rows a function writes stays an array of its own
    Given the C# class body "static readonly uint[][] A = { new uint[] { 7u, 11u }, new uint[] { 13u, 17u } }; static uint Set(uint[][] t, int i) { t[1][0] = 5u; return t[1][i]; } public static uint F(int i) => Set(A, i) * 100u + A[1][0];"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "constexpr std::array"
    And the program prints "505" for 0

  Scenario Outline: A list of tables is a constant
    Given the C# class body "static readonly uint[] A = { 7u, 11u }; static readonly uint[] B = { 13u, 17u }; public static uint F(int i) { var rows = new[] { B, A }; return rows[i][1] * 100u + A[i]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static constexpr std::array<std::array<std::uint32_t, 2>, 2> rows = {{"
    And the C++ does not contain "std::vector"
    And the program prints "1111" for 1
    And the program prints "out of range" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A list of arrays one of which is written stays a list of arrays
    Given the C# class body "static readonly uint[] A = { 7u, 11u }; static readonly uint[] B = { 13u, 17u }; public static uint F(int i) { var rows = new[] { B, A }; A[1] = 5u; return rows[i][1] * 100u + A[i]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "static constexpr"
    And the program prints "505" for 1

  Scenario Outline: A table has the narrowest type that holds its numbers
    Given the C# class body "static readonly int[] T = { 7, 200, 255 }; public static int F(int i) => T[i] * 1000 - 300;"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint8_t, 3>"
    And the program prints "199700" for 1
    And the program prints "out of range" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A table with a number below zero has a signed type
    Given the C# class body "static readonly int[] T = { -1, 5, -128 }; public static int F(int i) => T[i] >> 1;"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "constexpr std::array<std::int8_t, 3>"
    And the program prints "-64" for 2

  Scenario: A table a function takes the type from stays one of int
    Given the C# class body "static readonly int[] T = { 7, 200, 255 }; public static int F(int i) => System.Math.Max(T[i], 9);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "constexpr std::array<std::int32_t, 3>"
    And the program prints "9" for 0
