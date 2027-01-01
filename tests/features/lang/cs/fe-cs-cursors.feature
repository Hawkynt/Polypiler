@Layer.core
Feature: Cursors on the stack in C# sources
  A variable of a ref struct is a variable per field, and its methods take the fields they use (#3552), as do
  the functions it is handed to by reference (#3914).

  Scenario: A reader of bits moves its position
    Given the file "Bits.cs" with content "using System; public static class Bits { public static int First(ReadOnlySpan<byte> data, int count) { var bits = new Reader(data); return bits.Read(count) * 256 + bits.Read(count); } private ref struct Reader(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private int _position; public int Read(int count) { var value = 0; for (var i = 0; i < count; ++i, ++this._position) value = value << 1 | (this._data[this._position >> 3] >> (7 - (this._position & 7)) & 1); return value; } } }"
    When I run "polypiler translate Bits.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Bits.cs" contains "Reader_Read(count, bits_data, ref bits_position)"

  Scenario: A function takes the fields of the reader it is handed
    Given the file "Handed.cs" with content "using System; public static class Handed { public static int First(ReadOnlySpan<byte> data) { var bits = new Reader(data); return Code(ref bits) * 256 + Code(ref bits); } private static int Code(ref Reader bits) => bits.Next() ^ 1; private ref struct Reader(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private int _pos; public int Next() => this._data[this._pos++]; } }"
    When I run "polypiler translate Handed.cs --from csharp --to csharp --opt none --output out"
    Then the exit code is 0
    And the file "out/Handed.cs" contains "Code(bits_data, ref bits_pos)"

  @EndToEnd
  Scenario: What a function does to the cursor is seen by its caller
    Given the C# method "private ref struct At { public int Value; } private static int Next(ref At at, int by) { at.Value += by; return at.Value; } public static int F(int n) { var at = new At(); return Next(ref at, n) * 100 + Next(ref at, 1) * 10 + at.Value; }"
    When it is translated and node calls F(3)
    Then the result is 344

  Scenario: A reader handed over by value is refused
    Given the file "Handed.cs" with content "public static class Handed { public static int First(int start) { var at = new At(start); return Next(at); } private static int Next(At at) => ++at.Value; private ref struct At(int start) { public int Value = start; } }"
    When I run "polypiler translate Handed.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  Scenario: A plain struct that moves its position is a variable per field
    Given the file "Plain.cs" with content "public static class Plain { public static int First(byte[] data) { var bits = new Reader(data); return Code(ref bits) * 256 + Code(ref bits); } private static int Code(ref Reader bits) => bits.Next() ^ 1; private struct Reader { private readonly byte[] _data; private int _pos; public Reader(byte[] data) { _data = data; _pos = 0; } public int Next() => this._data[this._pos++]; } }"
    When I run "polypiler translate Plain.cs --from csharp --to csharp --opt none --output out"
    Then the exit code is 0
    And the file "out/Plain.cs" contains "Code(bits_data, ref bits_pos)"

  @EndToEnd
  Scenario: What a plain struct writes in itself is seen by its caller
    Given the C# method "private struct At { public int Value; public int Next(int by) { Value += by; return Value; } } private static int Two(ref At at) => at.Next(1) * 10; public static int F(int n) { var at = new At(); return at.Next(n) * 100 + Two(ref at) + at.Value; }"
    When it is translated and node calls F(3)
    Then the result is 344

  Scenario: A plain struct that writes itself and is copied is refused
    Given the file "Copied.cs" with content "public static class Copied { public static int First(int start) { var at = new At(); var copy = at; return copy.Next() + start; } private struct At { private int _value; public int Next() => ++_value; } }"
    When I run "polypiler translate Copied.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"

  Scenario: A field of a cursor nothing reads makes no variable
    Given the file "Unread.cs" with content "public ref struct Cursor(int[] data) { public int[] Data = data; public int At = 1; public string Name; } public static class Unread { public static int F(int n) { var c = new Cursor([1, 2, 3]); return c.Data[n] + 1; } }"
    When I run "polypiler translate Unread.cs --from csharp --to csharp --opt none --output out"
    Then the exit code is 0
    And the file "out/Unread.cs" contains "return c_Data[n] + 1;"

  Scenario: A text of a cursor that is read without a value is refused
    Given the file "Unset.cs" with content "public ref struct Cursor(int[] data) { public int[] Data = data; public string Name; } public static class Unset { public static int F(int n) { var c = new Cursor([1, 2, 3]); return c.Name == null ? c.Data[n] : 1; } }"
    When I run "polypiler translate Unset.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "a field of the type str of a ref struct without a value"
