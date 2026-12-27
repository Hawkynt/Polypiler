@Layer.core
Feature: Cursors on the stack in C# sources
  A variable of a ref struct is a variable per field, and its methods take the fields they use (#3552).

  Scenario: A reader of bits moves its position
    Given the file "Bits.cs" with content "using System; public static class Bits { public static int First(ReadOnlySpan<byte> data, int count) { var bits = new Reader(data); return bits.Read(count) * 256 + bits.Read(count); } private ref struct Reader(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private int _position; public int Read(int count) { var value = 0; for (var i = 0; i < count; ++i, ++this._position) value = value << 1 | (this._data[this._position >> 3] >> (7 - (this._position & 7)) & 1); return value; } } }"
    When I run "polypiler translate Bits.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Bits.cs" contains "Reader_Read(count, bits_data, ref bits_position)"

  Scenario: A reader handed to another function is refused
    Given the file "Handed.cs" with content "public static class Handed { public static int First(int start) { var at = new At(start); Next(ref at); return at.Value; } private static void Next(ref At at) => ++at.Value; private ref struct At(int start) { public int Value = start; } }"
    When I run "polypiler translate Handed.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
