@EndToEnd @Layer.native
Feature: C++ reads and writes a number in a buffer with one access
  The bytes of a number are named by constant indices, of which the compiler makes one access in either byte order.
  A number at the start of a part is read at the offset of the part, with one check.

  Scenario Outline: A number is read in both byte orders
    Given the C# class body "static readonly byte[] Bytes = { 1, 2, 3, 4, 5 }; public static long F(int n) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(System.MemoryExtensions.AsSpan(Bytes, n)) * 10L + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(System.MemoryExtensions.AsSpan(Bytes, n));"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "std::make_index_sequence<sizeof(T)>{}"
    And the program prints "673060108" for 0
    And the program prints "841490455" for 1
    And the program prints "out of range" for 2

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A write that does not fit writes no byte
    Given the C# class body "public static int F(int n) { var a = new byte[5]; System.Span<byte> s = a; try { System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(s[n..], 0x01020304); } catch (System.ArgumentOutOfRangeException) { return -a[2]; } return a[1] * 1000 + a[4]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "2000" for 0
    And the program prints "1004" for 1
    And the program prints "0" for 2

  Scenario: A number at the start of a part is read at its offset
    Given the C# class body "static uint Read(System.ReadOnlySpan<byte> data, int pos) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]) + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[1..5]); public static long F(int n) => Read(new byte[] { 1, 0, 0, 0, 2 }, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_load_endian<std::uint32_t, true>(data, pos)"
    And the C++ contains "ply_load_endian<std::uint32_t, true>(data, 1)"
    And the C++ does not contain "ply_view_slice"
    And the program prints "33554433" for 0
    And the program prints "67108864" for 1
    And the program prints "out of range" for 2
    And the program prints "out of range" for -1

  Scenario: A part that is longer than the number keeps its check
    Given the C# class body "static uint Read(System.ReadOnlySpan<byte> data, int pos) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 5)); public static long F(int n) => Read(new byte[] { 1, 0, 0, 0, 2 }, n);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_load_endian<std::uint32_t, true>(ply_view_slice(data, pos, 5), 0)"
    And the program prints "1" for 0
    And the program prints "out of range" for 1

  Scenario: A number outside of a view is an argument out of range
    Given the C# class body "static uint Read(System.ReadOnlySpan<byte> data, int pos) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]); public static int F(int n) { try { return (int)Read(new byte[] { 1, 0, 0, 0, 0 }, n); } catch (System.IndexOutOfRangeException) { return -1; } catch (System.ArgumentOutOfRangeException) { return -2; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "1" for 0
    And the program prints "0" for 1
    And the program prints "-2" for 2
    And the program prints "-2" for 6

  Scenario: An element outside of a view is an index out of range
    Given the C# class body "static int Read(System.ReadOnlySpan<byte> data, int pos) => data[pos]; public static int F(int n) { try { return Read(new byte[] { 7, 8 }, n); } catch (System.ArgumentOutOfRangeException) { return -2; } catch (System.IndexOutOfRangeException) { return -1; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the program prints "8" for 1
    And the program prints "-1" for 2
