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
