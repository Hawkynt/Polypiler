@Layer.core
Feature: 64-bit array indices and lengths in C# sources
  The C# frontend takes a long or ulong as the index or the length of an array (#3098).

  Scenario: A length computed in 64 bits and a 64-bit cursor are imported
    Given the file "Snippet.cs" with content "public static class Snippet { public static byte[] F(int w, int h, long at) { var r = new byte[((long)w * h + 7) / 8]; r[at >> 3] = 1; return r; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A 64-bit index of a table of several dimensions is refused
    Given the file "Snippet.cs" with content "public static class Snippet { private static readonly byte[,] T = { { 1, 2 } }; public static int F(long i) => T[0, i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "an array index or length of the type i64"
