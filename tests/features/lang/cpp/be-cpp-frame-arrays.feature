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

  Scenario Outline: A function others may call has a private copy that gives a std::array
    Given the C# class body "public static uint[] Add(uint h, uint l, uint k) { var lo = l + k; uint[] r = { h + (lo < l ? 1u : 0u), lo }; return r; } public static uint F(int i) { var a = Add((uint)i, 5u, 4294967295u); var b = Add(a[0], a[1], 7u); return b[0] * 100u + b[1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static std::array<std::uint32_t, 2> add_frames(std::uint32_t h, std::uint32_t l, std::uint32_t k)"
    And the C++ contains "std::vector<std::uint32_t> add(std::uint32_t h, std::uint32_t l, std::uint32_t k)"
    And the C++ contains "std::array<std::uint32_t, 2> b = add_frames(a[0], a[1], 7u);"
    And the program prints "311" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario Outline: A function that calls a function value keeps its small arrays in the frame
    Given the C# class body "static uint[] Split(uint x) { var r = new uint[2]; r[0] = x >> 4; r[1] = x & 15u; return r; } static System.Func<uint, uint> Hash() => x => x * 3u + 40u; public static uint F(int i) { var h = Hash(); var s = Split(h((uint)i)); return h(s[0]) * 100u + s[1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static std::array<std::uint32_t, 2> split(std::uint32_t x)"
    And the C++ does not contain "std::vector"
    And the program prints "4614" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A function a function value leads back to keeps its arrays on the heap
    Given the C# class body "static System.Func<int, uint> Back() => x => x > 0 ? F(x - 1) : 1u; public static uint F(int i) { var a = new uint[7]; a[1] = (uint)i + 40u; return Back()(i) + a[1]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "124" for 2

  Scenario Outline: A function that calls itself keeps an array no larger than a vector in its frame
    Given the C# class body "static uint[] Split(uint x) { var r = new uint[<n>]; r[0] = x >> 4; r[1] = x & 15u; return r; } public static uint F(int i) { var s = Split((uint)i + 40u); return i > 0 ? F(i - 1) + s[1] : s[0]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::array<std::uint32_t, <n>> s = split("
    And the C++ does not contain "std::vector"
    And the program prints "21" for 2

    Examples:
      | profile   | n |
      | cpp/cpp17 | 2 |
      | cpp/cpp20 | 6 |
      | cpp/cpp23 | 6 |

  Scenario: A function that calls itself keeps a larger array on the heap
    Given the C# class body "static uint[] Split(uint x) { var r = new uint[7]; r[0] = x >> 4; r[1] = x & 15u; return r; } public static uint F(int i) { var s = Split((uint)i + 40u); return i > 0 ? F(i - 1) + s[1] : s[0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "21" for 2

  Scenario: A function whose array the module keeps has no copy
    Given the C# class body "public static uint[] Make(int i) { var w = new uint[4]; w[1] = (uint)i + 40u; return w; } public static uint F(int i) { var rows = new uint[1][]; rows[0] = Make(i); return rows[0][1]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "42" for 2

  Scenario Outline: Rows a function gives back are arrays of the frame
    Given the C# class body "static uint[][] Turn(uint[] a, uint[] b) { return new[] { new[] { a[1], b[0] ^ 5u }, new[] { b[1] + 1u, a[0] } }; } public static uint F(int i) { uint[] x = { (uint)i, 2u }, y = { 3u, 4u }; for (var k = 0; k < 3; ++k) { var r = Turn(x, y); x = r[0]; y = r[1]; x[0] += 1u; } return x[0] * 1000u + x[1] * 100u + y[0] * 10u + y[1]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static std::array<std::array<std::uint32_t, 2>, 2> turn("
    And the C++ contains "x = r[0];"
    And the C++ does not contain "std::vector"
    And the program prints "1647" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A row that is read again keeps both of its names
    Given the C# class body "public static uint F(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var x = r[1]; x = r[0]; x[0] += 40u; return r[0][0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::array"
    And the program prints "42" for 2

  Scenario Outline: The arrays of the functions a cosine is made of are std::array
    Given the C# class body "public static int F(int i) { return (int)(System.Math.Cos(i * 100000.0) * 1000000.0); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::array<double, 1> reduced{};"
    And the C++ does not contain "std::vector"
    And the program prints "997444" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An array others may see stays a std::vector beside a cosine
    Given the C# class body "public static double[] G(int i) { return new[] { System.Math.Cos(i * 100000.0) }; } public static int F(int i) { return (int)(G(i)[0] * 1000000.0); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::vector<double> g(std::int32_t i)"
    And the program prints "997444" for 2

  Scenario Outline: The memory of a stackalloc is a std::array of its name
    Given the C# class body "static void Turn(System.Span<uint> s, uint k) { for (var i = 0; i < 4; ++i) s[i] = s[i] * 3u + k; s[3] ^= s[0]; } static uint Sum(System.ReadOnlySpan<uint> s) { var t = 0u; foreach (var x in s) t = t * 10u + x; return t; } public static uint F(int i) { System.Span<uint> s = stackalloc uint[4]; s[1] = 2u; Turn(s, 1u); return Sum(s) + s[i]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::array<std::uint32_t, 4> s{};"
    And the C++ contains "s[3] ^= s[0];"
    And the C++ does not contain "ply_sa"
    And the program prints "1711" for 2
    And the program prints "out of range" for 4

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A stackalloc of a computed length stays a view
    Given the C# class body "public static int F(int i) { System.Span<int> s = stackalloc int[i + 1]; s[i] = 7; return s[i] + s.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::span<std::int32_t> s("
    And the program prints "10" for 2

  Scenario Outline: A method named like a function of the standard library is called by its own name
    Given the C# class body "static readonly int[] T = { 5, 6, 7, 8, 1, 2, 3, 4 }, U = { 7, 7, 7, 1, 1, 1, 2, 2 }; static int Apply(System.ReadOnlySpan<int> t, System.ReadOnlySpan<int> u) { var s = 0; for (var i = 0; i < t.Length; ++i) s = s * 3 + t[i] * u[i]; return s; } public static int F(int n) { var s = 0; for (var i = 0; i < n; ++i) s += Apply(T, U) + i; return s; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the program prints "239579" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |
