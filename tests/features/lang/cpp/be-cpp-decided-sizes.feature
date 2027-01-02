@EndToEnd @Layer.native
Feature: C++ tests no index against a length that is known
  JavaScript ignores a write behind the end of a typed array, so a frontend tests the index in front of each. Where the array was
  made with more elements than the index can get to, or an access ahead of the test found the element, the test is left out.

  Scenario Outline: A test of an index that is inside of a new array is left out
    Given the C# class body "public static int F(int n) { var r = new byte[16]; for (var i = 0; i < 16; ++i) if (i < r.Length) r[i] = (byte)(i * n); return (15 < r.Length ? r[15] : -1) + (16 < r.Length ? r[16] : 1000); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "if ("
    And the program prints "1045" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test of an array that may be a shorter one stays
    Given the C# class body "static int Sum(byte[] r) { var s = 0; foreach (var b in r) s += b; return s; } public static int F(int n) { var r = new byte[16]; if (n == 1) r = new byte[2]; if (3 < r.Length) r[3] = 7; return Sum(r) + r.Length; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "if (3 < static_cast<std::int32_t>(r.size()))"
    And the program prints "2" for 1
    And the program prints "23" for 2

  Scenario Outline: A unit of a text at an index inside of it is read without a test
    Given the C# class body "static int Sum(string s) { var sum = 0; for (var i = 0; i < s.Length; ++i) sum += i >= 0 && i < s.Length ? s[i] & 127 : 1000; return sum; } public static int F(int n) => Sum(n == 0 ? "" : "a\u00e9" + n);"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "static_cast<std::uint8_t>(s[i])"
    And the C++ does not contain "1000"
    And the program prints "0" for 0
    And the program prints "253" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A test of a text that gets shorter in the loop stays
    Given the C# class body "static int Sum(string s) { var sum = 0; for (var i = 0; i < s.Length; ++i) { s = s.Substring(1); sum += i < s.Length ? s[i] : 1000; } return sum; } public static int F(int n) => Sum("ab" + n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains ": 1000"
    And the program prints "1098" for 3

  Scenario Outline: A loop that counts down from the last element tests no index
    Given the C# class body "static int Mix(byte[] a) { var sum = 1; for (var i = a.Length - 1; i >= 0; --i) sum = sum * 3 + (i < a.Length ? a[i] : 1000); return sum; } public static int F(int n) { var a = new byte[n]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i + 1); return Mix(a); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "a[i]"
    And the C++ does not contain "1000"
    And the program prints "1" for 0
    And the program prints "4" for 1
    And the program prints "61" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A loop that counts down from behind the last element keeps its test
    Given the C# class body "static int Mix(byte[] a) { var sum = 1; for (var i = a.Length; i >= 0; --i) sum = sum * 3 + (i < a.Length ? a[i] : 1000); return sum; } public static int F(int n) { var a = new byte[n]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i + 1); return Mix(a); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains ": 1000"
    And the program prints "1003" for 0
    And the program prints "3010" for 1

  Scenario Outline: An element of an array every caller makes long enough is not tested in the function it is given to
    Given the C# class body "static void Turn(int[] s, int k) { var t = s[0]; for (var i = 0; i < 3; ++i) s[i] = s[i + 1] ^ k; s[3] = t; } public static int F(int n) { var a = new int[4]; a[0] = n; var b = new int[6]; b[1] = n; for (var r = 0; r < 5; ++r) { Turn(a, r); Turn(b, n); } return a[0] * 1000 + a[3] * 100 + b[0] * 10 + b[3]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ does not contain "ply_at("
    And the program prints "5333" for 3

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An element of an array one caller makes too short keeps its test
    Given the C# class body "static int Third(int[] s) => s[2] + 1; public static int F(int n) { try { return Third(new int[4]) + Third(new int[n]); } catch (System.IndexOutOfRangeException) { return -1; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_at("
    And the program prints "-1" for 2
    And the program prints "2" for 3

  Scenario Outline: An index every caller passes inside of the array is not tested in the function it is given to
    Given the C# class body "static void Quarter(System.Span<uint> x, int a, int b, int c) { x[a] += x[b]; x[c] = System.Numerics.BitOperations.RotateLeft(x[c] ^ x[a], 7); } public static uint F(int i) { System.Span<uint> x = stackalloc uint[6]; x[0] = (uint)i; x[5] = 9u; for (var r = 0; r < 4; ++r) { Quarter(x, 0, 4, 2); Quarter(x, 1, 5, 3); Quarter(x, r, r + 1, 5); } return x[2] ^ x[3] ^ x[5]; }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "x[a] += x[b];"
    And the C++ does not contain "ply_at("
    And the program prints "1394897387" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: An index one caller passes outside of the array keeps its test
    Given the C# class body "static int At(System.Span<int> x, int a) => x[a] * 2; public static int F(int i) { System.Span<int> x = stackalloc int[4]; x[3] = i; return At(x, 3) + At(x, i); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_at(x, a)"
    And the program prints "4" for 2
    And the program prints "out of range" for 4
