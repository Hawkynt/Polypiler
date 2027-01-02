@EndToEnd @Layer.native
Feature: C++ reads a word a function makes of consecutive bytes with one load
  A language without such a load passes the bytes to a function, which shifts them to their places. Where the bytes are
  consecutive elements, the call is the load of the word, with one check of its bounds.

  Scenario Outline: A word made of consecutive bytes is one load
    Given the C# class body "static uint Little(uint a, uint b, uint c, uint d) => (d & 255) << 24 | (c & 255) << 16 | (b & 255) << 8 | (a & 255); static uint Big(uint a, uint b, uint c, uint d) => (a & 255) << 24 | (b & 255) << 16 | (c & 255) << 8 | (d & 255); public static long F(int n) { var b = new byte[] { 1, 2, 3, 4, 5 }; return Little(b[n], b[n + 1], b[n + 2], b[n + 3]) * 10L + Big(b[n], b[n + 1], b[n + 2], b[n + 3]); }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "ply_load_endian<std::uint32_t, true>("
    And the C++ contains "ply_load_endian<std::uint32_t, false>("
    And the program prints "689968910" for 0
    And the program prints "875242009" for 1
    And the program prints "out of range" for 2
    And the program prints "out of range" for -1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: Bytes that are not consecutive stay arguments
    Given the C# class body "static uint Little(uint a, uint b, uint c, uint d) => (d & 255) << 24 | (c & 255) << 16 | (b & 255) << 8 | (a & 255); public static long F(int n) { var b = new byte[] { 1, 2, 3, 4, 5 }; return Little(b[n], b[n + 1], b[n + 2], b[n + 4]); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_load_endian"
    And the program prints "84083201" for 0
    And the program prints "out of range" for 1

  Scenario: Bytes of a constant table stay arguments
    Given the C# class body "static int Pair(uint a, uint b) => (int)((b & 255) << 8 | (a & 255)); static readonly byte[] B = { 1, 2, 3 }; public static int F(int n) => Pair(B[n], B[n + 1]);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "ply_load_endian"
    And the program prints "513" for 0
    And the program prints "out of range" for 2

  Scenario: Bytes of a list are read in the list
    Given the C# class body "static int Pair(uint a, uint b) => (int)((b & 255) << 8 | (a & 255)); public static int F(int n) { var l = new System.Collections.Generic.List<byte> { 1, 2, 3 }; l.Add(4); return Pair(l[n], l[n + 1]); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_load_endian<std::uint16_t, true>(l, n)"
    And the program prints "513" for 0
    And the program prints "1027" for 2
    And the program prints "out of range" for 3
    And the program prints "out of range" for -1

  Scenario: A byte outside of a list is an argument out of range where a module asks
    Given the C# class body "static int Pair(uint a, uint b) => (int)((b & 255) << 8 | (a & 255)); public static int F(int n) { var l = new System.Collections.Generic.List<byte> { 1, 2, 3 }; try { return Pair(l[n], l[n + 1]); } catch (System.IndexOutOfRangeException) { return -1; } catch (System.ArgumentOutOfRangeException) { return -2; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "513" for 0
    And the program prints "-2" for 2

  Scenario: The bytes a word was read from need no check of their own
    Given the C# class body "static uint Little(uint a, uint b, uint c, uint d) => (d & 255) << 24 | (c & 255) << 16 | (b & 255) << 8 | (a & 255); static long Next(byte[] a, int n) { var w = Little(a[n], a[n + 1], a[n + 2], a[n + 3]); a[n + 3] = 9; a[n + 1] = 7; return w + a[n + 3] * 100000000L + a[n + 1]; } public static long F(int n) => Next(new byte[] { 1, 2, 3, 4, 5 }, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "+ 3u)] = 9u"
    And the C++ does not contain "ply_at("
    And the program prints "967305992" for 0
    And the program prints "984149001" for 1
    And the program prints "out of range" for 2

  Scenario: A table words are read from stays a constant
    Given the C# class body "static int Pair(uint a, uint b) => (int)((b & 255) << 8 | (a & 255)); static int At(byte[] a, int n) => Pair(a[n], a[n + 1]); public static int F(int n) { var t = new byte[] { 1, 2, 3, 4 }; return At(t, n) + Pair(t[0], t[1]); }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "constexpr std::array<std::uint8_t, 4> t"
    And the C++ contains "ply_load_endian<std::uint16_t, true>("
    And the program prints "1026" for 0
    And the program prints "1540" for 2
    And the program prints "out of range" for 3

  Scenario: A word outside of a table is an index out of range where a module asks
    Given the C# class body "static int Pair(uint a, uint b) => (int)((b & 255) << 8 | (a & 255)); static int At(byte[] a, int n) => Pair(a[n], a[n + 1]); public static int F(int n) { var t = new byte[] { 1, 2, 3 }; try { return At(t, n); } catch (System.ArgumentOutOfRangeException) { return -2; } catch (System.IndexOutOfRangeException) { return -1; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "513" for 0
    And the program prints "-1" for 2
