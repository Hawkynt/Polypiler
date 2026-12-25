@Layer.core
Feature: Bytes written as text in C# sources

  Scenario: A table of hexadecimal digits is a table of bytes
    Given the file "Snippet.cs" with content "using System; public static class Snippet { private static readonly byte[] T = Convert.FromHexString(\"0A1b\" + \"FF\"); public static int F(int i) => T[i]; }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 0
    And the file "out/snippet.py" contains "(10, 27, 255)"

  Scenario: Digits in a span of characters are refused
    Given the file "Snippet.cs" with content "using System; public static class Snippet { public static byte[] F(string s) => Convert.FromHexString(s.AsSpan()); }"
    When I run "polypiler translate Snippet.cs --from csharp --to python --output out"
    Then the exit code is 3
