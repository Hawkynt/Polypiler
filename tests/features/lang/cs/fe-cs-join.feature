@Layer.core
Feature: Collection expressions of spreads and elements in C# sources
  The C# frontend imports [.. a, x, .. b] as one array and a copy of each part (#3071).

  Scenario: Two parts are joined in one array
    Given the file "Snippet.cs" with content "public static class Snippet { public static byte[] F(byte[] a, byte[] b) { return [.. a, 7, .. b]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/Snippet.cs" contains "Array.Copy("

  Scenario: Parts joined in the condition of a for are refused
    Given the file "Snippet.cs" with content "public static class Snippet { static int L(int[] a) => a.Length; public static int F(int[] a) { var n = 0; for (; L([.. a, 1]) > n; ++n) { } return n; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a spread beside other elements"
