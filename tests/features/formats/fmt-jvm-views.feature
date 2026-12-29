@EndToEnd @Layer.jvm
Feature: Accesses to a view on the JVM
  An access to a view is one call of a short method of its class (#3279), which HotSpot inlines.

  Scenario: A loop over a span is short
    Given the C# byte method "static uint Sum(byte[] b, int i) { ReadOnlySpan<byte> s = b.AsSpan(i); uint sum = 0; for (var k = 0; k < s.Length; ++k) sum += s[k]; return sum; }"
    When it is translated for jvm/21
    Then java returns 27 for Sum at 7 of the bytes 1 to 10
    And the method Sum has at most 60 bytes of code

  Scenario: An index behind the span is refused and nothing is written
    Given the C# byte method "static uint Put(byte[] b, int i) { var s = b.AsSpan(2, 3); s[i] = 255; return 0; }"
    When it is translated for jvm/21
    Then java throws an ArrayIndexOutOfBoundsException for Put at 3 of the bytes 1 to 10 and leaves "01 02 03 04 05 06 07 08 09 0A"

  Scenario: A span over new memory that stays in the method is an array
    Given the C# byte method "static uint Twice(byte[] b, int i) { Span<uint> t = stackalloc uint[10]; for (var k = 0; k < t.Length; ++k) t[k] = b[k] * 2u; return t[i]; }"
    When it is translated for jvm/21
    Then java returns 16 for Twice at 7 of the bytes 1 to 10
    And the method Twice makes no view

  Scenario: An index behind such a span is refused
    Given the C# byte method "static uint Behind(byte[] b, int i) { Span<byte> t = stackalloc byte[3]; t[i] = 1; b[0] = 9; return t[i]; }"
    When it is translated for jvm/21
    Then java throws an ArrayIndexOutOfBoundsException for Behind at 3 of the bytes 1 to 10 and leaves "01 02 03 04 05 06 07 08 09 0A"
    And the method Behind makes no view

  Scenario: A span handed to a round function is an array
    Given the C# byte method "static uint Rounds(byte[] b, int i) { Span<uint> t = stackalloc uint[4]; for (var k = 0; k < 4; ++k) t[k] = b[k]; Round(t); Round(t); return t[i] + t[0] * 100u; } static void Round(Span<uint> t) { t[0] += t[1]; }"
    When it is translated for jvm/21
    Then java returns 503 for Rounds at 2 of the bytes 1 to 10
    And the method Rounds makes no view

  Scenario: A round function that also gets a part of an array keeps its view
    Given the C# byte method "static uint Parts(byte[] b, int i) { Span<uint> t = stackalloc uint[4]; for (var k = 0; k < 4; ++k) t[k] = b[k]; Round(t); Round(t.Slice(1)); return t[i] + t[0] * 100u; } static void Round(Span<uint> t) { t[0] += t[1]; }"
    When it is translated for jvm/21
    Then java returns 305 for Parts at 1 of the bytes 1 to 10
    And the method Parts makes a view

  Scenario: An index behind the array is refused in the function it is given to
    Given the C# byte method "static uint Beyond(byte[] b, int i) { Span<byte> t = stackalloc byte[3]; Set(t, i); b[0] = 9; return t[0]; } static void Set(Span<byte> t, int i) { t[i] = 1; }"
    When it is translated for jvm/21
    Then java throws an ArrayIndexOutOfBoundsException for Beyond at 3 of the bytes 1 to 10 and leaves "01 02 03 04 05 06 07 08 09 0A"
    And the method Beyond makes no view

  Scenario: A span that is only handed on is an array for the functions it is given to
    Given the C# byte method "static uint Handed(byte[] b, int i) { Span<byte> t = stackalloc byte[3]; Set(t, b[i]); Set(t, b[i]); return Last(t); } static void Set(Span<byte> t, byte v) { t[2] += v; } static uint Last(Span<byte> t) => t[2];"
    When it is translated for jvm/21
    Then java returns 16 for Handed at 7 of the bytes 1 to 10
    And the method Handed makes no view

  Scenario: A span that is copied into has a view for the copy
    Given the C# byte method "static uint Given(byte[] b, int i) { Span<byte> t = stackalloc byte[3]; b.AsSpan(i, 3).CopyTo(t); return t[2]; }"
    When it is translated for jvm/21
    Then java returns 10 for Given at 7 of the bytes 1 to 10
    And the method Given makes a view
