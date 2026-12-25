@Layer.core
Feature: Spans chosen between written-out lists in C# sources

  Scenario: A span chosen between two lists is translated
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { ReadOnlySpan<int> s = n > 0 ? [1, 2] : [3, 4]; return s[1]; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A list whose elements do not exist in the subset is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static int F(int n) { ReadOnlySpan<decimal> s = n > 0 ? [1m] : [3m]; return s.Length; } }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "PLY1002"
