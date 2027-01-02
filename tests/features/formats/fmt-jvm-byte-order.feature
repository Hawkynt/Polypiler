@EndToEnd @Layer.jvm
Feature: Words of a byte array on the JVM
  A value of 2, 4 or 8 bytes in a byte array is read and written in one access of a VarHandle (#3062) from Java 9 on.

  Scenario: A word is read and written in one access
    Given the C# byte method "static ulong Swap(byte[] b, int i) { var v = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(i)); BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(i), v); return v; }"
    When it is translated for jvm/21
    Then its code loads and stores no single byte
    And java returns 0x0908070605040302 for Swap at 1 of the bytes 1 to 10 and leaves "01 09 08 07 06 05 04 03 02 0A"

  Scenario: Java 8 has no VarHandle
    Given the C# byte method "static uint Word(byte[] b, int i) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i));"
    When it is translated for jvm/8
    Then no class of it names java/lang/invoke/VarHandle

  Scenario: A word read at an offset of a span makes no slice
    Given the C# byte method "static uint Sum(ReadOnlySpan<byte> b) { uint sum = 0; for (var i = 0; i + 2 <= b.Length; i += 2) sum += BinaryPrimitives.ReadUInt16BigEndian(b[i..]); return sum; }"
    When it is translated for jvm/21
    Then no class of it has a method slice
    And java returns 0x0000191E for Sum of a span of the bytes 1 to 10

  Scenario: A word that does not fit behind its offset in a span is refused
    Given the C# byte method "static uint Word(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32LittleEndian(b[7..]);"
    When it is translated for jvm/21
    Then no class of it has a method slice
    And java throws an IllegalArgumentException for Word of a span of the bytes 1 to 10

  Scenario: A word that ends behind the array is refused and nothing is written
    Given the C# byte method "static uint Put(byte[] b, int i) { BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i), 0xFFFFFFFF); return 0; }"
    When it is translated for jvm/21
    Then java throws an IndexOutOfBoundsException for Put at 7 of the bytes 1 to 10 and leaves "01 02 03 04 05 06 07 08 09 0A"
