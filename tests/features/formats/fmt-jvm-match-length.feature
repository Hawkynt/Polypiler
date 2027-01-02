@EndToEnd @Layer.jvm
Feature: The length of a match on the JVM
  The inner loop of an LZ compressor compares eight bytes at a time (#4909). The loop of the source stays behind
  that, with its checks.

  Scenario: A match is measured eight bytes at a time
    Given the C# match method "static int Length(ReadOnlySpan<byte> b, int x, int y, int max) { var n = 0; while (n < max && b[x + n] == b[y + n]) ++n; return n; }"
    When it is translated for jvm/21
    Then its class has a method for matches
    And java prints 20 for a match of 20 bytes and the limit 100
    And java prints 13 for a match of 20 bytes and the limit 13

  Scenario: A match that runs out of the span is refused as before
    Given the C# match method "static int Length(ReadOnlySpan<byte> b, int x, int y, int max) { var n = 0; while (n < max && b[x + n] == b[y + n]) ++n; return n; }"
    When it is translated for jvm/21
    Then java throws an ArrayIndexOutOfBoundsException for a match up to the end and the limit 100

  Scenario: Java 8 keeps the plain loop
    Given the C# match method "static int Length(ReadOnlySpan<byte> b, int x, int y, int max) { var n = 0; while (n < max && b[x + n] == b[y + n]) ++n; return n; }"
    When it is translated for jvm/8
    Then its class has no method for matches
    And java prints 20 for a match of 20 bytes and the limit 100
