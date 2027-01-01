@Layer.core
Feature: Empty spans and UTF-8 literals as values in C# sources

  Scenario: A UTF-8 literal and an empty span are translated
    Given the file "Snippet.cs" with content "using System; public static class Snippet { private static int L(ReadOnlySpan<byte> v) => v.Length; public static int F(int n) => L(default) + L(\"RIFF\"u8) + n; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "_UTF8_RIFF = (82, 73, 70, 70)"

  Scenario: A comparison of two spans is refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static bool F(ReadOnlySpan<byte> v) => v == default; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a comparison of two spans"
