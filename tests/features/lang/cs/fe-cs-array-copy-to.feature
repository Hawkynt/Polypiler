@Layer.core
Feature: Array.CopyTo in C# sources
  The C# frontend imports the CopyTo of an array as the copy of the whole array, and refuses one between
  arrays of different element types (#3046).

  Scenario: A whole array is copied into another by one copy in C#
    Given the file "Snippet.cs" with content "public static class Snippet { public static byte[] F(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; a.CopyTo(r, 0); b.CopyTo(r, a.Length); return r; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "b.Length"

  Scenario: A copy between arrays of different element types is refused
    Given the file "Snippet.cs" with content "public static class Snippet { public static int F(byte[] a) { var r = new int[4]; a.CopyTo(r, 0); return r[0]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 3
    And stderr contains "Array.CopyTo from u8[] to i32[]"
